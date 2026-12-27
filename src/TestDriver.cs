using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Setting;
using UnityEngine;

namespace ParalivesOnline
{
    // Plays an instance without a human. PMP_AUTO = "host" (opens a world and hosts it) or "bot" (joins and gives orders).
    public class TestDriver : MonoBehaviour
    {
        public static readonly string Mode = NullIfEmpty(Environment.GetEnvironmentVariable("PMP_AUTO"));
        private static string NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? null : s;

        private IEnumerator Start()
        {
            while (SystemManager.Instance == null || SavedGameManager.Instance == null || ModManager.Instance?.MySavedGamesMod == null
                   || !(PlayerManager.Instance?.Players.Count > 0) || SystemManager.Instance.SystemsToUpdate.Count == 0) yield return null;
            yield return new WaitForSecondsRealtime(3);
            Plugin.Log.LogInfo("menu ready");
            SelfTest.Offline();
            yield return Mode == "host" ? RunHost() : RunBot();
        }

        private IEnumerator RunHost()
        {
            var saved = SavedGameManager.Instance.GetMostRecentSavedData();
            if (saved != null) SavedGameManager.Instance.LoadGame(saved.GUID);
            else SavedGameManager.Instance.LoadNewGame(Settings.Get<NewGame>().DefaultTownGUID);
            while (GameLoadingManager.State != State.Loading) yield return null;
            while (!SavedGameManager.Instance.IsGameLoaded) yield return null;
            Plugin.Log.LogInfo("GAME LOADED");
            if (!HouseholdManager.Instance.HasCurrentHousehold)
                LotManager.Instance.ChangeHousehold(ZoneManager.Instance.GetLotPerimeterZoneObjectByGUID(Session.PickHousehold(0).Data.OwnedLots[0]));
            bool shared = Environment.GetEnvironmentVariable("PMP_HOUSE") == "same" && Environment.GetEnvironmentVariable("PMP_TEST") == "card";
            int Talkers(AssetHousehold h) => h.Data.Characters.Count(c => CharacterManager.Instance.GetCharacterByGUID(c)?.Data.Age >= 18);
            if ((shared || Environment.GetEnvironmentVariable("PMP_TEST") == "chat") && Talkers(HouseholdManager.Instance.CurrentHousehold) < 2)   // a family that can talk among themselves
                LotManager.Instance.ChangeHousehold(HouseholdManager.Instance.AllHouseholds.Where(h => Talkers(h) >= 2).SelectMany(h => h.Data.OwnedLots).Select(ZoneManager.Instance.GetLotPerimeterZoneObjectByGUID).First(z => z != null));
            yield return new WaitForSecondsRealtime(shared ? 12 : 3);
            ParaTime.SetTimeSpeed(0);
            Session.Instance.Host(Panel.Port);
            if (Environment.GetEnvironmentVariable("PMP_TEST") == "alone") { ParaTime.SetTimeSpeed(1); yield break; }   // the game by itself, to compare its pauses
            StartCoroutine(Record());
            StartCoroutine(SelfTest.Dump());
            if (Environment.GetEnvironmentVariable("PMP_TEST") is "home" or "cook" or "birth" or "orders") StartCoroutine(HomeTest.Host());
            else if (Environment.GetEnvironmentVariable("PMP_TEST") == "misc") StartCoroutine(MiscTest.Host());
            else if (Environment.GetEnvironmentVariable("PMP_TEST") == "see") StartCoroutine(SeeTest.Host());
            else if (Environment.GetEnvironmentVariable("PMP_TEST") == "life") StartCoroutine(LifeTest.Host());
            else if (Environment.GetEnvironmentVariable("PMP_TEST") == "chat") { CharacterManager.Instance.SelectCharacter(HouseholdManager.Instance.GetCharactersInCurrentHousehold().First(), 0); StartCoroutine(Chat("host")); }
            else StartCoroutine(SelfTest.SteamLoop());
        }

