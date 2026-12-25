using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Setting;
using UnityEngine;

namespace ParalivesOnline
{
    // -Test home: a client's character sleeps, showers, cooks, eats and has twins, using the same calls as the menus.
    public static class HomeTest
    {
        private static readonly string Flag = DataPathPatch.Override + "/../../birth.flag";   // the client tells the host when to start labour
        private static AssetHousehold Remote => HouseholdManager.Instance.GetHouseholdByGUID(Session.Instance.Peers.First(p => p.Ready).Household);
        private static AssetCharacter Adult(AssetHousehold h) => h.Data.Characters.Select(g => CharacterManager.Instance.GetCharacterByGUID(g)).First(c => c.Data.Age >= 18);

        // The client simulates nothing, so any money it changes outside a menu would be counted twice.
        [HarmonyLib.HarmonyPatch(typeof(MoneyManager), nameof(MoneyManager.ChangeMoney))]
        private static class MoneyTrace { private static void Prefix(int amount) { if (Plugin.Testing) Plugin.Log.LogInfo($"money {amount}, preview {Outcomes.Preview}: {new System.Diagnostics.StackTrace(2).ToString().Replace("\n", " < ").Replace("\r", "")}"); } }

        [HarmonyLib.HarmonyPatch(typeof(CharacterManager), nameof(CharacterManager.StopCarryingCharacterOnFloor))]
        private static class DropTrace { private static void Prefix(AssetCharacter carryingCharacter) { if (Plugin.Testing) Plugin.Log.LogInfo($"{carryingCharacter?.Data.FullName} puts down: {new System.Diagnostics.StackTrace(2).ToString().Replace("\n", " < ").Replace("\r", "")}"); } }

        private static void Report(string name, bool ok, string detail) => Plugin.Log.LogInfo($"TEST {name} {(ok ? "PASS" : "FAIL")} {detail}");

        public static IEnumerator Host()
        {
            File.Delete(Flag);
            while (!Session.Instance.Peers.Any(p => p.Ready)) yield return null;
            foreach (ulong g in Remote.Data.Characters) { var d = CharacterManager.Instance.GetCharacterByGUID(g).Data; d.Occupations.Clear(); d.CurrentOccupationIndex = -1; }   // nobody leaves for work or school
            foreach (ulong g in Remote.Data.Characters)
                foreach (var need in CharacterManager.Instance.GetCharacterByGUID(g).Data.NeedSaveData) need.Value *= 0.45f;   // tired, dirty and hungry
            var log = Settings.Get<Loggers>();
            log.RemoveColorStyleTags = log.LogCharacterActions = log.LogCharacterInteractions = true;
            LoggerData.LogForCharacterGuid.Add(Adult(Remote).GUID);
            LoggerData.LogForCharacterGuid.Add(Adult(HouseholdManager.Instance.CurrentHousehold).GUID);
            while (!File.Exists(Flag)) yield return new WaitForSecondsRealtime(1);
            var before = Remote.Data.Characters.ToList();
            var mother = Adult(Remote);
            ulong follow = PlayerManager.Instance.HybridPlayer1.Player.CameraCurrentCharacterFollowTarget;
            var p = mother.Data.Pregnancy;
            p.IsPregnant = true; p.ImpregnatingCharacterGUID = mother.GUID; p.NumberOfBabiesExpected = 2; p.NumberOfTrueTwins = 0; p.TimeLeftInMinutes = 2f;
            for (int i = 0; i < 60 && Remote.Data.Characters.Count == before.Count; i++) yield return new WaitForSecondsRealtime(1);
            var babies = Remote.Data.Characters.Except(before).Select(g => CharacterManager.Instance.GetCharacterByGUID(g)).ToList();
            Report("birth-twins", babies.Count == 2, babies.Count + " babies");
            Report("birth-not-on-host-screen", !UI.Get<UIBabyIsBorn>(0).IsVisible && PlayerManager.Instance.HybridPlayer1.Player.CameraCurrentCharacterFollowTarget == follow, "");
            for (int i = 0; i < 4; i++)
            {
                Plugin.Log.LogInfo($"mother carries {mother.Data.CarryingCharacterGUID}: {string.Join(" ", babies.Select(b => $"{b.GUID} by {b.Data.CarriedByCharacterGUID} {b.Data.CarriedState} loaded {b.IsVisualLoaded} {b.Data.Position}"))}");
                yield return new WaitForSecondsRealtime(3);
            }
            for (int i = 0; i < 60 && !babies.All(b => b.Data.FirstName.StartsWith("Botbaby")); i++) yield return new WaitForSecondsRealtime(1);
            Report("birth-name-reaches-host", babies.All(b => b.Data.FirstName.StartsWith("Botbaby") && b.Data.LastName != ""), string.Join(", ", babies.Select(b => b.Data.FirstName + " " + b.Data.LastName)));
            Report("birth-family-ties", babies.All(b => b.Data.Relationships.Any(r => r.With == mother.GUID && r.RelationshipLabelData.Count > 0)), "");
            SystemManager.Instance.RegisterMessage(new MessageSaveGame { Force = true });
            yield return new WaitForSecondsRealtime(15);
            Report("birth-saved", babies.All(b => Directory.GetFiles(b.FilePath, "*", SearchOption.AllDirectories).Any(f => File.ReadAllText(f).Contains(b.Data.FirstName))), babies[0].FilePath);
            // the host's own household, as in the game without players: the window must open here
            var own = Adult(HouseholdManager.Instance.CurrentHousehold);
            p = own.Data.Pregnancy;
            p.IsPregnant = true; p.ImpregnatingCharacterGUID = own.GUID; p.NumberOfBabiesExpected = 1; p.TimeLeftInMinutes = 2f;
            var naming = UI.Get<UIBabyIsBorn>(0);
            for (int i = 0; i < 40 && !naming.IsVisible; i++) yield return new WaitForSecondsRealtime(0.5f);
            Report("birth-own-window", naming.IsVisible, "");
            for (int i = 0; i < 5; i++) { Plugin.Log.LogInfo($"own mother carries {own.Data.CarryingCharacterGUID}"); yield return new WaitForSecondsRealtime(1); }
            if (naming.IsVisible) naming.ConfirmAndClose();
            Plugin.Log.LogInfo("HOST DONE");
        }

