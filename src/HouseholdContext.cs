using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Setting;

namespace ParalivesOnline
{
    // The game knows one "current household". On the host, code that runs on behalf of a remote player
    // sees that player's household as the current one, and the host's again when it returns.
    public static class HouseholdContext
    {
        public static Peer Peer;
        private static ulong _household;
        private static List<AssetLot> _lots;
        private static List<ulong> _lotGuids, _selected;
        private static int _storyDay, _mailDay;

        public static bool Enter(Peer peer)
        {
            if (peer == null || Peer != null) return false;
            var world = SavedGameManager.Instance.CurrentSavedGame.Data;
            var households = HouseholdManager.Instance;
            if (peer.Household == world.CurrentHouseholdGUID) return false;
            Peer = peer;
            _household = world.CurrentHouseholdGUID;
            _lots = households.CurrentPlayerHouseholdLots;
            _lotGuids = households.CurrentPlayerHouseholdLotGUIDs;
            var player = PlayerManager.Instance.Players[0];
            _selected = player.SelectedCharactersGUID;
            _storyDay = world.DayOfLastStoryCardGiven;
            _mailDay = world.IndexOfDayOnWhichLettersWereLastGenerated;

            world.CurrentHouseholdGUID = peer.Household;
            households.CurrentPlayerHouseholdLots = peer.Lots;
            households.CurrentPlayerHouseholdLotGUIDs = peer.LotGuids;
            player.SelectedCharactersGUID = peer.Selected;
            if (peer.StoryDay == 0) { peer.StoryDay = Math.Max(1, _storyDay); peer.MailDay = _mailDay; }
            world.DayOfLastStoryCardGiven = peer.StoryDay;
            world.IndexOfDayOnWhichLettersWereLastGenerated = peer.MailDay;
            return true;
        }

        public static void Exit()
        {
            var world = SavedGameManager.Instance.CurrentSavedGame.Data;
            Peer.StoryDay = world.DayOfLastStoryCardGiven;
            Peer.MailDay = world.IndexOfDayOnWhichLettersWereLastGenerated;
            world.DayOfLastStoryCardGiven = _storyDay;
            world.IndexOfDayOnWhichLettersWereLastGenerated = _mailDay;
            world.CurrentHouseholdGUID = _household;
            HouseholdManager.Instance.CurrentPlayerHouseholdLots = _lots;
            HouseholdManager.Instance.CurrentPlayerHouseholdLotGUIDs = _lotGuids;
            PlayerManager.Instance.Players[0].SelectedCharactersGUID = _selected;
            Peer = null;
        }

        public static void Run(Peer peer, Action action)
        {
            bool entered = Enter(peer);
            try { action(); }
            finally { if (entered) Exit(); }
        }
    }

    // These systems handle only the current household: the host runs them once more per remote household.
    [HarmonyPatch]
    internal static class PerHouseholdSystems
    {
        private static readonly Type[] Systems =
        {
            typeof(UpdateCharacterWants), typeof(UpdateCharacterRelationships), typeof(UpdateCharacterHouseholdMemories), typeof(UpdateCharacterGoals),
            typeof(UpdateCharacterClearOfferedWants), typeof(UpdateItemUsage), typeof(GiveStoryCardToPlayer), typeof(UpdatePlayerBills),
            typeof(GenerateMail), typeof(UpdateInventoryItemsWithTimers), typeof(UpdateCharacterDynamicBodySliderChange), typeof(UpdateCharacterAssignedSlots),
        };

        private static IEnumerable<MethodBase> TargetMethods() => Systems.SelectMany(t => new[] { "Update", "LateUpdate", "UpdateForPlayer" }
            .Select(n => (MethodBase)t.GetMethod(n, BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)).Where(m => m != null));

        private static void Postfix(object __instance, MethodBase __originalMethod, object[] __args)
        {
            if (!Session.IsHost || HouseholdContext.Peer != null) return;
            foreach (var peer in Session.Instance.RemoteHouseholds)
                HouseholdContext.Run(peer, () => __originalMethod.Invoke(__instance, __args));
        }
    }

