using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Setting;
using UnityEngine;

namespace ParalivesOnline
{
    // The host runs the whole simulation. Clients switch their simulation systems off, receive the
    // resulting state and let the game's own view systems draw it. Clients only send orders.
    public class Session : MonoBehaviour
    {
        public const int Protocol = 8;
        public const int MaxPlayers = 4;
        private const float SnapshotInterval = 0.1f;
        public static readonly string GameBuild = typeof(AssetCharacter).Module.ModuleVersionId.ToString();   // Application.version barely changes between patches

        public static Session Instance;
        public static bool IsHost, IsClient;
        public static bool Active => IsHost || IsClient;

        public readonly List<Peer> Peers = new List<Peer>();
        public Peer Server;
        public ulong MyHousehold;
        public bool SameHousehold;
        public string Status = "";

        private TcpListener _listener;
        private float _nextSnapshot;
        private List<ParaSystemBase> _allSystems;
        private readonly Dictionary<ulong, Replica> _replicas = new Dictionary<ulong, Replica>();
        public IReadOnlyDictionary<ulong, Replica> Replicas => _replicas;

        // Everything that decides or mutates world state. View systems are not listed, so they keep running.
        private static readonly HashSet<string> HostOnlySystems = new HashSet<string>
        {
            "UpdateCharacterInteractions", "UpdateCharacterActions", "UpdateCharacterLocomotion", "UpdateCharacterMoveToItemLocator",
            "StartCharacterAnimationsBasedOnCurrentActions", "UpdateSocialCluster",
            "UpdateCharacterAutonomy", "UpdateSocialGroupActivity", "UpdateSocialGroups", "UpdateCharacterRelationships", "UpdateTogetherEnergy",
            "UpdateGroupRelationships", "UpdateCharacterWants", "UpdateCharacterGrowingUp", "UpdateCharacterPregnancy",
            "UpdateCharacterSchoolEnrollment", "UpdateCharacterOccupations", "GenerateMail", "GenerateNewspaper", "UpdateTownRepopulation",
            "UpdateCharacterEquipmentFromGenome", "UpdateInventoryItemsWithTimers", "UpdateBrokenItemsToSpawnPuddles", "SpreadFireFromItemToCharacters",
            "UpdateItemsOnFire", "DeathEvent", "SetScheduledOccupationEvent", "GiveStoryCardToPlayer", "UpdateCharacterWriteNeeds",
            "UpdateCharacterPersonalities", "UpdateCharacterCurrentPositionMemories", "UpdateCharacterSocialGroup", "UpdateCharacterClearOfferedWants",
            "UpdateCharacterHouseholdMemories", "UpdateCharacterMemories", "ClearCharacterMemories", "UpdateCharacterNeeds", "UpdateCharacterLearningSkills",
            "UpdateCharacterGoals", "UpdateTownAutonomy", "UpdateCharacterTownAutonomyWalk", "UpdateCharacterAssignedSlots", "UpdatePlayerBills",
            "UpdateItemUsage", "ResetItemSpawners", "SpawnItemOnItemSpawners", "GenerateRequests", "UpdateLoopRequests",
        };

        private void Awake() => Instance = this;

        private void OnDestroy() => Leave();

        // ---------- host ----------

        public void Host(int port)
        {
            Backup();
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start();
            IsHost = true;
            if (Steam.Available && DataPathPatch.Override == null) Steam.Host();   // never a real lobby from the test environment
            Status = "hosting";
            Plugin.Log.LogInfo("hosting on " + port + ", game build " + GameBuild);
        }

