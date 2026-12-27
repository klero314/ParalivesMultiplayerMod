using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Setting;
using Steamworks;
using Steamworks.Data;
using UnityEngine;

namespace ParalivesOnline
{
    // Checks the bot runs while connected. Results appear in the log as "TEST name PASS|FAIL".
    public static class SelfTest
    {
        internal static void Report(string name, bool ok, string detail = "") => Plugin.Log.LogInfo($"TEST {name} {(ok ? "PASS" : "FAIL")} {detail}");

        public static void Offline()
        {
            string json = JsonUtility.ToJson(new AssetHouseholdData { HouseholdName = "a\"b\\,{[", Biography = "ñ}]", Money = -5, Characters = { 1, ulong.MaxValue } });
            Report("fields-roundtrip", Fields.Join(Fields.Split(json)) == json);
            var data = new OutcomeData { CharacterGUID = ulong.MaxValue, ItemInstanceID = -1, Interaction = new AssetCharacterDataInteraction { GUID = 7 } };
            var back = Wire.From<OutcomeData>(Wire.Unpack(Wire.Pack(Wire.To(data))));
            Report("beta-same", BetaReport.Same("{\"Value\":5.12,\"N\":3}", "{\"Value\":5.9,\"N\":3}") && !BetaReport.Same("{\"N\":3}", "{\"N\":4}") && !BetaReport.Same("5.1", "9.2")
                                && BetaReport.Same("chair 1=0.5@1.00 -2.00 3.00", "chair 1=0.9@1.05 -2.00 3.00") && !BetaReport.Same("chair@1.00 -2.00 3.00", "chair@1.20 -2.00 3.00"));
            Report("wire-roundtrip", back.CharacterGUID == ulong.MaxValue && back.ItemInstanceID == -1 && back.Interaction.GUID == 7);
        }

        public static bool Playing = true;   // false while a test takes over from the bot

        // Steam's own transport between two ends on this PC: the part that does not need a second account.
        private class LoopServer : SocketManager
        {
            public Steam.Pipe Pipe;
            public override void OnConnecting(Connection c, ConnectionInfo i) => c.Accept();
            public override void OnConnected(Connection c, ConnectionInfo i) { base.OnConnected(c, i); Pipe = new Steam.Pipe(c); Pipe.Peer = new Peer(Pipe); }
            public override void OnMessage(Connection c, NetIdentity id, IntPtr data, int size, long n, long t, int ch) => Pipe.Receive(data, size, Peer.MaxClientFrame);
        }

        public static IEnumerator SteamLoop()
        {
            if (!Steam.Available) { Plugin.Log.LogInfo("TEST steam-transport SKIPPED, Steam is not running"); yield break; }
            var server = SteamNetworkingSockets.CreateNormalSocket<LoopServer>(NetAddress.From("127.0.0.1", 7891));
            var client = SteamNetworkingSockets.ConnectNormal<ConnectionManager>(NetAddress.From("127.0.0.1", 7891));
            Steam.Pipe sender = null;
            var big = new byte[20 * 1024 * 1024 + 3];
            new System.Random(5).NextBytes(big);
            float start = Time.realtimeSinceStartup;
            var got = new List<(Msg type, byte[] body)>();
            while (got.Count < 3 && Time.realtimeSinceStartup - start < 40)
            {
                server.Receive(64); client.Receive(64);
                if (sender == null && client.Connected)
                {
                    sender = new Steam.Pipe(client.Connection);
                    sender.Peer = new Peer(sender);
                    sender.Peer.Send(Msg.Hello, new byte[0]);
                    sender.Peer.Send(Msg.World, big);
                    sender.Peer.Send(Msg.Ready, new byte[] { 1, 2, 3 });
                }
                sender?.Flush();
                while (server.Pipe != null && server.Pipe.Peer.Inbox.TryDequeue(out var m)) got.Add(m);
                yield return null;
            }
            bool ok = got.Count == 3 && got[0].type == Msg.Hello && got[0].body.Length == 0 && got[1].type == Msg.World && got[1].body.SequenceEqual(big) && got[2].body.SequenceEqual(new byte[] { 1, 2, 3 });
            Report("steam-transport", ok, $"{got.Count} messages, 20 MB in {Time.realtimeSinceStartup - start:F1}s");
            client.Close(); server.Close();
        }

        private static AssetHouseholdData Home => HouseholdManager.Instance.CurrentHousehold.Data;