        // What the item's menu offers; no = the rules that hide or grey it out. Own home first, then the other players'.
        private static IEnumerable<(ItemObjectRoot item, InteractionUnit act, string no)> Menu(ulong me, string itemPattern)
        {
            var all = Settings.Get<Interactions>();
            foreach (ulong lotGuid in HouseholdManager.Instance.CurrentPlayerHouseholdLotGUIDs.Concat(Session.Instance.PlayersLots).Distinct().ToList())
            foreach (var item in LotManager.Instance.GetLotByGUID(lotGuid).LotItems.Where(i => i != null && i.gameObject.activeInHierarchy && Regex.IsMatch(i.name, itemPattern, RegexOptions.IgnoreCase)).ToList())
            {
                var group = InteractionManager.Instance.GetItemInteractionGroup(item);
                if (group == null) continue;
                var guids = new List<ulong>();
                all.GetAllChildrenInteractionsOfGroup(guids, group.GUID);
                foreach (var act in guids.Distinct().Select(all.GetInteractionByGUID).Where(x => x != null))
                    if (CharacterManager.Instance.AnyCharacterHasCharacterRequirement(new[] { me }, act.CharacterRequirement))
                        yield return (item, act, string.Join("+", InteractionManager.Instance.GetFaillingInteractionUsabilityRule(act, item, -1, 0, me, 0, lotGuid).Select(x => x.Requirement?.Type + "/" + x.GreyedOutTooltip)));
            }
        }

        private static Dictionary<string, float> Needs(AssetCharacter c) => c.Data.NeedSaveData.GroupBy(n => n.NeedGUID).ToDictionary(
            n => Settings.Get<Needs>().AllNeeds.FirstOrDefault(x => x.GUID == n.Key)?.DisplayName ?? n.Key.ToString(), n => n.First().Value);

        private static HashSet<int> Items() => new HashSet<int>(ItemManager.Instance.AllItems.Where(i => i != null).Select(i => i.InstanceID));

