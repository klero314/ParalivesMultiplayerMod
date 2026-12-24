using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Setting;
using UnityEngine;

namespace ParalivesOnline
{
    // -Test misc: a guest adopts, invites somebody through the "choose a character" window and sells the house.
    public static class MiscTest
    {
        private static void Report(string name, bool ok, string detail = "") => Plugin.Log.LogInfo($"TEST {name} {(ok ? "PASS" : "FAIL")} {detail}");
        private static AssetCharacter Get(ulong c) => CharacterManager.Instance.GetCharacterByGUID(c);
        private static AssetCharacter Adult(AssetHousehold h) => h.Data.Characters.Select(Get).First(c => c.Data.Age >= 18);
        private static ulong CoParent(AssetCharacter c) =>
            c.Data.Relationships.FirstOrDefault(r => r.RelationshipLabelData.Any(l => l.LabelGUID == Settings.Get<RelationshipLabels>().CoParentLabel))?.With ?? 0;
        private static TownAutonomyRule Visit => Settings.Get<Autonomy>().TownAutonomyRules.FirstOrDefault(r => r.DisplayName.ToLower().Contains("visit")) ?? Settings.Get<Autonomy>().TownAutonomyRules[0];

        public static IEnumerator Host()
        {
            while (!Session.Instance.Peers.Any(p => p.Ready)) yield return null;
            var home = HouseholdManager.Instance.GetHouseholdByGUID(Session.Instance.Peers.First(p => p.Ready).Household);
            var me = Adult(home);
            var friend = CharacterManager.Instance.Characters.First(c => !c.IsDummy && !c.IsInHousehold && !c.DoNotLoadVisual && !c.Data.IsDeadOrTakenAway && c.Data.Age >= 18 && c.Household != home);
            RelationshipManager.Instance.UnlockLabel(me.GUID, friend.GUID, Settings.Get<RelationshipLabels>().CoParentLabel, true);
            var player = PlayerManager.Instance.HybridPlayer1.Player;
            ulong follow = player.CameraCurrentCharacterFollowTarget;
            ulong lot = home.Data.OwnedLots[0];
            foreach (ulong c in home.Data.Characters) Get(c).Data.Occupations.Clear();   // nobody leaves for work
            HouseholdManager.Instance.PlaceCharactersAtFrontLotSegment(home.Data.Characters.Select(Get).ToList(), lot);
            int lots = home.Data.OwnedLots.Count, money = 0, family = home.Data.Characters.Count;
            bool seen = false, moved = false, invited = false;
            for (float end = Time.realtimeSinceStartup + 150; Time.realtimeSinceStartup < end && home.Data.OwnedLots.Count == lots; money = home.Data.Money)
            {
                seen |= UI.Get<UISelectCharacters>(0).IsVisible || UI.Get<UIBabyIsBorn>(0).IsVisible;
                moved |= player.CameraCurrentCharacterFollowTarget != follow;
                invited |= friend.Data.CurrentTownAutonomyRule == Visit.GUID;
                yield return null;
            }
            Report("misc-not-on-host-screen", !seen && !moved, $"window {seen}, camera moved {moved}");
            Report("misc-host-has-baby", home.Data.Characters.Count == family + 1, $"{family} -> {home.Data.Characters.Count}");
            Report("misc-host-invited", invited, Visit.DisplayName);
            yield return new WaitForSecondsRealtime(3);
            Report("misc-host-nobody-inside", home.Data.Characters.Select(Get).All(c => LotManager.Instance.GetLotFromPosition(c.Data.Position) != lot));
            Report("misc-host-sold", home.Data.OwnedLots.Count == lots - 1, $"{lots} -> {home.Data.OwnedLots.Count}, money {home.Data.Money}");
            Plugin.Log.LogInfo("HOST DONE");
        }