        public static IEnumerator Online()
        {
            yield return new WaitForSecondsRealtime(12);
            if (Environment.GetEnvironmentVariable("PMP_TEST") == "family") { Playing = false; yield return NewFamily(); Plugin.Log.LogInfo("TESTS DONE"); yield break; }
            if (Environment.GetEnvironmentVariable("PMP_TEST") is "home" or "cook" or "birth" or "orders") { yield return HomeTest.Client(); yield break; }
            if (Environment.GetEnvironmentVariable("PMP_TEST") == "card") { yield return Card(); Plugin.Log.LogInfo("TESTS DONE"); yield break; }
            if (Environment.GetEnvironmentVariable("PMP_TEST") == "misc") { Playing = false; yield return MiscTest.Client(); yield break; }
            if (Environment.GetEnvironmentVariable("PMP_TEST") == "see") { Playing = false; yield return SeeTest.Client(); yield break; }
            if (Environment.GetEnvironmentVariable("PMP_TEST") == "life") { Playing = false; yield return LifeTest.Client(); yield break; }
            if (Environment.GetEnvironmentVariable("PMP_TEST") == "beta") { yield return Faults(); yield break; }
            Report("no-spontaneous-edits", DataSync.Edits == 0, "edits=" + DataSync.Edits);

            int money = Home.Money;
            MoneyManager.Instance.ChangeMoney(-10);
            yield return new WaitForSecondsRealtime(4);
            Report("money-edit", Home.Money == money - 10, $"{money} -> {Home.Money}");

            ParaTime.SetTimeSpeed(1);
            yield return new WaitForSecondsRealtime(2);
            Report("time-speed", ParaTime.TimeSpeedIndex == 1);
            ParaTime.SetTimeSpeed(0);

            // an effect the UI asks for, without and with a result to show
            money = Home.Money;
            ulong me = Home.Characters.Last(), partner = Home.Characters.First();
            var gift = new Outcome { Type = OutcomeType.ChangeMoney, MoneyAmount = 25 };
            OutcomeManager.Instance.ProcessOutcome(gift, new OutcomeData { CharacterGUID = me });
            OutcomeManager.Instance.ProcessOutcome(gift, new OutcomeData { CharacterGUID = me }, true);
            yield return new WaitForSecondsRealtime(4);
            Report("outcome", Home.Money == money + 50, $"{money} -> {Home.Money}");
            yield return Card();

            var lot = HouseholdManager.Instance.CurrentPlayerHouseholdLots.FirstOrDefault(ItemSync.IsReal);
            var player = PlayerManager.Instance.Players[0];
            if (lot == null) { Report("build", false, "no loaded lot"); yield break; }
            SystemManager.Instance.RegisterMessage(new MessageSetPlayerBuildMode { PlayerIndex = 0 });
            yield return new WaitForSecondsRealtime(2);
            var chair = lot.LotItems.First(i => i != null && i.FloorPlacedOn != null && i.ItemsOnThis.Count == 0);
            var copy = JsonUtility.FromJson<AssetLotDataItem>(JsonUtility.ToJson(ItemManager.Instance.RootToAsset(chair)));
            copy.InstanceID = InstanceIDManager.Get();
            copy.Position += new Vector3(0.3f, 0, 0.3f);
            ItemSync.Apply(lot.GUID, copy);
            Report("build-create", ItemSync.Find(lot.GUID, copy.InstanceID) != null, "state " + player.State);
            var wall = SegmentManager.Instance.GetLotSegments(lot.GUID).OfType<SegmentWallObject>().First(w => w.WallSections.Count > 0 && w.WallSections[0].ColorsSideA?.Length > 0).WallSections[0];
            wall.ColorsSideA = wall.ColorsSideA.Select(c => UnityEngine.Color.red).ToArray();
            yield return new WaitForSecondsRealtime(1);
            SystemManager.Instance.RegisterMessage(new MessageSetPlayerLiveMode { PlayerIndex = 0 });
            yield return new WaitForSecondsRealtime(8);
            Plugin.Log.LogInfo($"TESTBUILD {lot.GUID} {copy.InstanceID} {wall.InstanceID}");   // the host side is checked by tools/compare.mjs
            yield return new WaitForSecondsRealtime(20);
            Playing = false;
            yield return NewFamily();
            Plugin.Log.LogInfo("TESTS DONE");
        }

        // Breaks things on purpose. tools/report.mjs, run on the host's folder, must show every one of them.
        private static IEnumerator Faults()
        {
            for (int i = 0; i < 5; i++) { Debug.LogException(new InvalidOperationException("provoked fault " + i)); yield return null; }
            var who = CharacterManager.Instance.GetCharacterByGUID(Home.Characters.Last()).Data;
            who.LastGrowthSpurtHad += 500;
            var lot = HouseholdManager.Instance.CurrentPlayerHouseholdLots.First(ItemSync.IsReal);
            var item = lot.LotItems.First(i => ItemSync.Travels(i) && i.ItemsOnThis.Count == 0);
            Plugin.Log.LogInfo($"provoked: growth spurt of {who.FullName}, item {item.InstanceID} {item.name} gone");
            ItemSync.Remove(lot.GUID, item.InstanceID);
            BetaReport.Note("provoked note ñ");
            yield return new WaitForSecondsRealtime(75);
            Plugin.Log.LogInfo("TESTS DONE");
            yield return new WaitForSecondsRealtime(4);
            Session.Instance.Leave();
        }