        private IEnumerator SendWorld(Peer peer)
        {
            while (!SavedGameManager.Instance.IsGameLoaded || GameLoadingManager.Instance.RunningRequestCount > 0) yield return null;
            while (!_backup.IsCompleted) yield return null;   // saving now would pull the files from under the backup
            Plugin.Log.LogInfo("saving world for new player");
            float t0 = Time.realtimeSinceStartup;
            peer.SentItems = ItemSync.Baseline();   // what changes from here on is sent as a difference
            peer.Known = NewArrivals.Everybody();
            peer.Held = new List<(Msg, byte[])>();
            GameSavingManager.Instance.CreateRequest(false, false);
            yield return null;
            while (GameSavingManager.Instance.PendingRequestCount + GameSavingManager.Instance.RunningRequestCount > 0) yield return null;
            string dir = SavedGameManager.Instance.CurrentSavedGame.FilePath;
            var zip = System.Threading.Tasks.Task.Run(() => Zip(dir));
            while (!zip.IsCompleted) yield return null;
            if (zip.IsFaulted) { Plugin.Log.LogError(zip.Exception); peer.Close(); yield break; }
            peer.SendWorld(zip.Result);
            Plugin.Log.LogInfo($"world sent: {zip.Result.Length / 1048576f:F1} MB, {Time.realtimeSinceStartup - t0:F1}s");
        }

