using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using BepInEx.Logging;
using HarmonyLib;
using Newtonsoft.Json;
using Setting;
using UnityEngine;

namespace ParalivesOnline
{
    // Beta builds only (-p:Beta=true). Records every session: errors, performance, what became of each order, and what a guest
    // sees differently from the host. Guests send theirs to the host while playing, so one folder on the host's PC has it all,
    // even after a crash. Read it with tools/report.mjs. Nothing goes to any server.
    public class BetaReport : MonoBehaviour, ILogListener
    {
#if BETA
        public static readonly bool On = true;
#else
        public static readonly bool On = false;
#endif
        public static bool Share = true;            // guest: the panel lets the player say no
        public static string Folder => Application.persistentDataPath + "/ParalivesOnline reports";

        private const long MaxPerGuest = 64 * 1024 * 1024;
        private const int MaxUnsent = 5000, MaxSignatures = 300, Rounds = 3;   // rounds a difference must last to count
        private static BetaReport _me;

        private StreamWriter _file;
        private string _dir;
        private int _notes;
        private readonly ConcurrentQueue<string> _lines = new ConcurrentQueue<string>();   // the log can come from any thread
        private readonly List<string> _unsent = new List<string>();                        // kept if the connection drops, sent on the next one

        private void Awake() { _me = this; BepInEx.Logging.Logger.Listeners.Add(this); }
        public void Dispose() { }
        private void OnApplicationQuit() => Safely(End);

        private void Update() => Safely(Tick);

        // A fault here must never reach the game: recording stops instead.
        private void Safely(Action a)
        {
            try { a(); }
            catch (Exception e) { enabled = false; _live = false; Plugin.Log.LogError("beta report stopped: " + e); }
        }

        // ---------- one session ----------

        private volatile bool _live;

        private void Tick()
        {
            var s = Session.Instance;
            bool live = Session.IsHost || s.Server != null;
            if (live && !_live) Begin();
            if (_live) { Measure(); TrackOrders(); TrackLooks(); SendChecks(); Drain(); SendToHost(); }
            if (!live && _live) End();
        }

        private void Begin()
        {
            string last = Unfinished();
            _dir = $"{Folder}/{DateTime.Now:yyyy-MM-dd HH-mm-ss}";
            Directory.CreateDirectory(_dir);
            _file = new StreamWriter(_dir + (Session.IsHost ? "/host.log" : "/me.log")) { AutoFlush = true };
            _guests.Clear(); _repeats.Clear(); _bad.Clear(); _orders.Clear(); _looks.Clear();
            _notes = 0;
            _live = true;
            Write("begin", new
            {
                role = Session.IsHost ? "host" : "guest", mod = Plugin.Version, protocol = Session.Protocol, build = Session.GameBuild, gpu = SystemInfo.graphicsDeviceName, gpuMb = SystemInfo.graphicsMemorySize,
                cpu = SystemInfo.processorType, ramMb = SystemInfo.systemMemorySize, os = SystemInfo.operatingSystem, language = Application.systemLanguage.ToString(), screen = $"{Screen.width}x{Screen.height}",
            });
            if (last != null) Write("crash", last);
        }

        private void End()
        {
            if (!_live) return;
            foreach (var o in _orders) Finish(o.Key, o.Value, "session ended");
            WriteRepeats();
            Write("end", Session.Instance.Status);
            _live = false;
            Drain();
            _file.Dispose();
            foreach (var g in _guests.Values) g.File.Dispose();
            _guests.Clear();
        }

        // The last session on this PC, if the game died without closing it.
        private static string Unfinished()
        {
            var dir = Directory.Exists(Folder) ? new DirectoryInfo(Folder).GetDirectories().OrderBy(d => d.Name).LastOrDefault() : null;
            var file = dir?.GetFiles("*.log").FirstOrDefault(f => f.Name == "host.log" || f.Name == "me.log");
            if (file == null) return null;
            var lines = File.ReadLines(file.FullName).Reverse().Take(15).Reverse().ToList();
            return lines.Count == 0 || lines.Last().Contains("\"k\":\"end\"") ? null : dir.Name + "\n" + string.Join("\n", lines);
        }