        private static void Stop(AssetCharacter c) { foreach (var q in c.Data.CurrentInteractionsInQueue.ToList()) InteractionManager.Instance.CancelInteractionFromQueue(c.GUID, q.GUID, q.InteractionSettingGUID, false); }

        // Gives the order and follows it until the queue is empty (or the time is up, then cancels it).
        private static IEnumerator Do(string name, AssetCharacter c, string itemPattern, string actPattern, int seconds, string need, bool makesItem)
        {
            var menu = Menu(c.GUID, itemPattern).ToList();
            Plugin.Log.LogInfo($"{name} menu: {string.Join(", ", menu.Select(m => m.item.name + ":" + m.act.DisplayName + (m.no == "" ? "" : "(NO " + m.no + ")")).Distinct().Take(80))}");
            var (item, act, _) = menu.FirstOrDefault(m => m.no == "" && Regex.IsMatch(m.act.DisplayName, actPattern, RegexOptions.IgnoreCase));
            if (act == null) { Report(name, false, "nothing to do"); yield break; }
            ulong skin = InteractionManager.Instance.GetInteractionSkinToUse(act.GUID, c.GUID);
            if (act.SkinnedInteractionType == SkinnedInteractionTypes.ShowSkinMenu)
            {
                skin = c.Data.KnownSkins.FirstOrDefault(k => Settings.Get<Skins>().GetSkinByGUID(k)?.DisplayName == "Meal_HotDogMicrowave_Individual");
                if (skin == 0) skin = Settings.Get<Skins>().GetSkinsByType(act.ItemSkinType)[0].GUID;
            }
            string itemName = item.name;
            var before = Needs(c);
            var items = Items();
            Stop(c);
            InteractionManager.Instance.AddToInteractionQueueOfSelectedCharactersFromPlayerInput(0, act.GUID,
                new InteractionTarget { ItemInstanceID = item.InstanceID, WorldPosition = item.transform.position, InventoryItemInstanceID = -1 }, item.LotPlacedOnGUID, skin);
            var steps = new List<string>();
            var carried = new HashSet<int>();
            var made = new HashSet<string>();
            int unseen = 0;
            bool ran = false, animated = false;
            int idle = 0;
            for (int i = 0; i < seconds * 2 && idle < 16 && (ran || i < 100); i++)
            {
                yield return new WaitForSecondsRealtime(0.5f);
                var queue = c.Data.CurrentInteractionsInQueue;
                foreach (var q in queue.Where(q => q.State == AssetCharacterDataInteractionState.Running))
                {
                    string step = Settings.Get<Interactions>().GetInteractionByGUID(q.InteractionSettingGUID)?.DisplayName ?? "?";
                    if (!steps.Contains(step)) steps.Add(step);
                    ran |= q.InteractionSettingGUID == act.GUID;
                    animated |= q.AnimationContainerPlayingData?.CurrentlyPlayingAnimation != null;
                }
                if (c.Data.CarriedItemInstanceID > 0) { carried.Add(c.Data.CarriedItemInstanceID); if (ItemManager.Instance.GetItemByInstanceID(c.Data.CarriedItemInstanceID) == null) unseen++; }
                foreach (var i2 in ItemManager.Instance.AllItems)
                {
                    if (i2 == null || items.Contains(i2.InstanceID) || !i2.gameObject.activeSelf) continue;
                    string food = i2.name + "/" + Settings.Get<Skins>().GetSkinByGUID(i2.CurrentSkinGUID)?.DisplayName;
                    if (Regex.IsMatch(food, "Food|Meal|Snack")) made.Add(food + " " + i2.InstanceID);
                }
                idle = ran && queue.All(q => q.IsFromAnyAutonomy) ? idle + 1 : 0;
            }
            foreach (var q in c.Data.CurrentInteractionsInQueue.Where(q => q.InteractionSettingGUID == act.GUID))
                Plugin.Log.LogInfo($"{name} still at {string.Join(" > ", q.CurrentActionList.Select((x, n) => (n == q.CurrentActionListIndex ? "*" : "") + Settings.Get<Actions>().GetActionByGUID(x.ActionSettingGUID)?.DisplayName + " " + x.State))}, item {q.ItemInstanceID}, {q.UsedItem}, at {c.Data.Position}");
            Stop(c);
            yield return new WaitForSecondsRealtime(4);
            var after = Needs(c);
            string rose = string.Join(" ", after.Where(n => before.TryGetValue(n.Key, out float v) && n.Value > v + 0.01f).Select(n => $"{n.Key} {before[n.Key]:F2}->{n.Value:F2}"));
            bool effect = (need == null || Regex.IsMatch(rose, need, RegexOptions.IgnoreCase)) && (!makesItem || made.Count > 0);
            Report(name, ran && animated && effect, $"{act.DisplayName} [{Settings.Get<Skins>().GetSkinByGUID(skin)?.DisplayName}] on {itemName}, same object {item != null}, ran {ran}, animated {animated}, steps [{string.Join(", ", steps)}], rose [{rose}], new items [{string.Join(", ", made)}], carried {carried.Count} (missing here {unseen} times), held at the end {c.Data.CarriedItemInstanceID}");
        }

