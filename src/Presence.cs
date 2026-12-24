using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Setting;
using UnityEngine;

namespace ParalivesOnline
{
    // Which characters have a model. The game loads neighbours only around its own camera and moves the rest in a straight line, without steps.
    // Host: neighbours near a guest's camera, or in a house where guests are, are loaded too.
    // Guest: shows whoever the host has loaded; the families of other players always, neighbours only near this camera.
    [HarmonyPatch(typeof(UpdateCharacterVisualLoaded), nameof(UpdateCharacterVisualLoaded.Update))]
    internal static class Presence
    {
        private const float HostMargin = 1.5f, LeaveMargin = 1.2f;   // the host loads before the guest shows, and nobody flickers at the edge
        private static HashSet<ulong> _players = new HashSet<ulong>();
        private static float _nextView;

        private static float Near => Settings.Get<Performance>().MaximumDistanceToUnloadNPC;
        public static Vector3? View => PlayerManager.Instance.HybridPlayer1.IsInTownMap() ? (Vector3?)null : PlayerManager.Instance.HybridPlayer1.HybridCamera.FreeCamera.LookTarget.position;

        // Belongs to the family of some player.
        public static bool IsPlayers(ulong character) => _players.Contains(character);

        private static bool Prefix()
        {
            if (!Session.Active || !SavedGameManager.Instance.IsGameLoaded) return true;
            _players = new HashSet<ulong>(Session.Instance.PlayerHouseholds.SelectMany(h => HouseholdManager.Instance.GetHouseholdByGUID(h)?.Data.Characters ?? new List<ulong>()));
            if (Session.IsHost) { KeepAroundGuests(); return true; }
            if (Session.Instance.Status != "playing") return true;
            if (Time.unscaledTime >= _nextView)
            {
                _nextView = Time.unscaledTime + 0.5f;
                var view = View;
                Session.Instance.Server.Send(Msg.View, w => { w.Write(view.HasValue); var v = view ?? Vector3.zero; w.Write(v.x); w.Write(v.y); w.Write(v.z); });
            }
            FollowHost();
            return false;
        }

        private static void KeepAroundGuests()
        {
            var views = Session.Instance.Peers.Where(p => p.Ready && p.View.HasValue).Select(p => p.View.Value).ToList();
            var lots = new HashSet<ulong>();
            foreach (var peer in Session.Instance.RemoteHouseholds)
            {
                lots.UnionWith(peer.LotGuids);
                foreach (ulong c in HouseholdManager.Instance.GetHouseholdByGUID(peer.Household).Data.Characters)
                {
                    var on = CharacterManager.Instance.GetCharacterByGUID(c)?.Data.OnLotPerimeterZone;
                    if (on != null) lots.Add(on.RealLotGUID);
                }
            }
            float near = Near * HostMargin;
            foreach (var c in CharacterManager.Instance.Characters)
            {
                var d = c.Data;
                if (c.IsDummy || c.IsInHousehold) continue;
                ulong lot = d.CurrentTownAutonomyWalkPath.Count > 0 ? 0 : d.CurrentTownAutonomyTargetLot != 0 ? d.CurrentTownAutonomyTargetLot : d.OnLotPerimeterZone?.RealLotGUID ?? 0;
                if (!(lot != 0 && lots.Contains(lot)) && !views.Any(v => (v - d.Position).sqrMagnitude < near * near)) continue;
                d.IsNearCamera = true;
                d.IsNearCameraLastTimeChanged = Time.unscaledTime;   // the game waits 10 s after this before it unloads
            }
        }

        private static void FollowHost()
        {
            var view = View;
            bool added = false;
            foreach (var c in CharacterManager.Instance.Characters.ToList())
            {
                bool show;
                if (c.IsDummy || c.Visual.Data.InPhotoMode || c.WaitingToBeUsedByStoryboard || StoryboardManager.Instance.IsCharacterInStoryboardBeingEditedOrPlayed(c.GUID)) show = true;
                else if (!Session.Instance.Replicas.TryGetValue(c.GUID, out var replica)) show = c.IsInHousehold || c.IsVisualLoaded;   // the host does not know them yet
                else
                {
                    float near = Near * (c.IsVisualLoaded ? LeaveMargin : 1f);
                    show = replica.Loaded && (IsPlayers(c.GUID) || c.SocialGroup?.CharactersInGroup.Any(IsPlayers) == true
                                              || view.HasValue && (view.Value - replica.Position).sqrMagnitude < near * near);
                    if (show && !c.IsVisualLoaded && !IsPlayers(c.GUID)) { if (added) continue; added = true; }   // one neighbour per frame, no hitches
                }
                if (show == c.IsVisualLoaded) continue;
                if (show) { CharacterManager.Instance.ReloadCharacterVisual(c); BetaReport.Did("model shown"); }
                else
                {
                    CharacterManager.Instance.GetLoadedCharacterVisual(c.GUID)?.gameObject.SetActive(false);   // the game's own unload also empties the queue and leaves conversations
                    c.IsVisualLoaded = false;
                }
            }
        }

        // Null if the character can be seen here, otherwise why not.
        public static string NotDrawn(AssetCharacter c)
        {
            if (c.Data.CarriedByCharacterGUID != 0) return null;   // the game shows or hides them with whoever carries them
            var camera = PlayerManager.Instance.HybridPlayer1.HybridCamera.FreeCamera.CameraTransform.position;
            if ((camera - c.Data.Position).magnitude > Settings.Get<Performance>().MaximumDistanceToRenderCharacter - 5) return null;   // nobody is drawn from that far
            if (!c.IsVisualLoaded) return "no model";
            var visual = CharacterManager.Instance.GetLoadedCharacterVisual(c.GUID);
            if (visual == null || !visual.gameObject.activeInHierarchy) return "model missing";
            var on = c.Data.OnZoneWallObject;
            if (visual.IsVisible) return null;
            return $"model hidden, floor {on?.Layer ?? -1} of {(on != null ? PlayerManager.Instance.Players[0].GetLotLayer(on.LotPlacedOnGUID) : 0)}, terrain {c.Data.IsOnTerrain}";
        }
    }

    // Guest: the game refreshes the floor of its own family every frame and of one neighbour at a time. Other players' families deserve the same,
    // or they stay hidden for seconds after taking the stairs.
    [HarmonyPatch(typeof(FindCurrentLotAndZoneOfCharacters), nameof(FindCurrentLotAndZoneOfCharacters.Update))]
    internal static class FloorOfOtherPlayers
    {
        private static readonly List<AssetCharacter> Marked = new List<AssetCharacter>();

        private static void Prefix()
        {
            if (!Session.IsClient) return;
            foreach (var c in CharacterManager.Instance.Characters)
                if (!c.IsInHousehold && Presence.IsPlayers(c.GUID)) { c.IsInHousehold = true; Marked.Add(c); }
        }

        private static void Finalizer()
        {
            foreach (var c in Marked) c.IsInHousehold = false;
            Marked.Clear();
        }
    }
}