        private static IEnumerator Choose(string name, Outcome outcome, AssetCharacter me, ulong friend)
        {
            var window = UI.Get<UISelectCharacters>(0);
            OutcomeManager.Instance.ProcessOutcome(outcome, new OutcomeData { CharacterGUID = me.GUID });
            for (int i = 0; i < 20 && !window.IsVisible; i++) yield return new WaitForSecondsRealtime(0.5f);
            Report(name + "-window", window.IsVisible);
            if (!window.IsVisible) yield break;
            yield return new WaitForSecondsRealtime(1);
            window.SetSelectedCharacters(new List<AssetCharacter> { Get(friend) });
            window.OnValidateClicked();
        }

        public static IEnumerator Client()
        {
            var home = HouseholdManager.Instance.CurrentHousehold;
            var me = Adult(home);
            CharacterManager.Instance.SelectCharacter(me.GUID, 0);
            for (int i = 0; i < 20 && CoParent(me) == 0; i++) yield return new WaitForSecondsRealtime(0.5f);
            ulong friend = CoParent(me);
            Report("misc-friend", friend != 0, Get(friend)?.Data.FullName);

            yield return Choose("invite", new Outcome { Type = OutcomeType.OpenNPCPickerAndInjectTownAutonomyRuleTargettingOwnLot, TownAutonomyRule = Visit.GUID }, me, friend);

            var before = home.Data.Characters.ToList();
            Plugin.Log.LogInfo($"adopter carries {me.Data.CarryingCharacterGUID}");   // with a baby in the arms the game refuses
            yield return Choose("adopt", new Outcome { Type = OutcomeType.AdoptABabyAndPickItUp }, me, friend);
            var naming = UI.Get<UIBabyIsBorn>(0);
            for (int i = 0; i < 40 && !naming.IsVisible; i++) yield return new WaitForSecondsRealtime(0.5f);
            var baby = home.Data.Characters.Except(before).Select(Get).FirstOrDefault();
            Report("adopt-naming", naming.IsVisible && baby != null, baby?.Data.FullName);
            if (naming.IsVisible) naming.ConfirmAndClose();
            yield return new WaitForSecondsRealtime(3);
            Report("adopt-both-parents", baby != null && new[] { me.GUID, friend }.All(p => baby.Data.Relationships.Any(r => r.With == p && r.RelationshipLabelData.Count > 0)));

            int money = home.Data.Money;
            ulong lot = home.Data.OwnedLots[0];
            var window = UI.Get<UILotInfo>(0);
            Traverse.Create(window).Field("_lot").SetValue(ZoneManager.Instance.GetLotPerimeterZoneObjectByGUID(lot));
            Traverse.Create(window).Field("_lotCost").SetValue(5000);
            window.SellLot();
            yield return new WaitForSecondsRealtime(8);
            Report("sell", !home.Data.OwnedLots.Contains(lot) && home.Data.Money == money + 5000, $"money {money} -> {home.Data.Money}, status {Session.Instance.Status}");
            Report("sell-nobody-inside", home.Data.Characters.Select(Get).All(c => LotManager.Instance.GetLotFromPosition(c.Data.Position) != lot));
            var from = me.Data.Position;
            var all = Settings.Get<Interactions>();
            var floor = new List<ulong>();
            all.GetAllChildrenInteractionsOfGroup(floor, all.FloorInteractions);
            var to = from + new Vector3(4, 0, 0);
            InteractionManager.Instance.AddToInteractionQueueOfSelectedCharactersFromPlayerInput(0, floor.Find(g => all.GetInteractionByGUID(g)?.DisplayName == "GoHere"),
                new InteractionTarget { WorldPosition = to, ItemInstanceID = -1, InventoryItemInstanceID = -1 }, LotManager.Instance.GetLotFromPosition(to));
            for (int i = 0; i < 25 && (me.Data.Position - from).magnitude <= 1f; i++) yield return new WaitForSecondsRealtime(1);   // may put the baby down first
            Report("sell-still-playing", (me.Data.Position - from).magnitude > 1f, $"{from} -> {me.Data.Position}");
            Plugin.Log.LogInfo("TESTS DONE");
        }
    }
}