        private static IEnumerator PickUp(string name, AssetCharacter me, AssetCharacter baby)
        {
            var all = Settings.Get<Interactions>();
            var guids = new List<ulong>();
            all.GetAllChildrenInteractionsOfGroup(guids, all.OtherCharacterInteractions);
            var menu = guids.Distinct().Select(all.GetInteractionByGUID).Where(a => a != null && Regex.IsMatch(a.DisplayName, "pick.?up|carry|hold|baby|toddler", RegexOptions.IgnoreCase))
                .Select(a => (act: a, no: string.Join("+", InteractionManager.Instance.GetFaillingInteractionUsabilityRule(a, null, -1, 0, me.GUID, baby.GUID, baby.LotHere()).Select(x => x.Requirement?.Type.ToString())))).ToList();
            Plugin.Log.LogInfo("baby menu: " + string.Join(", ", menu.Select(m => m.act.DisplayName + (m.no == "" ? "" : "(NO " + m.no + ")"))));
            var act = menu.FirstOrDefault(m => m.no == "" && Regex.IsMatch(m.act.DisplayName, "pick.?up|carry|hold", RegexOptions.IgnoreCase)).act;
            if (act == null) { Report(name, false, "no such option"); yield break; }
            InteractionManager.Instance.AddToInteractionQueueOfSelectedCharactersFromPlayerInput(0, act.GUID,
                new InteractionTarget { CharacterGUID = baby.GUID, WorldPosition = baby.Data.Position, ItemInstanceID = -1, InventoryItemInstanceID = -1 }, baby.LotHere());
            int held = 0;
            float far = 0;
            for (int i = 0; i < 50 && held < 8; i++)
            {
                yield return new WaitForSecondsRealtime(0.5f);
                if (me.Data.CarryingCharacterGUID != baby.GUID || baby.Data.CarriedByCharacterGUID != me.GUID) continue;
                held++;
                if (held > 3) far = Math.Max(far, Vector3.Distance(baby.ModelPosition(), me.Data.Position));
                if (held == 6) ScreenCapture.CaptureScreenshot(DataPathPatch.Override + "/carry.png");
            }
            Report(name, held >= 8 && far < 2.5f, $"{act.DisplayName}, held {held / 2f:F1} s, state {baby.Data.CarriedState}, model at most {far:F2} m from the parent");
        }

        private static ulong LotHere(this AssetCharacter c) => LotManager.Instance.GetLotFromPosition(c.Data.Position);
        private static Vector3 ModelPosition(this AssetCharacter c) => CharacterManager.Instance.GetLoadedCharacterVisual(c.GUID)?.transform.position ?? Vector3.one * 9999;

