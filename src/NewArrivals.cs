using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using HarmonyLib;

namespace ParalivesOnline
{
    // Characters and households that did not exist when the world was sent: births, new neighbours, a player's own family.
    // Each one is a folder in the save, so the folder travels.
    public static class NewArrivals
    {
        private static float _next;
        public static readonly HashSet<ulong> KnownByHost = new HashSet<ulong>();   // client

        public static HashSet<ulong> Everybody() =>
            new HashSet<ulong>(CharacterManager.Instance.Characters.Where(c => !c.IsDummy).Select(c => c.GUID).Concat(HouseholdManager.Instance.AllHouseholds.Select(h => h.GUID)));

        public static void HostTick(List<Peer> peers)
        {
            if (UnityEngine.Time.unscaledTime < _next) return;
            _next = UnityEngine.Time.unscaledTime + 1f;
            var all = Everybody();
            foreach (var peer in peers.Where(p => p.Ready))
            {
                var fresh = all.Where(g => !peer.Known.Contains(g)).ToList();
                foreach (ulong guid in fresh.OrderBy(g => AssetManager.Instance.GetAsset(g) is AssetHousehold ? 0 : 1))
                {
                    if (!peer.Known.Add(guid)) continue;   // came inside its household
                    var asset = AssetManager.Instance.GetAsset(guid);
                    if (asset is AssetHousehold h)
                    {
                        if (h.IsTemporaryHousehold || h.Data.Characters.Count == 0) { peer.Known.Remove(guid); continue; }   // still in the creator
                        foreach (ulong c in h.Data.Characters) peer.Known.Add(c);
                    }
                    else if (asset is AssetCharacter c && c.Household?.IsTemporaryHousehold == true) { peer.Known.Remove(guid); continue; }
                    byte[] package = Pack(asset);
                    peer.Send(Msg.Package, package);
                    Plugin.Log.LogInfo($"sent new {asset.GetType().Name} {guid}, {package.Length / 1024} KB");
                }
            }
        }

        public static void SendHouseholdIfNew()
        {
            var household = HouseholdManager.Instance.CurrentHousehold;
            if (household == null || KnownByHost.Contains(household.GUID)) return;
            household.IsTemporaryHousehold = false;
            KnownByHost.Add(household.GUID);
            Session.Instance.Server.Send(Msg.Package, Pack(household));
            Session.Instance.PlayAs(household.GUID);
            Session.Instance.MyHousehold = household.GUID;   // from here on, what it spends is an edit
            DataSync.Reset();
            DataSync.Rebase();
            Plugin.Log.LogInfo("sent my new household " + household.Data.GetHouseholdName());
        }

        private static byte[] Pack(AssetData asset)
        {
            foreach (var c in asset is AssetHousehold h ? h.Data.Characters.Select(g => CharacterManager.Instance.GetCharacterByGUID(g)).Where(c => c != null) : new[] { (AssetCharacter)asset })
            {
                c.Visual.IsSaveDirty = true;
                c.MustBeDeleted = false;   // the game's mark for "not saved yet"
                c.TriggerSave();
                AssetManager.Instance.WriteMetaFile(c);
            }
            asset.TriggerSave();
            AssetManager.Instance.WriteMetaFile(asset);
            string root = Path.GetFullPath(SavedGameManager.Instance.CurrentSavedGame.FilePath), dir = Path.GetFullPath(asset.FilePath);
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
                foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    zip.CreateEntryFromFile(file, file.Substring(root.Length + 1).Replace('\\', '/'));
            return ms.ToArray();
        }

        // Returns the package's id, or 0 if it was not accepted.
        public static ulong Unpack(byte[] data, bool householdOnly)
        {
            string root = Path.GetFullPath(SavedGameManager.Instance.CurrentSavedGame.FilePath) + Path.DirectorySeparatorChar;
            using var zip = new ZipArchive(new MemoryStream(data));
            // the package folder is the deepest folder every file shares
            string first = zip.Entries.Select(e => e.FullName).OrderBy(n => n.Count(c => c == '/')).First();
            string folder = first.Substring(0, first.LastIndexOf('/'));
            string dir = Path.GetFullPath(root + folder);
            bool valid = (folder.EndsWith(".household") && !folder.Contains("/") || !householdOnly && folder.EndsWith(".character"))
                         && zip.Entries.Sum(e => e.Length) < 256L * 1024 * 1024
                         && zip.Entries.All(e => Path.GetFullPath(root + e.FullName).StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                         && dir.StartsWith(root, StringComparison.OrdinalIgnoreCase);
            if (!valid || Directory.Exists(dir)) { Plugin.Log.LogWarning("package rejected: " + folder); return 0; }
            foreach (var entry in zip.Entries)
            {
                string path = Path.GetFullPath(root + entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                entry.ExtractToFile(path);
            }
            var asset = AssetManager.Instance.RegisterAsset(dir);
            if (asset == null) return 0;
            if (asset.ParentPackageAssetGUID == 0) asset.ParentPackageAssetGUID = SavedGameManager.Instance.CurrentSavedGameGUID;
            var characters = asset is AssetHousehold h ? h.Data.Characters : new List<ulong> { asset.GUID };
            foreach (ulong c in characters) if (AssetManager.Instance.GetAsset(c) is AssetCharacter ch) _ = ch.Data;   // registers it
            if (!householdOnly && asset is AssetCharacter newborn) CharacterManager.Instance.NPCBabiesJustBorn.Add(newborn);   // its portrait is made here
            Plugin.Log.LogInfo($"new {asset.GetType().Name} {asset.GUID} with {characters.Count} characters");
            return asset.GUID;
        }
    }
}
