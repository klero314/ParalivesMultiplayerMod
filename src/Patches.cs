using System.Collections.Generic;
using System.Linq;
using Setting;
using HarmonyLib;

namespace ParalivesOnline
{
    // Client: a player's order goes to the host instead of the local queue.
    [HarmonyPatch(typeof(InteractionManager), nameof(InteractionManager.AddToInteractionQueueOfSelectedCharactersFromPlayerInput))]
    internal static class OrderPatch
    {
        private static bool Prefix(int playerIndex, ulong interactionGUID, InteractionTarget target, ulong lotGUID, ulong skinGUID, ref ulong __result)
        {
            if (!Session.IsClient) return true;
            Session.Instance.SendOrder(new Order
            {
                Interaction = interactionGUID, Target = target, Lot = lotGUID, Skin = skinGUID,
                Characters = PlayerManager.Instance.Players[playerIndex].SelectedCharactersGUID.ToList(),
            });
            __result = 0;
            return false;
        }
    }

    // A far away building is drawn as one item that every machine numbers by itself, so it is named by its lot.
    internal static class Buildings
    {
        private const int OfLot = int.MinValue;

        public static int ToHost(int item, ref ulong lot)
        {
            ulong building = ItemManager.Instance.GetItemByInstanceID(item)?.IsImpostorForLot ?? 0;
            if (building == 0) return item;
            lot = building;
            return OfLot;
        }

        public static int FromClient(int item, ulong lot)
        {
            if (item != OfLot) return item;
            var building = LotManager.Instance.GetLotByGUID(lot)?.ImpostorObject;
            return building != null ? building.GetComponent<ItemObjectRoot>().InstanceID : -1;   // -1: the host has the real one
        }

        [HarmonyPatch(typeof(ImpostorIsLotTypeEvaluator), nameof(ImpostorIsLotTypeEvaluator.Evaluate))]
        private static class RealOnHost
        {
            private static void Postfix(ContextRequirement requirement, ContextData data, ref bool __result)
            {
                if (Session.IsHost && data.ItemReference == null && data.LotGUID != 0) __result = LotManager.Instance.GetLotByGUID(data.LotGUID)?.Data?.LotTypeGUID == requirement.LotType;
            }
        }
    }

    // Stopped half way through a door or on the stairs, a character stands where no path begins, and the game drops the new order.
    [HarmonyPatch(typeof(UpdateCharacterActions), "GenerateCharacterPath")]
    internal static class PathFromDoorway
    {
        private static bool _again;

        private static void Postfix(UpdateCharacterActions __instance, AssetCharacter characterAsset, (UnityEngine.Vector3, Option<float>) endPositionRotation, ulong interactionGUID, ref bool __result)
        {
            if (__result || _again || !Session.IsHost || !Presence.IsPlayers(characterAsset.GUID)) return;
            int mask = PathfindingManager.GetCharacterNavmeshAreaMaskUsable(characterAsset);
            var at = characterAsset.Data.Position;
            if (!UnityEngine.AI.NavMesh.SamplePosition(at, out var near, 3f, mask) || (near.position - at).sqrMagnitude < 0.0025f) return;
            characterAsset.Data.Position = near.position;
            _again = true;
            try { __result = (bool)Again.Invoke(__instance, new object[] { characterAsset, endPositionRotation, interactionGUID }); }
            finally { _again = false; }
            if (!__result) characterAsset.Data.Position = at;
            Plugin.Log.LogInfo($"{characterAsset.GUID} was off the floor by {(near.position - at).magnitude:F2} m, path now {__result}");
        }

        private static readonly System.Reflection.MethodInfo Again = AccessTools.Method(typeof(UpdateCharacterActions), "GenerateCharacterPath");
    }

    [HarmonyPatch(typeof(InteractionManager), nameof(InteractionManager.CancelInteractionFromQueue),
        typeof(ulong), typeof(ulong), typeof(ulong), typeof(bool), typeof(bool))]
    internal static class CancelPatch
    {
        private static bool Prefix(ulong characterGUID, ulong currentInteractionGUID, ulong interactionSettingGUID, bool stayInCurrentInteraction)
        {
            if (!Session.IsClient) return true;
            Session.Instance.Server.Send(Msg.Cancel, w =>
            {
                w.Write(characterGUID); w.Write(currentInteractionGUID); w.Write(interactionSettingGUID); w.Write(stayInCurrentInteraction);
            });
            return false;
        }
    }

    // Client: the windows that talk to a character directly instead of going through the selection.
    [HarmonyPatch(typeof(InteractionManager), nameof(InteractionManager.AddToInteractionQueueOfCharacter))]
    internal static class DirectOrderPatch
    {
        private static bool Prefix(AssetCharacter character, InteractionManager.NewInteractionValues newInteractionValues)
        {
            if (!Session.IsClient) return true;
            var v = newInteractionValues;
            Session.Instance.SendOrder(new Order { Interaction = v.InteractionSettingGUID, Target = v.Target, Lot = v.LotGUID, Skin = v.ItemSkinGUID, Characters = new List<ulong> { character.GUID } });
            return false;
        }
    }