        private void HandleFromClient(Peer peer, Msg type, byte[] body)
        {
            if (type != Msg.Hello && !peer.HasWorld) { peer.Close(); return; }   // nothing before the version check
            using var r = new BinaryReader(new MemoryStream(body));
            switch (type)
            {
                case Msg.Hello:
                    int protocol = r.ReadInt32();
                    string version = r.ReadString();
                    if (protocol != Protocol || version != GameBuild || Peers.Count >= MaxPlayers)
                    {
                        Plugin.Log.LogWarning($"rejected client: protocol {protocol}, game {version}");
                        peer.Close();
                        return;
                    }
                    StartCoroutine(SendWorld(peer));
                    break;

                case Msg.Ready:
                    ulong household = r.ReadUInt64();
                    var asset = HouseholdManager.Instance.GetHouseholdByGUID(household);
                    if (asset == null) { peer.Close(); return; }
                    peer.Household = household;
                    peer.StoryDay = 0;
                    ProxyCopy.MoveIn(asset);
                    foreach (ulong lot in asset.Data.OwnedLots) KeepLotLoaded(lot);
                    peer.Ready = true;
                    RefreshOwners();
                    if (asset.Data.OwnedLots.Count > 0) DataSync.Publish(new[] { peer }, Kind.Household, household, false);   // otherwise its purchase is on the way
                    foreach (ulong c in asset.Data.Characters) DataSync.Publish(new[] { peer }, Kind.Character, c, false);
                    peer.Send(Msg.Welcome, w => w.Write(household));
                    Plugin.Log.LogInfo($"playing household {household}: client ready, plays " + asset.Data.GetHouseholdName());
                    break;

                case Msg.Order:
                    var o = Order.Read(r);
                    if (!peer.Ready || o.Characters.Count == 0 || !o.Characters.All(c => Owns(peer, c)))
                    {
                        Plugin.Log.LogWarning("order rejected: not the owner");
                        return;
                    }
                    o.Target.ItemInstanceID = Buildings.FromClient(o.Target.ItemInstanceID, o.Lot);
                    peer.Selected = o.Characters.ToList();
                    ulong orderGuid = AssetManager.GetNewGUID();
                    if (_orderedBy.Count > 1000) _orderedBy.Clear();
                    _orderedBy[orderGuid] = peer;
                    HouseholdContext.Run(peer, () => InteractionManager.Instance.AddToInteractionQueueOfCharactersAndCascadeToSocialGroup(o.Characters, new InteractionManager.NewInteractionValues
                    {
                        CurrentInteractionGUID = orderGuid,
                        InteractionSettingGUID = o.Interaction,
                        Characters = o.Characters,
                        Target = o.Target,
                        ItemSkinGUID = o.Skin,
                        LotGUID = o.Lot,
                    }));
                    BetaReport.Ordered(orderGuid, o.Interaction, o.Characters, peer);
                    Plugin.Log.LogInfo($"order {o.Interaction} for {o.Characters[0]}");
                    break;

                case Msg.Edit: DataSync.ApplyFromClient(peer, r); break;
                case Msg.Lot: LotSync.Apply(peer, r); break;
                case Msg.Trade: LotTrade.Apply(peer, r); break;
                case Msg.Proxy: ProxyCopy.Apply(peer, r); break;
                case Msg.Outcome: Outcomes.Receive(peer, r); break;
                case Msg.Card: Outcomes.ReceiveCard(peer, r); break;
                case Msg.Loaded: KeepLotLoaded(r.ReadUInt64()); break;

                case Msg.Package:
                    ulong arrived = NewArrivals.Unpack(body, true);
                    var family = HouseholdManager.Instance.GetHouseholdByGUID(arrived);
                    if (family == null) { peer.Close(); return; }
                    family.Data.OwnedLots.Clear();   // houses are only acquired through a purchase
                    peer.Known.Add(arrived);
                    foreach (ulong c in family.Data.Characters) peer.Known.Add(c);
                    break;

                case Msg.Inject:
                    ulong who = r.ReadUInt64();
                    if (!Owns(peer, who)) return;
                    var inject = Wire.From<InteractionToInject>(r.ReadText());
                    var other = CharacterManager.Instance.GetCharacterByGUID(r.ReadUInt64());
                    ulong injectSkin = r.ReadUInt64(), injectLot = r.ReadUInt64();
                    HouseholdContext.Run(peer, () => InteractionManager.Instance.InjectInteraction(CharacterManager.Instance.GetCharacterByGUID(who), inject, other, false, false, injectSkin, injectLot));
                    break;

                case Msg.Picked: Pickers.Answer(peer, r); break;
                case Msg.Travel: Travel.Receive(peer, r); break;
                case Msg.Report: BetaReport.Receive(peer, r); break;
                case Msg.Who: case Msg.Chat: Social.FromClient(peer, type, r); break;
                case Msg.View: { bool looking = r.ReadBoolean(); var at = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); peer.View = looking ? at : (Vector3?)null; } break;

                case Msg.Speed:
                    int speed = r.ReadInt32();
                    if (speed < 0 || speed >= Settings.Get<Timing>().TimeSpeeds.Length) return;
                    ParaTime.SetTimeSpeed(speed);
                    ParaTime.IsPausedByPlayer = r.ReadBoolean();
                    break;

                case Msg.Cancel:
                    ulong character = r.ReadUInt64(), cancelled = r.ReadUInt64();
                    if (!peer.Ready || !Owns(peer, character)) return;
                    BetaReport.CancelledByPlayer(cancelled);
                    InteractionManager.Instance.CancelInteractionFromQueue(character, cancelled, r.ReadUInt64(), r.ReadBoolean(), false);
                    break;
            }
        }

        public static bool Owns(Peer peer, ulong character) =>
            HouseholdManager.Instance.GetHouseholdByGUID(peer.Household)?.Data.Characters.Contains(character) == true;

        private readonly Dictionary<ulong, Peer> _owners = new Dictionary<ulong, Peer>();
        private readonly Dictionary<ulong, Peer> _orderedBy = new Dictionary<ulong, Peer>();
        public readonly List<Peer> RemoteHouseholds = new List<Peer>();   // one per household that is not the host's

        public Peer OwnerOf(ulong character) => character != 0 && _owners.TryGetValue(character, out var p) ? p : null;

        // Whose screen a window belongs on. Null means the host's.
        public Peer ScreenFor(OutcomeData data) =>
            data.Interaction != null && _orderedBy.TryGetValue(data.Interaction.GUID, out var p) && p.Ready ? p : OwnerOf(data.CharacterGUID) ?? HouseholdContext.Peer;

