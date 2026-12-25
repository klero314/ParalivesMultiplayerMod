using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;

namespace ParalivesOnline
{
    // "Choose a character" in the middle of an outcome: the list opens on the screen of the player who caused it, and the host carries on with the answer.
    public static class Pickers
    {
        public static Peer Screen;   // host: whose outcome is running

        private static bool Ask(List<AssetCharacter> offered, UISelectCharactersOptions options, string title, Action<List<AssetCharacter>> then)
        {
            var peer = Screen;
            if (peer == null) return true;
            peer.Picking = guids =>
            {
                if (!guids.All(g => g == 0 || offered.Any(c => c.GUID == g))) return;
                var chosen = guids.Select(g => g == 0 ? null : CharacterManager.Instance.GetCharacterByGUID(g)).ToList();
                HouseholdContext.Run(peer, () => then(chosen));
            };
            peer.Send(Msg.Pick, w => { w.Write((int)options); w.Write(title); w.Write(offered.Count); offered.ForEach(c => w.Write(c.GUID)); });
            Plugin.Log.LogInfo($"a player chooses among {offered.Count} characters");
            return false;
        }

        [HarmonyPatch(typeof(UISelectCharacters), nameof(UISelectCharacters.InitForGenericOutcome))]
        private static class Generic
        {
            private static bool Prefix(List<AssetCharacter> characters, Outcome outcome, OutcomeData outcomeData, UISelectCharacters.GenericOutcomeCharacterSelected userSelectedCharactersCallback, UISelectCharactersOptions options, string translationKeyOverride) =>
                Ask(characters, options, translationKeyOverride, chosen => userSelectedCharactersCallback(chosen, outcome, outcomeData));
        }

        [HarmonyPatch(typeof(UISelectCharacters), nameof(UISelectCharacters.InitForTownAutonomy))]
        private static class Town
        {
            private static bool Prefix(List<AssetCharacter> characters, ulong townAutonomyRule, ulong lotGUID, ulong notificationNormalGUID, ulong notificationErrorGUID, UISelectCharacters.TownAutonomyCharacterSelected userSelectedCharactersCallback, UISelectCharactersOptions options) =>
                Ask(characters, options, "", chosen => userSelectedCharactersCallback(chosen, townAutonomyRule, lotGUID, notificationNormalGUID, notificationErrorGUID));
        }

        // The target of a wish: the game asks for a click on somebody, a remote player gets the list of those around.
        [HarmonyPatch(typeof(UICharacters), nameof(UICharacters.SetCharacterSelectionModeFromBrainLogic))]
        private static class Wish
        {
            private static bool Prefix(List<ulong> charactersThatCannotBeSelected, UICharacters.SelectCharacter callback, UICharacters.CancelSelectCharacter cancelCallback) =>
                Ask(CharacterManager.Instance.Characters.Where(c => !c.IsDummy && c.IsVisualLoaded && !charactersThatCannotBeSelected.Contains(c.GUID)).ToList(), UISelectCharactersOptions.SingleSelection, "",
                    chosen => { if (chosen.FirstOrDefault() is AssetCharacter c) callback(c.GUID); else cancelCallback(); });
        }

        // The outcomes show the window before filling it in. The host may have it open for something else.
        [HarmonyPatch(typeof(UIContainer), nameof(UIContainer.Show))]
        private static class Window
        {
            private static bool Prefix(UIContainer __instance) => Screen == null || !(__instance is UISelectCharacters);
        }

        // client
        public static void Receive(BinaryReader r)
        {
            var options = (UISelectCharactersOptions)r.ReadInt32();
            string title = r.ReadString();
            var offered = new List<AssetCharacter>();
            for (int n = r.ReadInt32(); n > 0; n--) { var c = CharacterManager.Instance.GetCharacterByGUID(r.ReadUInt64()); if (c != null) offered.Add(c); }
            var window = UI.Get<UISelectCharacters>(0);
            window.Show();
            window.InitForGenericOutcome(offered, null, default, (chosen, _, _2) =>
                Session.Instance.Server?.Send(Msg.Picked, w => { w.Write(chosen.Count); chosen.ForEach(c => w.Write(c?.GUID ?? 0)); }), options, title);
        }

        // host
        public static void Answer(Peer peer, BinaryReader r)
        {
            var guids = new List<ulong>();
            for (int n = r.ReadInt32(); n > 0; n--) guids.Add(r.ReadUInt64());
            var then = peer.Picking;
            peer.Picking = null;   // one answer per question
            then?.Invoke(guids);
        }
    }
}
