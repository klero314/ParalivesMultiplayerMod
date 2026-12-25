using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace ParalivesOnline
{
    // Outcomes change the world, so they run on the host. Two exceptions: outcomes that open a window run on the screen of the
    // player who caused them, and those whose result a client is about to display also run there, as a preview the host's state replaces.
    public static class Outcomes
    {
        private static readonly HashSet<string> OpensWindow = new HashSet<string>
        {
            "EnterCharacterCreatorWithLimitedAccessProcessor", "GenerateOffersUIForAllCompaniesProcessor", "GenerateOffersUIFromCompanyProcessor", "GenerateOffersUIFromCurrentLotProcessor",
            "LaunchStoryboardProcessor", "OpenCharacterOutfitUIProcessor", "OpenCommunityCenterDonationProcessor", "OpenHelpUIAtPageProcessor", "OpenMailboxUIProcessor",
            "OpenMuseumDonationProcessor", "OpenOccupationOffersUIProcessor", "OpenOfferedRequestsProcessor",
            "OpenSplitHouseholdUIFromTogetherCardProcessor", "PlayStoryboardAssignedToItemProcessor", "SeeItemsInContainerProcessor", "SetBuildModeOverlayProcessor",
            "ShowFloatingTextProcessor", "ZoomToLotProcessor", "CallMessageProcessor",
            "CameraShakeProcessor", "UnselectAllCharactersExceptUserAndTargetProcessor",
        };

        // Only change what is seen: everybody plays them along with the animation.
        private static readonly HashSet<string> OnlySeen = new HashSet<string>
        {
            nameof(AnimateItemProcessor), nameof(StartAudioContainerBasedOnSkinProcessor),
        };

        // Memories and needs reach their effects without going through ProcessOutcome: looking for a job by phone opened the offers on the host's screen.
        [HarmonyPatch]
        private static class FromMemories
        {
            private static IEnumerable<MethodBase> TargetMethods() => new[] { "Process", "ExecuteLogicOnOtherCharacter" }.Select(n => (MethodBase)AccessTools.Method(typeof(BrainLogicManager), n));

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
                code.MethodReplacer(AccessTools.Method(typeof(OutcomeProcessor), nameof(OutcomeProcessor.Process)), AccessTools.Method(typeof(FromMemories), nameof(Run)));

            private static OutcomeResult Run(OutcomeProcessor processor, Outcome outcome, OutcomeData data) =>
                Session.IsHost ? OutcomeManager.Instance.ProcessOutcome(outcome, data) : processor.Process(outcome, data);
        }

        private static Peer _from;        // host: the player whose request is being carried out
        public static int Preview;        // client: > 0 while showing a result locally
        public static bool InAnimation;   // client: the animation system replays effects the host already applied

        [HarmonyPatch(typeof(OutcomeManager), nameof(OutcomeManager.ProcessOutcome))]
        private static class Process
        {
            private struct State { public bool Context, Preview, Host; public Peer Screen; }

            private static bool Prefix(Outcome outcome, OutcomeData data, bool returnResults, ref OutcomeResult __result, out State __state)
            {
                __state = default;
                if (!Session.Active) return true;
                var processor = OutcomeManager.Instance.GetProcessor(outcome);
                if (processor == null) return true;
                bool window = OpensWindow.Contains(processor.GetType().Name) || processor is FastTravelProcessor && Travel.NeedsMap(outcome);
                if (Session.IsHost)
                {
                    var screen = _from ?? Session.Instance.ScreenFor(data);
                    if (window && screen != null)
                    {
                        Send(screen, outcome, data);
                        return false;
                    }
                    __state.Host = true;
                    __state.Screen = Pickers.Screen;
                    Pickers.Screen = screen;
                    __state.Context = HouseholdContext.Enter(Session.Instance.OwnerOf(data.CharacterGUID));
                    return true;
                }
                if (Preview > 0) return true;
                if (InAnimation) return OnlySeen.Contains(processor.GetType().Name);
                if (window) return true;
                DataSync.SendEdits();
                Send(Session.Instance.Server, outcome, data);
                if (!returnResults) return false;
                Preview++;
                __state.Preview = true;
                return true;
            }

            private static void Finalizer(State __state)
            {
                if (__state.Host) Pickers.Screen = __state.Screen;
                if (__state.Context) HouseholdContext.Exit();
                if (__state.Preview) EndPreview();
            }
        }

        private static void EndPreview() { Preview--; DataSync.Rebase(); }

        private static void Send(Peer to, Outcome outcome, OutcomeData data) => to.Send(Msg.Outcome, w => { w.WriteText(Wire.To(outcome)); w.WriteText(Wire.To(data)); });

        public static void Receive(Peer from, BinaryReader r)
        {
            var outcome = Wire.From<Outcome>(r.ReadText());
            var data = Wire.From<OutcomeData>(r.ReadText());
            var processor = OutcomeManager.Instance.GetProcessor(outcome);
            if (processor == null) return;
            if (from == null) { processor.Process(outcome, data); return; }   // a window the host asked us to open
            if (data.CharacterGUID != 0 && !Session.Owns(from, data.CharacterGUID)) { Plugin.Log.LogWarning("outcome rejected: not the owner"); return; }
            _from = from;
            try { HouseholdContext.Run(from, () => OutcomeManager.Instance.ProcessOutcome(outcome, data)); }
            finally { _from = null; }
            Plugin.Log.LogInfo($"outcome {outcome.Type} from player");
        }

        [HarmonyPatch(typeof(UpdateCharacterAnimationsBasedOnCurrentActions), nameof(UpdateCharacterAnimationsBasedOnCurrentActions.Update))]
        private static class Animations
        {
            private static void Prefix() => InAnimation = Session.IsClient;
            private static void Finalizer() => InAnimation = false;
        }

        // Creating an item applies the outcomes of its skin to that item: not a player action.
        [HarmonyPatch(typeof(ItemObjectRoot), nameof(ItemObjectRoot.ProcessSkinProperty))]
        private static class Skins
        {
            private static void Prefix() { if (Session.IsClient) Preview++; }
            private static void Finalizer() { if (Session.IsClient) Preview--; }
        }

        // Together cards: the client shows its own roll and the host repeats the card with that same roll.
        [HarmonyPatch(typeof(TogetherManager), nameof(TogetherManager.ProcessOutcomes))]
        private static class Card
        {
            private static void Prefix(bool isSuccess, ulong cardGUID, ulong characterUsingCardGUID, SocialGroup socialGroup, ulong targetGUID, List<ulong> charactersFromCard,
                ulong skinGUID, ulong initiativeReplyGUID, ulong requestGUID)
            {
                if (!Session.IsClient) return;
                DataSync.SendEdits();
                Preview++;
                Session.Instance.Server.Send(Msg.Card, w =>
                {
                    w.Write(isSuccess); w.Write(cardGUID); w.Write(characterUsingCardGUID); w.Write(socialGroup.GUID); w.Write(targetGUID); w.Write(skinGUID); w.Write(initiativeReplyGUID); w.Write(requestGUID);
                    w.Write(socialGroup.CurrentConversationTag);
                    w.Write(charactersFromCard?.Count ?? 0);
                    charactersFromCard?.ForEach(w.Write);
                });
            }

            private static void Finalizer() { if (Session.IsClient) EndPreview(); }
        }

        public static void ReceiveCard(Peer from, BinaryReader r)
        {
            bool success = r.ReadBoolean();
            ulong card = r.ReadUInt64(), user = r.ReadUInt64(), groupGuid = r.ReadUInt64(), target = r.ReadUInt64(), skin = r.ReadUInt64(), reply = r.ReadUInt64(), request = r.ReadUInt64(), tag = r.ReadUInt64();
            var others = new List<ulong>();
            for (int n = r.ReadInt32(); n > 0; n--) others.Add(r.ReadUInt64());
            var group = SocialGroupManager.Instance.GetSocialGroupByGUID(groupGuid);
            if (group == null || !group.CharactersInGroup.Any(c => Session.Owns(from, c)) || group.TogetherEnergy < 1f) { Plugin.Log.LogWarning($"card rejected: energy {group?.TogetherEnergy}"); return; }
            HouseholdContext.Run(from, () => TogetherManager.Instance.ProcessOutcomes(success, card, user, group, target, others, skin, reply, request));
            if (tag != 0) group.SetCurrentConversationTag(tag);
            group.TogetherEnergy = 0f;
            group.NPCInitiative.hasInitiative = false;
            Plugin.Log.LogInfo($"card played by player in conversation {groupGuid}, used {group.TogetherCardsUsed}");
        }
    }
}