        public IEnumerable<ulong> PlayerHouseholds => IsHost
            ? Peers.Where(p => p.Ready).Select(p => p.Household).Append(HouseholdManager.Instance.CurrentHouseholdGUID).Distinct() : _playerHouseholds;

        public IEnumerable<ulong> PlayersLots => PlayerHouseholds.SelectMany(h => HouseholdManager.Instance.GetHouseholdByGUID(h)?.Data.OwnedLots ?? new List<ulong>());

        // Every frame, right after the game decided who belongs to the current household.
        public void RefreshOwners()
        {
            _owners.Clear();
            RemoteHouseholds.Clear();
            foreach (var peer in Peers)
            {
                if (!peer.Ready || peer.Household == HouseholdManager.Instance.CurrentHouseholdGUID || RemoteHouseholds.Any(p => p.Household == peer.Household)) continue;
                var household = HouseholdManager.Instance.GetHouseholdByGUID(peer.Household);
                if (household == null) continue;
                RemoteHouseholds.Add(peer);
                peer.Lots = household.Data.OwnedLots.Select(l => LotManager.Instance.GetLotByGUID(l)).Where(l => l != null).ToList();
                peer.LotGuids = peer.Lots.Select(l => l.GUID).ToList();
                foreach (ulong c in household.Data.Characters)
                {
                    _owners[c] = peer;
                    var character = CharacterManager.Instance.GetCharacterByGUID(c);
                    if (character != null) character.IsInHousehold = true;
                }
            }
        }

        public static void KeepLotLoaded(ulong lotGuid)
        {
            var lot = LotManager.Instance.GetLotByGUID(lotGuid);
            if (lot == null) return;
            // Already on its way (the guest's own house when joining): asking again would build it twice, one on top of the other.
            if (lot.LoadingFromImpostor) SavedGameManager.Instance.VisitedLots.AddUnique(lotGuid);
            else LotManager.Instance.ReplaceImpostorWithRealLot(lot, true);
        }

        private readonly Dictionary<ulong, string> _queues = new Dictionary<ulong, string>();
        private int _turn;

        private void BroadcastSnapshot()
        {
            if (!Peers.Any(p => p.Ready)) return;
            var characters = CharacterManager.Instance.Characters.Where(c => !c.IsDummy).ToList();
            var households = PlayerHouseholds.ToList();
            _turn++;
            // Nobody sees the ones without a model: once a second is enough for them.
            foreach (var c in characters)
                if (c.IsVisualLoaded || !_queues.ContainsKey(c.GUID) || (c.GUID + (ulong)_turn) % 10 == 0) _queues[c.GUID] = CharacterState.SerializeQueue(c);
            var queues = characters.Select(c => _queues[c.GUID]).ToList();
            foreach (var peer in Peers)
            {
                if (!peer.Ready || peer.Backlog > 5) continue;   // never pile up stale snapshots on a slow link
                peer.Send(Msg.Snapshot, w =>
                {
                    w.Write(ParaTime.TotalMinutes);
                    w.Write(ParaTime.TimeSpeedIndex);
                    w.Write(ParaTime.IsPaused);
                    w.Write(households.Count);
                    foreach (ulong h in households) w.Write(h);
                    w.Write(characters.Count);
                    for (int i = 0; i < characters.Count; i++)
                    {
                        ulong guid = characters[i].GUID;
                        w.Write(guid);
                        CharacterState.WriteTransform(w, characters[i].Data);
                        w.Write(characters[i].IsVisualLoaded);
                        bool changed = !peer.SentQueues.TryGetValue(guid, out var last) || last != queues[i];
                        w.Write(changed);
                        if (changed) { w.Write(queues[i]); peer.SentQueues[guid] = queues[i]; }
                    }
                });
            }
        }

        // ---------- client ----------

        private readonly List<ulong> _playerHouseholds = new List<ulong>();
        private HashSet<ulong> _requestedLots = new HashSet<ulong>();