    [HarmonyPatch(typeof(InteractionManager), nameof(InteractionManager.InjectInteraction))]
    internal static class InjectPatch
    {
        private static bool Prefix(AssetCharacter character, InteractionToInject interactionToInject, AssetCharacter targetOtherCharacter, ulong skinGUID, ulong lotGUID)
        {
            if (!Session.IsClient) return true;
            Session.Instance.Server.Send(Msg.Inject, w => { w.Write(character.GUID); w.WriteText(Wire.To(interactionToInject)); w.Write(targetOtherCharacter?.GUID ?? 0); w.Write(skinGUID); w.Write(lotGUID); });
            return false;
        }
    }

    [HarmonyPatch(typeof(InteractionManager), nameof(InteractionManager.CancelInteraction))]
    internal static class CancelItemPatch
    {
        private static bool Prefix(AssetCharacterDataInteraction interactionData)
        {
            if (!Session.IsClient) return true;
            ulong who = HouseholdManager.Instance.GetCharactersInCurrentHousehold().FirstOrDefault(c => CharacterManager.Instance.GetCharacterByGUID(c)?.Data.CurrentInteractionsInQueue.Any(i => i.GUID == interactionData.GUID) == true);
            if (who != 0) InteractionManager.Instance.CancelInteractionFromQueue(who, interactionData.GUID, interactionData.InteractionSettingGUID, false);
            return false;
        }
    }

    // Playing another household from the town map: the host prepares it first (Msg.Welcome continues here).
    [HarmonyPatch(typeof(LotManager), nameof(LotManager.ChangeHousehold))]
    internal static class SwitchHouseholdPatch
    {
        public static bool Allowed;
        private static bool Prefix(LotPerimeterZoneObject lot)
        {
            if (!Session.IsClient || Allowed) return true;
            Session.Instance.PlayAs(lot.HouseholdOwnerGUID);
            return false;
        }
    }

    // Client: this system also works out what the UI hides, so it still runs, but only the host lets effects run out.
    [HarmonyPatch(typeof(UpdateCharacterStatusEffects), nameof(UpdateCharacterStatusEffects.LateUpdate))]
    internal static class StatusEffectPatch
    {
        private static readonly List<(AssetCharacterStatusEffectSaveData, float)> Real = new List<(AssetCharacterStatusEffectSaveData, float)>();

        private static void Prefix()
        {
            if (!Session.IsClient) return;
            foreach (var c in CharacterManager.Instance.Characters)
                foreach (var e in c.Data.StatusEffectSaveData)
                    if (e != null) { Real.Add((e, e.RemainingTimeInMinutes)); e.RemainingTimeInMinutes = 1e9f; }
        }

        private static void Finalizer()
        {
            foreach (var (effect, time) in Real) effect.RemainingTimeInMinutes = time;
            Real.Clear();
        }
    }

    // Time belongs to everybody: any player may change the speed or pause, for all.
    [HarmonyPatch(typeof(ParaTime), nameof(ParaTime.SetTimeSpeed))]
    internal static class SpeedPatch
    {
        private static bool Prefix(int timeSpeedIndex)
        {
            if (!Session.IsClient) return true;
            Session.Instance.Server.Send(Msg.Speed, w => { w.Write(timeSpeedIndex); w.Write(false); });
            return false;
        }
    }

    [HarmonyPatch(typeof(TogglePauseEvent), nameof(TogglePauseEvent.UpdateMessage))]
    internal static class PausePatch
    {
        private static bool Prefix()
        {
            if (!Session.IsClient) return true;
            Session.Instance.Server.Send(Msg.Speed, w => { w.Write(ParaTime.TimeSpeedIndex); w.Write(!ParaTime.IsPausedByPlayer); });
            return false;
        }
    }

    [HarmonyPatch(typeof(HybridPlayer), "IsCursorInsideInputField")]
    internal static class TypingPatch
    {
        private static void Postfix(ref bool __result) => __result |= Panel.Typing;
    }

    // The game stops drawing small things from a few metres away, depending on the detail setting: phones looked invisible in the hand.
    [HarmonyPatch(typeof(UpdateDirtyLODGroupsItem), nameof(UpdateDirtyLODGroupsItem.Update))]
    internal static class HeldItemsPatch
    {
        private static void Prefix(out List<ItemLODGroup> __state) =>
            __state = ItemManager.Instance.DirtyItemLODGroups.Where(g => g != null && g.Item?.Root != null && g.Item.Root.CharacterHoldingGUID != 0 && g.Item.Root.LotPlacedOnGUID == 0).ToList();

        private static void Postfix(List<ItemLODGroup> __state) => __state.ForEach(g => { if (g.LodGroup != null) g.LodGroup.ForceLOD(0); });
    }

    // One player's open window must not freeze everybody.
    [HarmonyPatch(typeof(UIManager), nameof(UIManager.HasWindowForcingTimePause))]
    internal static class WindowPausePatch
    {
        private static void Postfix(ref bool __result) => __result &= !Session.Active;
    }

    // Host: households of remote players are simulated with the same care as the local one.
    [HarmonyPatch(typeof(UpdateCharacterHouseholdStatus), nameof(UpdateCharacterHouseholdStatus.Update))]
    internal static class HouseholdPatch
    {
        private static void Postfix()
        {
            if (!Session.IsHost || Session.Instance.Peers.Count == 0 || !SavedGameManager.Instance.HasLoadedSavedGame) return;
            Session.Instance.RefreshOwners();
        }
    }
}