        public static IEnumerator Client()
        {
            SelfTest.Playing = false;
            yield return new WaitForSecondsRealtime(4);
            var family = HouseholdManager.Instance.CurrentHousehold;
            var me = Adult(family);
            Plugin.Log.LogInfo($"{me.Data.FullName}, {me.Data.Age} years old");
            CharacterManager.Instance.SelectCharacter(me.GUID, 0);
            foreach (var q in me.Data.CurrentInteractionsInQueue.ToList()) InteractionManager.Instance.CancelInteractionFromQueue(me.GUID, q.GUID, q.InteractionSettingGUID, false);
            ParaTime.SetTimeSpeed(1);
            yield return new WaitForSecondsRealtime(3);
            Plugin.Log.LogInfo("needs: " + string.Join(" ", Needs(me).Select(n => $"{n.Key}={n.Value:F2}")));
            if (Environment.GetEnvironmentVariable("PMP_TEST") != "birth")
            {
            if (Environment.GetEnvironmentVariable("PMP_TEST") != "cook")
            {
            yield return Do("bath", me, "Bathtub", "bath|shower", 90, "hygiene|clean", false);
            yield return Do("shower", me, "PlumbingShower", "shower", 100, null, false);
            yield return Do("snack", me, "Fridge", "snack", 60, "hunger", true);
            yield return Do("sleep", me, "^Bedding", "sleep", 60, "energy|sleep", false);
            }
            yield return Do("cook", me, "Fridge", "^cook$", 240, "hunger", true); // ends with the meal eaten
            }
            if (Environment.GetEnvironmentVariable("PMP_TEST") != "birth") { Plugin.Log.LogInfo("TESTS DONE"); yield break; }

            int edits = DataSync.Edits;
            var before = family.Data.Characters.ToList();
            File.WriteAllText(Flag, "");
            var window = UI.Get<UIBabyIsBorn>(0);
            for (int i = 0; i < 90 && !window.IsVisible; i++) yield return new WaitForSecondsRealtime(1);
            Report("birth-window", window.IsVisible, "");
            if (!window.IsVisible) { Plugin.Log.LogInfo("TESTS DONE"); yield break; }
            yield return new WaitForSecondsRealtime(6);
            var babies = family.Data.Characters.Except(before).Select(g => CharacterManager.Instance.GetCharacterByGUID(g)).ToList();
            Report("birth-visible", babies.All(b => b.IsVisualLoaded && (b.Data.Position - me.Data.Position).magnitude < 6f), string.Join(" ", babies.Select(b => $"{b.IsVisualLoaded} {b.Data.Position}")));
            Report("birth-no-spontaneous-edits", DataSync.Edits == edits, $"{DataSync.Edits - edits}");
            ScreenCapture.CaptureScreenshot(DataPathPatch.Override + "/birth.png");
            yield return new WaitForSecondsRealtime(1);
            int n = 0;
            foreach (UIBabyIsBornBabyItem row in window.ListOfBabyItems.CurrentItems) row.InputFieldBabyFirstName.text = "Botbaby" + ++n;
            window.ConfirmAndClose();
            yield return new WaitForSecondsRealtime(20);
            Report("birth-name-stays", babies.All(b => b.Data.FirstName.StartsWith("Botbaby")), string.Join(", ", babies.Select(b => b.Data.FullName)));
            // her hands are full after the birth: walking makes her put the baby down first
            var all = Settings.Get<Interactions>();
            var floor = new List<ulong>();
            all.GetAllChildrenInteractionsOfGroup(floor, all.FloorInteractions);
            InteractionManager.Instance.AddToInteractionQueueOfSelectedCharactersFromPlayerInput(0, floor.Find(g => all.GetInteractionByGUID(g)?.DisplayName == "GoHere"),
                new InteractionTarget { WorldPosition = me.Data.Position + new Vector3(2, 0, 0), ItemInstanceID = -1, InventoryItemInstanceID = -1 }, me.LotHere());
            for (int i = 0; i < 60 && (me.Data.CarryingCharacterGUID != 0 || me.Data.CurrentInteractionsInQueue.Any(q => !q.IsFromAnyAutonomy)); i++) yield return new WaitForSecondsRealtime(0.5f);
            Report("put-down-baby", me.Data.CarryingCharacterGUID == 0, "");
            yield return PickUp("pick-up-baby", me, babies[0]);
            Plugin.Log.LogInfo("TESTS DONE");
        }
    }
}