        // -Test chat: each side says something, both must receive it and see two names.
        private static IEnumerator Chat(string side)
        {
            while (!(Session.Active && Social.Players.Count > 1)) yield return null;
            yield return new WaitForSecondsRealtime(5);
            Social.Say($"hola desde {side} <size=300>ñ");
            yield return new WaitForSecondsRealtime(5);
            Social.Open();
            yield return new WaitForSecondsRealtime(1);
            bool ok = Social.Log.Exists(l => l.Contains("desde host ‹size=300›ñ")) && Social.Log.Exists(l => l.Contains("desde client")) && Social.Players.TrueForAll(p => p.character != 0);
            SelfTest.Report("chat", ok && Social.Typing, $"typing {Social.Typing}, players {string.Join("; ", Social.Players)}, log {string.Join(" | ", Social.Log)}");
            ScreenCapture.CaptureScreenshot($"{DataPathPatch.Override}/chat.png");

            // The host selects a relative: the name must leave the first Para and follow, on both screens.
            ulong before = Social.Players[0].character;
            yield return new WaitForSecondsRealtime(3);
            if (side == "host") CharacterManager.Instance.SelectCharacter(HouseholdManager.Instance.GetCharactersInCurrentHousehold().Last(c => c != before), 0);
            yield return new WaitForSecondsRealtime(5);
            ulong after = Social.Players[0].character;
            SelfTest.Report("chat-switch", after != before && Social.Players.Count == 2, $"host name {before} -> {after}, players {Social.Players.Count}");
            ScreenCapture.CaptureScreenshot($"{DataPathPatch.Override}/switch.png");
        }

        private IEnumerator RunBot()
        {
            while (Session.Instance.Server == null)
            {
                try { Session.Instance.Join("127.0.0.1", Panel.Port, Environment.GetEnvironmentVariable("PMP_HOUSE") == "same"); }
                catch (System.Net.Sockets.SocketException) { }
                yield return new WaitForSecondsRealtime(2);
            }
            while (Session.Instance.Status != "playing") yield return null;
            StartCoroutine(Record());
            StartCoroutine(SelfTest.Dump());
            StartCoroutine(Screenshots());
            StartCoroutine(SelfTest.Online());

            var settings = Settings.Get<Interactions>();
            var floor = new List<ulong>();
            settings.GetAllChildrenInteractionsOfGroup(floor, settings.FloorInteractions);
            Plugin.Log.LogInfo("floor interactions: " + string.Join(", ", floor.Select(g => settings.GetInteractionByGUID(g)?.DisplayName)));
            ulong me = HouseholdManager.Instance.GetCharactersInCurrentHousehold().Last();
            CharacterManager.Instance.SelectCharacter(me, 0);
            if (Environment.GetEnvironmentVariable("PMP_TEST") == "chat") StartCoroutine(Chat("client"));
            var rng = new System.Random(1);
            var script = new[] { "GoHere", "GoHere", "SitOnFloor", "GoHere", "Dance" }
                .Select(n => floor.Find(g => settings.GetInteractionByGUID(g)?.DisplayName == n)).ToArray();
            int step = 0;
            while (Session.IsClient && SelfTest.Playing)
            {
                var c = CharacterManager.Instance.GetCharacterByGUID(me);
                var to = c.Data.Position + new Vector3(rng.Next(-5, 6), 0, rng.Next(-5, 6));
                ulong order = script[step++ % script.Length];
                InteractionManager.Instance.AddToInteractionQueueOfSelectedCharactersFromPlayerInput(0, order,
                    new InteractionTarget { WorldPosition = to, ItemInstanceID = -1, InventoryItemInstanceID = -1 }, LotManager.Instance.GetLotFromPosition(to));
                Plugin.Log.LogInfo($"bot orders {settings.GetInteractionByGUID(order)?.DisplayName} to {to}");
                yield return new WaitForSecondsRealtime(8);
            }
        }

        private static IEnumerator Screenshots()
        {
            for (int i = 0; ; i = (i + 1) % 6)
            {
                yield return new WaitForSecondsRealtime(5);
                ScreenCapture.CaptureScreenshot($"{DataPathPatch.Override}/shot{i}.png");
            }
        }

        // Same rows on both sides, compared by tools/compare.py.
        private static IEnumerator Record()
        {
            using var csv = new StreamWriter(DataPathPatch.Override + "/state.csv") { AutoFlush = true };
            csv.WriteLine("ms,guid,visual,x,y,z,interaction,leaf,minutes");
            while (Session.Active)
            {
                long ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                foreach (var c in CharacterManager.Instance.Characters)
                {
                    if (c.IsDummy) continue;
                    var d = c.Data;
                    var run = d.CurrentInteractionsInQueue.Find(i => i.State == AssetCharacterDataInteractionState.Running && i.IsActionPerformedVisually);
                    csv.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3:F2},{4:F2},{5:F2},{6},{7},{8:F2}", ms, c.GUID, c.IsVisualLoaded ? 1 : 0,
                        d.Position.x, d.Position.y, d.Position.z, run?.InteractionSettingGUID ?? 0, run?.AnimationContainerPlayingData?.CurrentlyPlayingAnimation?.GUID ?? 0, ParaTime.TotalMinutes));
                }
                yield return new WaitForSecondsRealtime(0.25f);
            }
        }
    }
}