        public void Join(string address, int port, bool sameHousehold)
        {
            SameHousehold = sameHousehold;
            var tcp = new TcpClient();
            tcp.Connect(address, port);
            JoinThrough(Peer.OverTcp(tcp, false));
        }

        public void JoinThrough(Peer server)
        {
            Server = server;
            Server.Send(Msg.Hello, w => { w.Write(Protocol); w.Write(GameBuild); });
            Status = "joining";
        }

        private bool _loading;

        private IEnumerator LoadWorld(byte[] zip)
        {
            _loading = true;   // what arrives meanwhile waits in the inbox
            Plugin.Log.LogInfo($"world received: {zip.Length / 1048576f:F1} MB");
            string dir = ModManager.Instance.MySavedGamesMod.FilePath + "/Online.saved";
            Unzip(zip, dir);
            var save = AssetManager.Instance.RegisterAsset(dir, AssetManager.GetNewGUID());
            save.ParentPackageAssetGUID = ModManager.Instance.MySavedGamesMod.GUID;
            ((AssetSavedGame)save).DoNotAutoSave = true;
            SavedGameManager.Instance.LoadGame(save.GUID);
            while (GameLoadingManager.State != State.Loading) yield return null;
            while (!SavedGameManager.Instance.IsGameLoaded) yield return null;

            IsClient = true;
            _allSystems = SystemManager.Instance.SystemsToUpdate;
            SystemManager.Instance.SystemsToUpdate = _allSystems.Where(s => !HostOnlySystems.Contains(s.GetType().Name)).ToList();
            foreach (var missing in HostOnlySystems.Except(_allSystems.Select(s => s.GetType().Name)))
                Plugin.Log.LogError("game update removed system " + missing);

            // Items this machine creates (build mode) get ids far from the host's.
            InstanceIDManager.Instance.LatestInstanceID += 1000000 * UnityEngine.Random.Range(1, 1000);
            NewArrivals.KnownByHost.Clear();
            NewArrivals.KnownByHost.UnionWith(NewArrivals.Everybody());
            LotSync.Reset();
            _loading = false;
            Plugin.Log.LogInfo($"joined, simulation systems off: {_allSystems.Count - SystemManager.Instance.SystemsToUpdate.Count}");

            ulong hostHousehold = HouseholdManager.Instance.CurrentHouseholdGUID;
            if (SameHousehold) PlayAs(hostHousehold);
            else if (Plugin.Testing) PlayAs(ulong.TryParse(Environment.GetEnvironmentVariable("PMP_PLAY"), out ulong wanted) ? wanted : PickHousehold(hostHousehold)?.GUID ?? hostHousehold);
            else Status = "choose";   // the panel offers the households and the character creator
        }

        public void PlayAs(ulong household)
        {
            Status = "moving in";
            Server.Send(Msg.Ready, w => w.Write(household));
        }

        public void CreateFamily()
        {
            Status = "creating";
            HouseholdManager.Instance.CreateNewHousehold(0);
        }

        // The host has prepared the household we asked for.
        private void Welcome(ulong household)
        {
            MyHousehold = household;
            var mine = HouseholdManager.Instance.GetHouseholdByGUID(household);
            if (household != HouseholdManager.Instance.CurrentHouseholdGUID)
            {
                var home = ZoneManager.Instance.GetLotPerimeterZoneObjectByGUID(mine.Data.OwnedLots.FirstOrDefault());
                SwitchHouseholdPatch.Allowed = true;
                try
                {
                    if (home != null) LotManager.Instance.ChangeHousehold(home);
                    else SavedGameManager.Instance.CurrentSavedGame.Data.CurrentHouseholdGUID = household;
                }
                finally { SwitchHouseholdPatch.Allowed = false; }
            }
            DataSync.Reset();
            DataSync.Rebase();
            Status = "playing";
            Plugin.Log.LogInfo("playing as " + mine.Data.GetHouseholdName());
        }