        private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        private static string Cut(string s, int max) => s.Length <= max ? s : s.Substring(0, max) + "...";

        private void Write(string kind, object data)
        {
            if (data is string s) data = s.Replace(Home, "~").Replace(Home.Replace('\\', '/'), "~");   // the Windows user name is nobody's business
            _lines.Enqueue(JsonConvert.SerializeObject(new { t = Now, k = kind, d = data }));
        }

        private void Drain()
        {
            while (_lines.TryDequeue(out string line))
            {
                _file.WriteLine(line);
                if (!Session.IsHost && _unsent.Count < MaxUnsent) _unsent.Add(line);
            }
        }

        // What happened in the last two frames, written down when the picture stops.
        private readonly List<string> _now = new List<string>(), _before = new List<string>();
        public static void Did(string what) { if (On && _me?._live == true && _me._now.Count < 40) _me._now.Add(what); }

        // Time and memory each part of the mod takes: using (BetaReport.Part("items")) { ... }
        public readonly struct Timed : IDisposable
        {
            private readonly string _part; private readonly long _from, _heap;
            public Timed(string part) { _part = part; _from = System.Diagnostics.Stopwatch.GetTimestamp(); _heap = GC.GetTotalMemory(false); }
            public void Dispose()
            {
                if (_part == null || _me == null) return;
                double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - _from) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                _me._parts.TryGetValue(_part, out var p);
                _me._parts[_part] = (p.ms + ms, Math.Max(p.worst, ms), p.kb + Math.Max(0, GC.GetTotalMemory(false) - _heap) / 1024);
                if (ms > 8) Did($"{_part} {ms:F0} ms");
            }
        }
        public static Timed Part(string part) => On ? new Timed(part) : default;
        private readonly Dictionary<string, (double ms, double worst, long kb)> _parts = new Dictionary<string, (double, double, long)>();
        private int _collections, _collected;

        // ---------- errors ----------

        private class Repeat { public int Id, Count, Written = 1; }
        private readonly Dictionary<string, Repeat> _repeats = new Dictionary<string, Repeat>();

        public void LogEvent(object sender, LogEventArgs e)
        {
            if (!_live) return;
            string text = e.Data?.ToString() ?? "";
            bool error = (e.Level & (LogLevel.Error | LogLevel.Fatal)) != 0;
            if (e.Source == Plugin.Log && !error) { Write("log", Cut(text, 1000)); return; }
            if (!error && e.Level != LogLevel.Warning) return;
            string signature = Regex.Replace(Cut(text, 600), @"-?\d+([.,]\d+)?", "#");   // the same fault with other numbers
            lock (_repeats)
            {
                if (_repeats.TryGetValue(signature, out var r)) { r.Count++; return; }
                if (_repeats.Count >= MaxSignatures) return;
                _repeats[signature] = r = new Repeat { Id = _repeats.Count, Count = 1 };
                Write(error ? "error" : "warning", new { id = r.Id, text = Cut(text, 6000).Replace(Home, "~") });
            }
        }

        private void WriteRepeats()
        {
            lock (_repeats)
                foreach (var r in _repeats.Values.Where(r => r.Count > r.Written)) { Write("repeat", new { id = r.Id, count = r.Count }); r.Written = r.Count; }
        }

        // ---------- performance ----------

        private int _frames, _hitches;
        private float _worst, _nextPerf, _perfFrom, _lastSnapshot, _snapshotGap;

        public static void SnapshotArrived()
        {
            if (_me == null) return;
            if (_me._lastSnapshot > 0) _me._snapshotGap = Mathf.Max(_me._snapshotGap, Time.realtimeSinceStartup - _me._lastSnapshot);
            _me._lastSnapshot = Time.realtimeSinceStartup;
        }