        // Talks to a relative until the bar fills up, then plays the first card on offer.
        private static IEnumerator Card()
        {
            var talkers = Home.Characters.OrderByDescending(c => CharacterManager.Instance.GetCharacterByGUID(c).Data.Age).ToList();   // babies do not talk
            ulong me = talkers[0], partner = talkers[Math.Min(1, talkers.Count - 1)];
            Playing = false;
            var settings = Settings.Get<Interactions>();
            var chat = settings.GetInteractionByGUID(settings.DefaultHangoutInteraction);
            if (chat == null || CharacterManager.Instance.GetCharacterByGUID(partner).Data.Age < 3 || me == partner) { Report("card", false, "nobody to talk to"); yield break; }
            Vector3 at = CharacterManager.Instance.GetCharacterByGUID(partner).Data.Position;
            Session.Instance.SendOrder(new Order { Interaction = chat.GUID, Lot = LotManager.Instance.GetLotFromPosition(at), Characters = new List<ulong> { me },
                Target = new InteractionTarget { CharacterGUID = partner, WorldPosition = at, ItemInstanceID = -1, InventoryItemInstanceID = -1 } });
            SocialGroup group = null;
            for (int i = 0; i < 150 && !(group?.TogetherEnergy >= 1f); i++)
            {
                yield return new WaitForSecondsRealtime(1);
                group = SavedGameManager.Instance.CurrentSavedGame.Data.SocialGroupData.SocialGroups.Find(g => g.CharactersInGroup.Contains(me));
            }
            if (!(group?.TogetherEnergy >= 1f)) { Report("card", false, $"{chat.DisplayName}: group {group?.CharactersInGroup.Count}, energy {group?.TogetherEnergy}"); Playing = true; yield break; }
            group.CharacterChoices = TogetherManager.Instance.PickCharacterCards(group);
            yield return new WaitForSecondsRealtime(3);   // several updates arrive while the player reads the cards
            var now = SocialGroupManager.Instance.GetSocialGroupByGUID(group.GUID);
            var card = now.CharacterChoices.SelectMany(c => c.Value.Select(v => (who: c.Key, choice: v))).FirstOrDefault(c => c.who == me);
            Report("cards-stay-open", ReferenceEquals(now, group) && card.who == me, $"{now.CharacterChoices.Count} characters with cards");
            if (card.who != me) yield break;
            int used = now.TogetherCardsUsed;
            var result = TogetherManager.Instance.ProcessOutcomes(true, card.choice.CardGUID, me, now, partner, new List<ulong>(), 0);
            yield return new WaitForSecondsRealtime(3);
            Plugin.Log.LogInfo($"card {card.choice.CardGUID}: shown outcomes {result != null}, used {used} -> {now.TogetherCardsUsed}");
            var live = SavedGameManager.Instance.CurrentSavedGame.Data.SocialGroupData.SocialGroups.Find(g => g.CharactersInGroup.Contains(me));
            Report("card", live == null || live.TogetherEnergy < 1f, $"energy {live?.TogetherEnergy}, same conversation {ReferenceEquals(live, now)}, id {live?.GUID} was {now.GUID}, used {live?.TogetherCardsUsed}");
            TogetherManager.Instance.ProcessOutcomes(true, card.choice.CardGUID, me, live ?? now, partner, new List<ulong>(), 0);   // the host log must say "card rejected"
            yield return new WaitForSecondsRealtime(2);
            Playing = true;
        }