        private void ClientTick()
        {
            if (Status != "playing") return;
            foreach (ulong lot in PlayersLots.ToList()) if (_requestedLots.Add(lot)) KeepLotLoaded(lot);
            foreach (ulong lot in SavedGameManager.Instance.VisitedLots) if (_requestedLots.Add(lot)) Server.Send(Msg.Loaded, w => w.Write(lot));
            DataSync.ClientTick();
            Births.ClientTick();
            LotSync.Tick();
        }

        private void HandleFromHost(Msg type, byte[] body)
        {
            if (type == Msg.World) { StartCoroutine(LoadWorld(body)); return; }
            if (type == Msg.Snapshot) { ApplySnapshot(Wire.UnpackBytes(body)); return; }
            if (!IsClient) return;
            using var r = new BinaryReader(new MemoryStream(body));
            switch (type)
            {
                case Msg.Data: DataSync.ApplyFromHost(r); break;
                case Msg.Item: { ulong lot = r.ReadUInt64(), prefab = r.ReadUInt64(); bool active = r.ReadBoolean(); var item = JsonUtility.FromJson<AssetLotDataItem>(r.ReadText()); ItemSync.Apply(lot, item, prefab); ItemSync.Show(lot, item.InstanceID, active); } break;
                case Msg.ItemGone: for (int n = r.ReadInt32(); n > 0; n--) { ulong lot = r.ReadUInt64(); ItemSync.Remove(lot, r.ReadInt32()); } break;
                case Msg.Lot: LotSync.Apply(null, r); break;
                case Msg.Trade: LotTrade.Apply(null, r); break;
                case Msg.Proxy: ProxyCopy.Apply(null, r); break;
                case Msg.Welcome: Welcome(r.ReadUInt64()); break;
                case Msg.Package: NewArrivals.Unpack(body, false); NewArrivals.KnownByHost.UnionWith(NewArrivals.Everybody()); break;
                case Msg.Notify: StartCoroutine(Notify(Wire.From<NotificationData>(r.ReadString()))); break;
                case Msg.Outcome: Outcomes.Receive(null, r); break;
                case Msg.Birth: Births.Receive(r); break;
                case Msg.Pick: Pickers.Receive(r); break;
                case Msg.Check: BetaReport.Compare(r); break;
                case Msg.Who: case Msg.Chat: Social.FromHost(type, r); break;
            }
        }

        // News about a newborn can get here before the baby, and the game cannot show the portrait of somebody unknown.
        private static IEnumerator Notify(NotificationData news)
        {
            bool Known() => news.CharacterGUIDs == null || news.CharacterGUIDs.All(c => c == 0 || CharacterManager.Instance.GetCharacterByGUID(c) != null);
            for (float end = Time.unscaledTime + 30; !Known() && Time.unscaledTime < end;) yield return null;
            if (IsClient && Known()) NotificationManager.Instance.ShowNotification(news, false);
        }

        public static AssetHousehold PickHousehold(ulong except) => HouseholdManager.Instance.AllHouseholds.FirstOrDefault(h =>
            h.GUID != except && h.Data.Characters.Count > 0 && h.Data.OwnedLots.Count > 0
            && ZoneManager.Instance.GetLotPerimeterZoneObjectByGUID(h.Data.OwnedLots[0]) != null);

        private void ApplySnapshot(byte[] body)
        {
            if (!IsClient) return;
            BetaReport.SnapshotArrived();
            using var r = new BinaryReader(new MemoryStream(body));
            double minutes = r.ReadDouble();
            if (Math.Abs(minutes - ParaTime.TotalMinutes) > 0.5) ParaTime.TotalMinutes = minutes;
            ParaTime.TimeSpeedIndex = r.ReadInt32();
            ParaTime.IsPausedByPlayer = r.ReadBoolean();
            _playerHouseholds.Clear();
            for (int n = r.ReadInt32(); n > 0; n--) _playerHouseholds.Add(r.ReadUInt64());
            for (int n = r.ReadInt32(); n > 0; n--)
            {
                ulong guid = r.ReadUInt64();
                if (!_replicas.TryGetValue(guid, out var replica)) _replicas[guid] = replica = new Replica();
                replica.Read(r, CharacterManager.Instance.GetCharacterByGUID(guid));
            }
        }