        private void Measure()
        {
            float now = Time.realtimeSinceStartup, dt = Time.unscaledDeltaTime;
            _frames++;
            _worst = Mathf.Max(_worst, dt);
            if (dt > 0.1f) _hitches++;
            int collections = GC.CollectionCount(0);
            bool gc = collections != _collections;
            _collections = collections;
            if (gc) _collected++;
            if (dt > 0.1f && SavedGameManager.Instance.IsGameLoaded) Write("hitch", new { ms = Mathf.RoundToInt(dt * 1000), gc, after = string.Join(", ", _before.Concat(_now)) });
            _before.Clear(); _before.AddRange(_now); _now.Clear();
            if (now < _nextPerf) return;
            if (_nextPerf > 0 && SavedGameManager.Instance.IsGameLoaded)
                Write("perf", new
                {
                    fps = Mathf.RoundToInt(_frames / Mathf.Max(0.001f, now - _perfFrom)), worstMs = Mathf.RoundToInt(_worst * 1000), hitches = _hitches, heapMb = GC.GetTotalMemory(false) / 1048576,
                    gapMs = Mathf.RoundToInt(_snapshotGap * 1000), backlog = Session.IsHost ? Session.Instance.Peers.Select(p => p.Backlog).DefaultIfEmpty().Max() : Session.Instance.Server.Backlog,
                    sentKb = Peer.BytesSent / 1024, players = Session.IsHost ? Session.Instance.Peers.Count(p => p.Ready) + 1 : 0, items = ItemManager.Instance.AllItems.Count,
                    characters = CharacterManager.Instance.Characters.Count, minutes = (int)ParaTime.TotalMinutes, speed = ParaTime.IsPaused ? 0 : ParaTime.TimeSpeedIndex + 1, gcs = _collected,
                    parts = _parts.ToDictionary(p => p.Key, p => $"{p.Value.ms:F0} ms, worst {p.Value.worst:F0}, {p.Value.kb} KB"),
                });
            _parts.Clear(); _collected = 0;
            WriteRepeats();
            _nextPerf = now + 10; _perfFrom = now; _frames = _hitches = 0; _worst = _snapshotGap = 0;
        }

        // ---------- host: what becomes of each order ----------

        private class Tracked { public Peer Guest; public string Name; public ulong Character; public float Since, StartedAt; public bool Cancelled; public string Last = "never queued", Why; }
        private readonly Dictionary<ulong, Tracked> _orders = new Dictionary<ulong, Tracked>();

        public static void Ordered(ulong order, ulong setting, IReadOnlyList<ulong> characters, Peer guest)
        {
            if (_me?._live != true || order == 0 || characters.Count == 0) return;
            var unit = Settings.Get<Interactions>().GetInteractionByGUID(setting);
            _me._orders[order] = new Tracked { Why = _refused.character == characters[0] && UnityEngine.Time.frameCount == _refused.frame ? _refused.why : null, Guest = guest, Name = (unit?.DisplayName ?? setting.ToString()) + (unit?.IsInstant == true ? " (instant)" : ""), Character = characters[0], Since = Time.realtimeSinceStartup };
        }

        // Why the game would not do it, in the words of its own log.
        private static (ulong character, int frame, string why) _refused;

        [HarmonyPatch(typeof(InteractionManager), nameof(InteractionManager.CanCharacterDoInteraction))]
        private static class Refused
        {
            private static void Prefix(ref LogStringBuilder logStringBuilder) { if (On && _me?._live == true && Session.IsHost && _me._orders.Count + _me._guests.Count > 0) logStringBuilder ??= new LogStringBuilder(); }

            private static void Postfix(InteractionUnit interactionUnit, InteractionRequirementsCheckData checkData, CanCharacterDoInteractionState state, LogStringBuilder logStringBuilder, bool __result)
            {
                if (__result || !On || _me?._live != true || logStringBuilder == null || !Session.IsHost) return;
                var waiting = _me._orders.Values.FirstOrDefault(o => o.Character == checkData.CharacterGUID && o.StartedAt == 0);
                if (waiting == null && state != CanCharacterDoInteractionState.QueuingInteraction) return;
                string why = Cut(Regex.Replace(Regex.Replace(logStringBuilder.ToString(), "<[^>]*>", ""), @"\s+", " ").Trim(), 400);
                _refused = (checkData.CharacterGUID, UnityEngine.Time.frameCount, why);
                if (waiting != null) waiting.Why = $"{state} {interactionUnit.DisplayName}: {why}";
            }
        }