        // Creates a family and buys it a home, the way the panel and the town map do.
        public static IEnumerator NewFamily()
        {
            Session.Instance.CreateFamily();
            yield return new WaitForSecondsRealtime(6);
            var family = HouseholdManager.Instance.CurrentHousehold;
            Report("family-created", family.IsTemporaryHousehold && family.Data.Characters.Count == 1, family.GUID.ToString());
            int money = family.Data.Money;
            SystemManager.Instance.RegisterMessage(new MessageSetPlayerLiveMode { PlayerIndex = 0 });
            yield return new WaitForSecondsRealtime(3);
            var types = Settings.Get<Setting.LotTypes>();
            var home = LotManager.Instance.Lots.Where(l => types.GetLotTypeByGUID(l.Data.LotTypeGUID)?.CanPurchase == true)
                .Select(l => ZoneManager.Instance.GetLotPerimeterZoneObjectByGUID(l.GUID)).FirstOrDefault(z => z != null && z.HouseholdOwnerGUID == 0 && z.IsUsingProxyPremadeLot);
            if (home == null) { Report("family-home", false, "no pre-built house for sale"); yield break; }
            var window = UI.Get<UILotInfo>(0);
            HarmonyLib.Traverse.Create(window).Field("_lot").SetValue(home);
            HarmonyLib.Traverse.Create(window).Field("_lotCost").SetValue(1000);
            HarmonyLib.Traverse.Create(window).Method("BuyLot").GetValue();
            yield return new WaitForSecondsRealtime(12);
            Report("family-home", family.Data.OwnedLots.Count == 1 && ItemSync.IsReal(LotManager.Instance.GetLotByGUID(family.Data.OwnedLots[0])), string.Join(",", family.Data.OwnedLots));
            Report("family-paid", family.Data.Money == money - 1000, $"{money} -> {family.Data.Money}");
            Report("family-playing", Session.Instance.Status == "playing" && Session.Instance.MyHousehold == family.GUID, Session.Instance.Status);
            ulong me = family.Data.Characters[0];
            CharacterManager.Instance.SelectCharacter(me, 0);
            var c = CharacterManager.Instance.GetCharacterByGUID(me);
            var from = c.Data.Position;
            var to = from + new Vector3(3, 0, 0);
            var settings = Settings.Get<Setting.Interactions>();
            var floor = new List<ulong>();
            settings.GetAllChildrenInteractionsOfGroup(floor, settings.FloorInteractions);
            InteractionManager.Instance.AddToInteractionQueueOfSelectedCharactersFromPlayerInput(0, floor.Find(g => settings.GetInteractionByGUID(g)?.DisplayName == "GoHere"),
                new InteractionTarget { WorldPosition = to, ItemInstanceID = -1, InventoryItemInstanceID = -1 }, LotManager.Instance.GetLotFromPosition(to));
            yield return new WaitForSecondsRealtime(8);
            Report("family-walks", (c.Data.Position - from).magnitude > 1f, $"{from} -> {c.Data.Position}");
        }

        // The data and items of the players' households, compared field by field by tools/compare.mjs.
        public static IEnumerator Dump()
        {
            using var file = new StreamWriter(DataPathPatch.Override + "/dump.csv") { AutoFlush = true };
            while (Session.Active)
            {
                yield return new WaitForSecondsRealtime(5);
                long ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                foreach (ulong h in Session.Instance.PlayerHouseholds.ToList())
                {
                    var household = HouseholdManager.Instance.GetHouseholdByGUID(h);
                    if (household == null) continue;
                    Write(file, ms, Kind.Household, h);
                    foreach (ulong c in household.Data.Characters) Write(file, ms, Kind.Character, c);
                    foreach (ulong l in household.Data.OwnedLots)
                    {
                        var lot = LotManager.Instance.GetLotByGUID(l);
                        if (!ItemSync.IsReal(lot)) { file.WriteLine($"{ms},Lot,{l},real,0"); continue; }
                        foreach (var item in lot.LotItems.ToList())
                            if (ItemSync.Travels(item)) file.WriteLine($"{ms},Item,{item.InstanceID},{item.name.Replace(',', ' ')},{ItemSync.Fingerprint(item)}/{(item.gameObject.activeInHierarchy ? "on" : "OFF")} {((Vector3)item.CubeTransform.LocalPosition).ToString("F3").Replace(',', ';')} {item.transform.localEulerAngles.y:F0} on={(item.ItemPlacedOn != null ? item.ItemPlacedOn.InstanceID : 0)} skin={item.CurrentSkinGUID} {string.Join("|", item.StateValues.Select(s => s.Key + "=" + s.Value.ToString("F2")))}");
                        foreach (var w in SegmentManager.Instance.GetLotSegments(l).OfType<SegmentWallObject>())
                            foreach (var s in w.WallSections) file.WriteLine($"{ms},Wall,{s.InstanceID},color,{(s.ColorsSideA == null ? "" : string.Join("/", s.ColorsSideA.Select(ColorUtility.ToHtmlStringRGB)))}");
                    }
                }
                file.WriteLine($"{ms},End,0,0,0");
            }
        }

        private static void Write(StreamWriter file, long ms, Kind kind, ulong guid)
        {
            var fields = DataSync.Read(kind, guid);
            if (fields == null) return;
            foreach (var f in fields) if (DataSync.Travels(kind, f.Key)) file.WriteLine($"{ms},{kind},{guid},{f.Key},{(f.Value.Length < 9000 ? f.Value.Replace(',', ';') : "#" + f.Value.GetHashCode() + "/" + f.Value.Length)}");
        }
    }
}