        public void SendOrder(Order order)
        {
            order.Target.ItemInstanceID = Buildings.ToHost(order.Target.ItemInstanceID, ref order.Lot);
            Server.Send(Msg.Order, order.Write);
        }

        // ---------- both ----------

        public void Leave()
        {
            _listener?.Stop();
            Steam.Stop();
            _loading = false;
            foreach (var p in Peers) p.Close();
            Peers.Clear();
            Server?.Close();
            Server = null;
            if (_allSystems != null) SystemManager.Instance.SystemsToUpdate = _allSystems;
            _allSystems = null;
            _replicas.Clear();
            _requestedLots.Clear();
            _owners.Clear();
            RemoteHouseholds.Clear();
            LotSync.Reset();
            Births.Reset();
            IsHost = IsClient = false;
            Status = "";
        }

        private void Update()
        {
            Steam.Update();
            if (IsHost)
            {
                Births.RememberCamera();
                while (_listener.Pending()) Peers.Add(Peer.OverTcp(_listener.AcceptTcpClient(), true));
                foreach (var peer in Peers.ToList())
                {
                    while (peer.Inbox.TryDequeue(out var m))
                    {
                        if (m.type == Msg.Dropped) { Peers.Remove(peer); RefreshOwners(); Plugin.Log.LogInfo($"the player of household {peer.Household} left"); break; }
                        try { HandleFromClient(peer, m.type, m.body); }
                        catch (Exception e) { Plugin.Log.LogError(e); peer.Close(); }
                    }
                }
                if (Time.unscaledTime >= _nextSnapshot && SavedGameManager.Instance.IsGameLoaded)
                {
                    _nextSnapshot = Time.unscaledTime + SnapshotInterval;
                    using (BetaReport.Part("snapshot")) BroadcastSnapshot();
                }
                if (Peers.Any(p => p.Ready) && SavedGameManager.Instance.IsGameLoaded)
                {
                    using (BetaReport.Part("arrivals")) NewArrivals.HostTick(Peers);
                    using (BetaReport.Part("data")) DataSync.HostTick(Peers);
                    using (BetaReport.Part("items")) ItemSync.HostTick(Peers);
                }
                if (Peers.Any(p => p.Held != null) && SavedGameManager.Instance.IsGameLoaded) LotSync.Tick();   // also for those still loading
                ItemSync.SendDestroyed(Peers);
            }
            if (Server != null)
            {
                while (Server != null && !_loading && Server.Inbox.TryDequeue(out var m))
                {
                    if (m.type != Msg.Dropped)
                    {
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        try { using (BetaReport.Part("in " + m.type)) HandleFromHost(m.type, m.body); }
                        catch (Exception e) { Plugin.Log.LogError($"{m.type}: {e}"); }   // one bad update must not end the session
                        if (m.type != Msg.Snapshot || clock.ElapsedMilliseconds > 20) BetaReport.Did($"{(m.type == Msg.Data ? "Data " + (Kind)m.body[0] : m.type.ToString())} {clock.ElapsedMilliseconds} ms");
                    }
                    else
                    {
                        Plugin.Log.LogWarning("host closed the session");
                        bool playing = IsClient;
                        Leave();
                        Status = playing ? "connection lost" : "not admitted: check that everyone has the same game and mod version, and that there is room";
                        if (playing) SystemManager.Instance.RegisterMessage(new MessageUnloadGame());
                    }
                }
                if (IsClient && SavedGameManager.Instance.IsGameLoaded) using (BetaReport.Part("edits")) ClientTick();
                if (IsClient) using (BetaReport.Part("replicas"))
                    foreach (var kv in _replicas) kv.Value.Smooth(CharacterManager.Instance.GetCharacterByGUID(kv.Key));
            }
        }