    // Requirements and money of a remote player's character are checked against their own household.
    [HarmonyPatch]
    internal static class EvaluationContext
    {
        private static IEnumerable<MethodBase> TargetMethods() => typeof(ContextEvaluationManager).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(m => m.Name == "Evaluate" || m.Name == "EvaluateSince");

        private static void Prefix(ContextData data, out bool __state) =>
            __state = Session.IsHost && HouseholdContext.Peer == null && HouseholdContext.Enter(Session.Instance.OwnerOf(data.CharacterGUID));

        private static void Finalizer(bool __state) { if (__state) HouseholdContext.Exit(); }
    }

    // The game asks its own household list who lives here, so the characters of remote players (and whoever is with them)
    // were taken for townies: they looked for a microwave or a chair in the last town lot they had visited.
    [HarmonyPatch(typeof(CharacterManager), nameof(CharacterManager.GetLotForCharacter))]
    internal static class Whereabouts
    {
        private static bool Prefix(AssetCharacter assetCharacter, bool canCheckLastFrequentedLot, ref ulong __result)
        {
            if (!Session.IsHost) return true;
            var player = assetCharacter.IsInHousehold ? assetCharacter : assetCharacter.SocialGroup?.CharactersInGroup
                .Select(CharacterManager.Instance.GetCharacterByGUID).FirstOrDefault(c => c != null && c.IsInHousehold);
            if (player == null) return true;
            __result = player.Data.OnLotPerimeterZone?.RealLotGUID ?? (canCheckLastFrequentedLot ? player.Data.LastFrequentedLotGUID : 0);
            return false;
        }
    }

    // Same question, same mistake: neighbours visiting a remote player, and the way characters walk indoors.
    [HarmonyPatch(typeof(SocialGroupManager), nameof(SocialGroupManager.IsInSocialGroupWithAtLeastOneCurrentHouseholdCharacter))]
    internal static class VisitingPlayer
    {
        private static void Postfix(AssetCharacter character, ref bool __result) =>
            __result |= Session.IsHost && character.SocialGroup?.CharactersInGroup.Any(c => Session.Instance.OwnerOf(c) != null) == true;
    }

    [HarmonyPatch(typeof(PathfindingManager), nameof(PathfindingManager.GetFloorAreaNavmeshCost))]
    internal static class IndoorCost
    {
        private static void Postfix(ulong characterAssetGuid, ref float __result)
        {
            if (Session.IsHost && Session.Instance.OwnerOf(characterAssetGuid) != null) __result = Settings.Get<CharacterLocomotion>().InsideFloorNavmeshAreaCostForPlayers;
        }
    }

    // No sound or floating text on the host for somebody else's money.
    [HarmonyPatch(typeof(MoneyManager), nameof(MoneyManager.ChangeMoney))]
    internal static class RemoteMoney
    {
        private static bool Prefix(int amount)
        {
            if (HouseholdContext.Peer == null) return true;
            var household = HouseholdManager.Instance.CurrentHousehold;
            household.Data.Money += amount;
            household.IsSaveDirty = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(NotificationManager), nameof(NotificationManager.ShowNotification))]
    internal static class NotificationPatch
    {
        private static bool Prefix(NotificationData notificationData)
        {
            if (!Session.IsHost) return true;
            ulong about = notificationData.CharacterGUIDs?.FirstOrDefault() ?? 0;
            var context = HouseholdContext.Peer;
            string json = null;
            foreach (var peer in Session.Instance.Peers)
            {
                bool theirs = about != 0 ? Session.Owns(peer, about) : context == null || context.Household == peer.Household;
                if (peer.Ready && theirs) peer.Send(Msg.Notify, w => w.Write(json ??= Wire.To(notificationData)));
            }
            return context == null;
        }
    }
}