        public static void CancelledByPlayer(ulong order) { if (_me != null && _me._orders.TryGetValue(order, out var o)) o.Cancelled = true; }

        [HarmonyPatch(typeof(InteractionManager), nameof(InteractionManager.AddToInteractionQueueOfSelectedCharactersFromPlayerInput))]
        private static class HostOrder
        {
            private static void Postfix(int playerIndex, ulong interactionGUID, ulong __result) { if (Session.IsHost) Ordered(__result, interactionGUID, PlayerManager.Instance.Players[playerIndex].SelectedCharactersGUID.ToList(), null); }
        }

        private void TrackOrders()
        {
            foreach (var kv in _orders.ToList())
            {
                var o = kv.Value;
                if (o.Guest?.Closed == true) { Finish(kv.Key, o, "guest left"); continue; }
                var now = CharacterManager.Instance.GetCharacterByGUID(o.Character)?.Data.CurrentInteractionsInQueue.Find(i => i.GUID == kv.Key);
                if (now == null) { Finish(kv.Key, o, o.Last); continue; }
                o.Last = now.State.ToString();
                if (o.StartedAt == 0 && now.State == AssetCharacterDataInteractionState.Running) o.StartedAt = Time.realtimeSinceStartup;
            }
        }

        private void Finish(ulong order, Tracked o, string last)
        {
            float now = Time.realtimeSinceStartup;
            Write("order", new { who = o.Guest != null ? "guest" : "host", name = o.Name, started = o.StartedAt > 0, cancelled = o.Cancelled, last, why = o.Why, waited = Round((o.StartedAt > 0 ? o.StartedAt : now) - o.Since), ran = Round(o.StartedAt > 0 ? now - o.StartedAt : 0), character = o.Character.ToString() });
            _orders.Remove(order);
        }

        private static double Round(float seconds) => Math.Round(seconds, 1);

        // ---------- guest: characters drawn in the wrong place or with the wrong animation ----------

        private readonly Dictionary<ulong, (float since, bool written)> _looks = new Dictionary<ulong, (float, bool)>();
        private float _nextLook;

        private void TrackLooks()
        {
            if (!Session.IsClient || Time.realtimeSinceStartup < _nextLook || Session.Instance.Status != "playing") return;
            _nextLook = Time.realtimeSinceStartup + 0.5f;
            foreach (var (guid, replica) in Session.Instance.Replicas)
            {
                var c = CharacterManager.Instance.GetCharacterByGUID(guid);
                string wrong = c != null ? replica.Wrong(c) : null;
                if (wrong == null)
                {
                    if (_looks.TryGetValue(guid, out var past) && past.written) Write("looked", new { character = guid.ToString(), seconds = Round(Time.realtimeSinceStartup - past.since) });
                    _looks.Remove(guid);
                    continue;
                }
                if (!_looks.TryGetValue(guid, out var seen)) { _looks[guid] = (Time.realtimeSinceStartup, false); continue; }
                if (seen.written || Time.realtimeSinceStartup - seen.since < 4) continue;
                _looks[guid] = (seen.since, true);
                Write("look", new { character = guid.ToString(), wrong });
            }
        }

        // ---------- both: does the guest have the same data and items as the host? ----------

        private const byte Items = 255;
        private readonly Queue<(byte kind, ulong guid)> _toCheck = new Queue<(byte, ulong)>();
        private float _nextCheck;

        private void SendChecks()
        {
            if (!Session.IsHost || Time.unscaledTime < _nextCheck || !SavedGameManager.Instance.IsGameLoaded) return;
            _nextCheck = Time.unscaledTime + 1.5f;   // one thing at a time, so nobody feels it
            var peers = Session.Instance.Peers.Where(p => p.Ready && p.Backlog < 5).ToList();
            if (peers.Count == 0) return;
            if (_toCheck.Count == 0)
            {
                _toCheck.Enqueue(((byte)Kind.World, 0));
                foreach (var h in Session.Instance.PlayerHouseholds.Select(HouseholdManager.Instance.GetHouseholdByGUID).Where(h => h != null))
                {
                    _toCheck.Enqueue(((byte)Kind.Household, h.GUID));
                    foreach (ulong c in h.Data.Characters) _toCheck.Enqueue(((byte)Kind.Character, c));
                    foreach (ulong l in h.Data.OwnedLots) { _toCheck.Enqueue(((byte)Kind.Lot, l)); _toCheck.Enqueue((Items, l)); }
                }
            }
            var (kind, guid) = _toCheck.Dequeue();
            var now = State(kind, guid);
            if (now == null) return;
            string text = JsonConvert.SerializeObject(now);
            foreach (var p in peers) p.Send(Msg.Check, w => { w.Write(kind); w.Write(guid); w.WriteText(text); });
        }