        // A copy of the host's save before other people touch it. The last five are kept.
        private static System.Threading.Tasks.Task _backup = System.Threading.Tasks.Task.CompletedTask;

        private static void Backup()
        {
            string dir = SavedGameManager.Instance.CurrentSavedGame.FilePath, to = Application.persistentDataPath + "/ParalivesOnline backups";
            _backup = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    Directory.CreateDirectory(to);
                    File.WriteAllBytes($"{to}/{Path.GetFileNameWithoutExtension(dir)} {DateTime.Now:yyyy-MM-dd HH-mm-ss}.zip", Zip(dir));
                    foreach (var old in new DirectoryInfo(to).GetFiles("*.zip").OrderByDescending(f => f.LastWriteTime).Skip(5)) old.Delete();
                }
                catch (Exception e) { Plugin.Log.LogError("backup failed: " + e); }
            });
        }

        private static byte[] Zip(string dir)
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
                foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    using var to = zip.CreateEntry(file.Substring(dir.Length + 1).Replace('\\', '/'), System.IO.Compression.CompressionLevel.Fastest).Open();
                    using var from = File.OpenRead(file);
                    from.CopyTo(to);
                }
            return ms.ToArray();
        }

        // The package's own files carry the folder name, so they are renamed to match the new folder.
        private static void Unzip(byte[] data, string dir)
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            string root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
            using var zip = new ZipArchive(new MemoryStream(data));
            foreach (var entry in zip.Entries)
            {
                string name = entry.FullName;
                int at = name.IndexOf(".saved.", StringComparison.Ordinal);
                if (at > 0 && !name.Contains("/")) name = "Online" + name.Substring(at);
                string path = Path.GetFullPath(Path.Combine(dir, name));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("bad path in world: " + name);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using var from = entry.Open();
                using var to = File.Create(path);
                from.CopyTo(to);
            }
        }
    }

    public class Order
    {
        public ulong Interaction, Lot, Skin;
        public List<ulong> Characters;
        public InteractionTarget Target;

        public void Write(BinaryWriter w)
        {
            w.Write(Interaction); w.Write(Lot); w.Write(Skin);
            w.Write(Characters.Count);
            foreach (ulong c in Characters) w.Write(c);
            w.Write(Target.WorldPosition.x); w.Write(Target.WorldPosition.y); w.Write(Target.WorldPosition.z);
            w.Write(Target.CharacterGUID); w.Write(Target.ItemInstanceID); w.Write(Target.InventoryItemInstanceID);
            w.Write(Target.ItemSlotsGUID?.Count ?? -1);
            if (Target.ItemSlotsGUID != null) foreach (ulong s in Target.ItemSlotsGUID) w.Write(s);
        }

        // Counts need no cap: a frame from a client is at most 64 KB and reading past it throws.
        public static Order Read(BinaryReader r)
        {
            var o = new Order { Interaction = r.ReadUInt64(), Lot = r.ReadUInt64(), Skin = r.ReadUInt64(), Characters = new List<ulong>() };
            for (int n = r.ReadInt32(); n > 0; n--) o.Characters.Add(r.ReadUInt64());
            o.Target.WorldPosition = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            o.Target.CharacterGUID = r.ReadUInt64();
            o.Target.ItemInstanceID = r.ReadInt32();
            o.Target.InventoryItemInstanceID = r.ReadInt32();
            int slots = r.ReadInt32();
            if (slots >= 0) o.Target.ItemSlotsGUID = new List<ulong>();
            for (; slots > 0; slots--) o.Target.ItemSlotsGUID.Add(r.ReadUInt64());
            return o;
        }
    }
}
