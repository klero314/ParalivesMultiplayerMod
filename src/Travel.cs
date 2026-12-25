using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using Setting;
using UnityEngine;

namespace ParalivesOnline
{
    // Fast travel: the map opens for the player who asked for it, the host moves the characters and that player's family pays.
    // Without a map the host travels without its own fade, camera or sound.
    public static class Travel
    {
        private static bool _remote;   // host: somebody else's journey

        public static bool NeedsMap(Outcome outcome) => Settings.Get<FastTravelMethods>().GetFastTravelMethodByGUID(outcome.FastTravelMethod)?.NeedsMapSelectionBasedOnItem == true;

        // The fade is only shown when somebody selected is travelling.
        [HarmonyPatch(typeof(FastTravelProcessor), nameof(FastTravelProcessor.Process))]
        private static class WithoutMap
        {
            private static void Prefix(out List<ulong> __state)
            {
                __state = null;
                if (!Session.IsHost || Pickers.Screen == null) return;
                var player = PlayerManager.Instance.Players[0];
                __state = player.SelectedCharactersGUID;
                player.SelectedCharactersGUID = new List<ulong>();
                _remote = true;
            }

            private static void Finalizer(List<ulong> __state)
            {
                if (__state == null) return;
                PlayerManager.Instance.Players[0].SelectedCharactersGUID = __state;
                _remote = false;
            }
        }

        [HarmonyPatch(typeof(FastTravelMethods), nameof(FastTravelMethods.DoFastTravel))]
        private static class Leave
        {
            private static void Prefix(ulong[] characters, Vector3 position, ref bool moveCamera, ref bool zoomCamera, ref ulong audio)
            {
                if (_remote) { moveCamera = zoomCamera = false; audio = 0; }
                if (!Session.IsClient) return;
                ulong method = PlayerManager.Instance.Players[0].TownMapForFastTravelMethod;
                Session.Instance.Server.Send(Msg.Travel, w =>
                {
                    w.Write(method); w.Write(position.x); w.Write(position.y); w.Write(position.z);
                    w.Write(characters.Length); foreach (ulong c in characters) w.Write(c);
                });
            }
        }

        [HarmonyPatch(typeof(FastTravelMethods), nameof(FastTravelMethods.EndFastTravel))]
        private static class Pay
        {
            private static bool Prefix() => !Session.IsClient;
        }

        public static void Receive(Peer from, BinaryReader r)
        {
            var methods = Settings.Get<FastTravelMethods>();
            var method = methods.GetFastTravelMethodByGUID(r.ReadUInt64());
            var to = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            var who = new List<ulong>();
            for (int n = r.ReadInt32(); n > 0; n--) who.Add(r.ReadUInt64());
            // their own family, and whoever is with them
            bool allowed = who.Any(c => Session.Owns(from, c)) && who.All(c => Session.Owns(from, c) || SocialGroupManager.Instance.GetCharacterCurrentSocialGroup(c)?.CharactersInGroup.Any(o => Session.Owns(from, o)) == true);
            if (method == null || !allowed || float.IsNaN(to.x + to.y + to.z)) { Plugin.Log.LogWarning("journey rejected"); return; }
            _remote = true;
            try { HouseholdContext.Run(from, () => { methods.DoFastTravel(who.ToArray(), to, false, false, 0); methods.EndFastTravel(who.ToArray(), method.Cost); }); }
            finally { _remote = false; }
            Plugin.Log.LogInfo($"{who.Count} characters travelled");
        }
    }
}