        private static Dictionary<string, string> State(byte kind, ulong guid)
        {
            if (kind != Items) return DataSync.Read((Kind)kind, guid)?.Where(f => DataSync.Travels((Kind)kind, f.Key)).ToDictionary(f => f.Key, f => f.Value);
            var lot = LotManager.Instance.GetLotByGUID(guid);
            if (!ItemSync.IsReal(lot)) return null;
            return lot.LotItems.Where(ItemSync.Travels).GroupBy(i => i.InstanceID).ToDictionary(g => g.Key.ToString(), g => Describe(g.First()));
        }

        private static string Describe(ItemObjectRoot i)
        {
            var p = (Vector3)i.CubeTransform.LocalPosition;
            string at = i.CharacterHoldingGUID != 0 ? "held" : string.Format(CultureInfo.InvariantCulture, "{0:F2} {1:F2} {2:F2}", p.x, p.y, p.z);
            string states = string.Join("|", i.StateValues.OrderBy(s => s.Key).Select(s => s.Key + "=" + s.Value.ToString("F1", CultureInfo.InvariantCulture)));
            return $"{i.name.Replace('@', ' ')} {(i.gameObject.activeSelf ? "shown" : "hidden")} on {(i.ItemPlacedOn != null ? i.ItemPlacedOn.InstanceID : 0)} skin {i.CurrentSkinGUID} {states}@{at}";
        }

        private readonly Dictionary<string, int> _bad = new Dictionary<string, int>();   // rounds in a row each value has been different

        public static void Compare(BinaryReader r) { if (_me?._live == true && Session.Instance.Status == "playing") _me.Safely(() => _me.CompareNow(r)); }

        private void CompareNow(BinaryReader r)
        {
            byte kind = r.ReadByte();
            ulong guid = r.ReadUInt64();
            var host = JsonConvert.DeserializeObject<Dictionary<string, string>>(r.ReadText());
            var mine = State(kind, guid);
            if (mine == null) { if (kind == Items) return; mine = new Dictionary<string, string>(); }   // a house this guest has not loaded is normal
            string name = kind == Items ? "Item" : ((Kind)kind).ToString();
            foreach (string field in host.Keys.Union(mine.Keys))
            {
                string a = host.TryGetValue(field, out string x) ? x : "(missing)", b = mine.TryGetValue(field, out string y) ? y : "(missing)";
                string key = $"{name} {guid} {field}";
                _bad.TryGetValue(key, out int rounds);
                if (Same(a, b))
                {
                    if (rounds >= Rounds) Write("resync", new { key });
                    _bad.Remove(key);
                    continue;
                }
                _bad[key] = ++rounds;
                if (rounds != Rounds) continue;
                int at = 0;
                while (at < a.Length && at < b.Length && a[at] == b[at]) at++;
                at = Math.Max(0, at - 80);
                Write("desync", new { key, kind = name, field = kind == Items ? "" : field, host = Cut(a.Substring(Math.Min(at, a.Length)), 300), guest = Cut(b.Substring(Math.Min(at, b.Length)), 300) });
            }
        }

        private static readonly Regex Decimals = new Regex(@"-?\d+\.\d+(?:[eE][-+]?\d+)?", RegexOptions.Compiled);

