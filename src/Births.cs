using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;

namespace ParalivesOnline
{
    // A baby is created on the host, but it is named on the screen of the player whose character gave birth or adopted.
    public static class Births
    {
        private static readonly List<(List<ulong> babies, ulong parent, ulong other)> Waiting = new List<(List<ulong>, ulong, ulong)>();   // client

        public static void Reset() => Waiting.Clear();

        // Adopting points the camera at the baby just before opening the window.
        private static ulong _follow;
        public static void RememberCamera() => _follow = PlayerManager.Instance.HybridPlayer1.Player.CameraCurrentCharacterFollowTarget;

        [HarmonyPatch(typeof(UIBabyIsBorn), nameof(UIBabyIsBorn.Show), typeof(List<AssetCharacter>), typeof(AssetCharacter), typeof(ulong))]
        private static class Window
        {
            private static bool Prefix(List<AssetCharacter> babies, AssetCharacter pregnantCharacter, ulong otherParent)
            {
                var peer = Session.IsHost ? Session.Instance.OwnerOf(pregnantCharacter.GUID) : null;
                if (peer == null) return true;
                PlayerManager.Instance.HybridPlayer1.Player.CameraCurrentCharacterFollowTarget = _follow;
                foreach (var baby in babies)
                {
                    // a proper name already, in case the player leaves before choosing one
                    if (string.IsNullOrEmpty(baby.Data.FirstName)) baby.Data.FirstName = CharacterManager.Instance.GetRandomCharacterName(baby, useGender: true, canUseCopyrighted: true).FirstName;
                    if (string.IsNullOrEmpty(baby.Data.LastName)) baby.Data.LastName = pregnantCharacter.Data.LastName;
                    CharacterManager.Instance.NPCBabiesJustBorn.Add(baby);   // the window would have made its portrait
                }
                peer.Send(Msg.Birth, w => { w.Write(pregnantCharacter.GUID); w.Write(otherParent); w.Write(babies.Count); babies.ForEach(b => w.Write(b.GUID)); });
                Plugin.Log.LogInfo($"{babies.Count} babies born to a remote player");
                return false;
            }
        }

        // The birth belongs to the remote household, and the host's camera stays where it was.
        [HarmonyPatch(typeof(PregnancyManager), nameof(PregnancyManager.GiveBirth))]
        private static class Birth
        {
            private static void Prefix(ulong pregnantCharacterGUID, out (bool entered, ulong follow) __state) =>
                __state = (Session.IsHost && HouseholdContext.Enter(Session.Instance.OwnerOf(pregnantCharacterGUID)), PlayerManager.Instance.HybridPlayer1.Player.CameraCurrentCharacterFollowTarget);

            private static void Finalizer((bool entered, ulong follow) __state)
            {
                if (!__state.entered) return;
                HouseholdContext.Exit();
                PlayerManager.Instance.HybridPlayer1.Player.CameraCurrentCharacterFollowTarget = __state.follow;
            }
        }

        public static void Receive(BinaryReader r)
        {
            ulong parent = r.ReadUInt64(), other = r.ReadUInt64();
            var babies = new List<ulong>();
            for (int n = r.ReadInt32(); n > 0; n--) babies.Add(r.ReadUInt64());
            Waiting.Add((babies, parent, other));
        }

        // The window opens once the babies themselves have arrived and are part of the household.
        public static void ClientTick()
        {
            if (Waiting.Count == 0) return;
            var (guids, parent, other) = Waiting[0];
            var household = HouseholdManager.Instance.GetHouseholdByGUID(Session.Instance.MyHousehold);
            var babies = guids.Select(g => CharacterManager.Instance.GetCharacterByGUID(g)).ToList();
            var window = UI.Get<UIBabyIsBorn>(0);
            if (window.IsVisible || babies.Contains(null) || !guids.All(household.Data.Characters.Contains)) return;
            Waiting.RemoveAt(0);
            window.Show(babies, CharacterManager.Instance.GetCharacterByGUID(parent), CharacterManager.Instance.GetCharacterByGUID(other) == null ? 0 : other);
            PlayerManager.Instance.HybridPlayer1.Player.CameraCurrentCharacterFollowTarget = guids[0];
        }
    }
}