        // Values that move all the time (needs, timers) are never read at the same instant on both sides.
        public static bool Same(string a, string b)
        {
            if (a == b) return true;
            int position = Regex.IsMatch(a, @"@-?\d+\.\d+ -?\d+\.\d+ -?\d+\.\d+$") ? a.LastIndexOf('@') : a.Length;   // items: exact but for the rounding
            if (Decimals.Replace(a, "~") != Decimals.Replace(b, "~")) return false;
            var x = Decimals.Matches(a); var y = Decimals.Matches(b);
            for (int i = 0; i < x.Count; i++)
            {
                double v = double.Parse(x[i].Value, CultureInfo.InvariantCulture), w = double.Parse(y[i].Value, CultureInfo.InvariantCulture);
                if (Math.Abs(v - w) > (x[i].Index > position ? 0.06 : Math.Max(1, Math.Abs(v) * 0.05))) return false;
            }
            return true;
        }

        // ---------- "something is wrong here" button ----------

        public static void Note(string text) { if (_me?._live == true) _me.StartCoroutine(_me.TakeNote(text)); }

        private IEnumerator TakeNote(string text)
        {
            yield return new WaitForEndOfFrame();   // twice: the panel has to be gone from the picture
            yield return new WaitForEndOfFrame();
            Safely(() =>
            {
                if (!_live) return;
                var shot = ScreenCapture.CaptureScreenshotAsTexture();
                byte[] jpg = shot.EncodeToJPG(70);
                Destroy(shot);
                _notes++;
                File.WriteAllBytes($"{_dir}/{(Session.IsHost ? "host" : "me")} note {_notes}.jpg", jpg);
                var who = CharacterManager.Instance.GetCharacterByGUID(PlayerManager.Instance.Players[0].SelectedCharactersGUID.FirstOrDefault());
                Write("note", new { n = _notes, text, character = who?.GUID.ToString(), minutes = (int)ParaTime.TotalMinutes, doing = who?.Data.CurrentInteractionsInQueue.Select(i => Settings.Get<Interactions>().GetInteractionByGUID(i.InteractionSettingGUID)?.DisplayName + " " + i.State) });
                if (Session.IsClient && Share) Session.Instance.Server.Send(Msg.Report, w => { w.Write((byte)1); w.Write(_notes); w.Write(jpg); });
            });
        }

        // ---------- guest to host ----------

        private float _nextSend;

        private void SendToHost()
        {
            var server = Session.Instance.Server;
            if (!Session.IsClient || server == null || !Share || _unsent.Count == 0 || Time.unscaledTime < _nextSend || server.Backlog > 5) return;
            _nextSend = Time.unscaledTime + 3;
            string text = string.Join("\n", _unsent);
            _unsent.Clear();
            server.Send(Msg.Report, w => { w.Write((byte)0); w.Write(Now); w.WriteText(text); });
        }

        private class Guest { public StreamWriter File; public int Number; public long Bytes; }
        private readonly Dictionary<Peer, Guest> _guests = new Dictionary<Peer, Guest>();

        public static void Receive(Peer peer, BinaryReader r) { if (_me?._live == true) _me.Safely(() => _me.ReceiveNow(peer, r)); }

        private void ReceiveNow(Peer peer, BinaryReader r)
        {
            if (!_guests.TryGetValue(peer, out var g))
            {
                int n = _guests.Count + 1;
                _guests[peer] = g = new Guest { Number = n, File = new StreamWriter($"{_dir}/guest {n}.log") { AutoFlush = true } };
            }
            bool picture = r.ReadByte() == 1;
            if (picture)
            {
                int n = r.ReadInt32();
                byte[] jpg = r.ReadBytes((int)(r.BaseStream.Length - r.BaseStream.Position));
                if ((g.Bytes += jpg.Length) <= MaxPerGuest) File.WriteAllBytes($"{_dir}/guest {g.Number} note {n}.jpg", jpg);
                return;
            }
            long sent = r.ReadInt64();
            string text;
            try { text = r.ReadText(); } catch (InvalidDataException) { return; }   // a guest's bad data must not stop the host's record
            if ((g.Bytes += text.Length) > MaxPerGuest) return;
            g.File.WriteLine(JsonConvert.SerializeObject(new { t = Now, k = "clock", d = Now - sent }));   // the two PCs' clocks differ
            g.File.WriteLine(text);
        }
    }
}
