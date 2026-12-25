using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace ParalivesOnline
{
    // Building. Once the player's undo history has been still for a moment, the edited lot is compared with its last known
    // state: the walls travel whole if they changed, the furniture only as differences.
    public static class LotSync
    {
        [Serializable]
        private class Structure
        {
            public List<AssetLotDataNode> Nodes;
            public List<AssetLotDataWall> Walls;
            public List<AssetLotDataZone> Zones;
            public int LayerOffset, MinimumLayer;
        }

        private class Known { public string Structure; public Dictionary<int, string> Items; }

        private static readonly Dictionary<ulong, Known> Last = new Dictionary<ulong, Known>();
        public static bool AlwaysRebuild;   // for the tests
        private static (int, int) _seen;
        private static bool _pending, _wasBuilding;
        private static float _stillSince;

        // The brush, the hammer, mouldings... are separate modes for the game.
        public static bool Building => PlayerManager.Instance.Players[0].State is not (GameStates.LiveMode or GameStates.CharacterCreator or GameStates.PrefabEditor or GameStates.Photo);

        public static void Reset() { Last.Clear(); _pending = _wasBuilding = false; }

        private static string ReadStructure(AssetLot lot)
        {
            LotManager.Instance.FetchLotData(lot);
            var zones = lot.Data.Zones.Select(z => { z.LastTimeEdited = default; return z; }).ToList();
            return JsonUtility.ToJson(new Structure { Nodes = lot.Data.Nodes, Walls = lot.Data.Walls, Zones = zones, LayerOffset = lot.Data.LayerOffset, MinimumLayer = lot.Data.MinimumLayer });
        }

        private static Known Capture(AssetLot lot)
        {
            var items = new Dictionary<int, string>();
            foreach (var item in lot.LotItems)
                if (item != null && item.gameObject.activeInHierarchy && !item.IsLotMovementItem) items[item.InstanceID] = JsonUtility.ToJson(ItemManager.Instance.RootToAsset(item));
            return new Known { Structure = ReadStructure(lot), Items = items };
        }

        private static IEnumerable<AssetLot> MyLots() => HouseholdManager.Instance.CurrentPlayerHouseholdLots.Where(l => ItemSync.IsReal(l) && !l.IsLoadingNow());
        private static bool IsLoadingNow(this AssetLot lot) => GameLoadingManager.Instance.RunningRequestCount + GameLoadingManager.Instance.PendingRequestCount > 0;

        public static void Tick()
        {
            var player = PlayerManager.Instance.Players[0];
            bool building = Building;
            if (building && !_wasBuilding)
            {
                foreach (var lot in MyLots()) Last[lot.GUID] = Capture(lot);
                _seen = (player.UndoRedo.LastCreatedID, player.UndoRedo.ActionCursor);
            }
            if (building)
            {
                var now = (player.UndoRedo.LastCreatedID, player.UndoRedo.ActionCursor);
                if (now != _seen) { _seen = now; _pending = true; _stillSince = Time.unscaledTime; }
            }
            if (_pending && (!building || Time.unscaledTime - _stillSince > 1.5f && !Input.GetMouseButton(0))) { _pending = false; SendChanges(); }
            else if (!building && _wasBuilding) SendChanges();   // edits that leave no undo entry
            _wasBuilding = building;
        }

        public static void SendChanges()
        {
            foreach (var lot in MyLots().ToList())
            {
                if (!Last.TryGetValue(lot.GUID, out var before)) { Last[lot.GUID] = Capture(lot); continue; }
                var now = Capture(lot);
                Last[lot.GUID] = now;
                string structure = now.Structure != before.Structure ? now.Structure : "";
                var changed = now.Items.Where(i => !before.Items.TryGetValue(i.Key, out string old) || old != i.Value).Select(i => i.Value).ToList();
                var gone = before.Items.Keys.Where(i => !now.Items.ContainsKey(i)).ToList();
                if (Session.IsHost) { changed.Clear(); gone.Clear(); }   // ItemSync already sends the host's
                if (structure == "" && changed.Count + gone.Count == 0) continue;
                Plugin.Log.LogInfo($"build: lot {lot.GUID} walls {(structure != "" ? "changed" : "same")}, items {changed.Count} changed {gone.Count} removed");
                Action<BinaryWriter> write = w =>
                {
                    w.Write(lot.GUID); w.WriteText(structure);
                    w.Write(changed.Count); changed.ForEach(w.Write);
                    w.Write(gone.Count); gone.ForEach(w.Write);
                };
                if (Session.IsHost) foreach (var p in Session.Instance.Peers) p.SendChange(Msg.Lot, write);
                else Session.Instance.Server.Send(Msg.Lot, write);
            }
        }

        public static void Apply(Peer from, BinaryReader r)
        {
            ulong guid = r.ReadUInt64();
            string structure = r.ReadText();
            var changed = new List<AssetLotDataItem>();
            for (int n = r.ReadInt32(); n > 0; n--) changed.Add(JsonUtility.FromJson<AssetLotDataItem>(r.ReadString()));
            var gone = new List<int>();
            for (int n = r.ReadInt32(); n > 0; n--) gone.Add(r.ReadInt32());

            var lot = LotManager.Instance.GetLotByGUID(guid);
            if (lot == null) return;
            if (from != null && HouseholdManager.Instance.GetHouseholdByGUID(from.Household)?.Data.OwnedLots.Contains(guid) != true)
            {
                Plugin.Log.LogWarning("build rejected: not the owner");
                return;
            }
            foreach (int id in gone) ItemSync.Remove(guid, id);
            if (structure != "") Rebuild(lot, JsonUtility.FromJson<Structure>(structure));
            foreach (var item in changed) ItemSync.Apply(guid, item);
            if (Last.ContainsKey(guid)) Last[guid] = Capture(lot);
            LotManager.Instance.DirtyPathfindingForLot(guid);
            Plugin.Log.LogInfo($"build applied to lot {guid}: walls {structure != ""}, items {changed.Count}, removed {gone.Count}");
            if (from != null && structure != "")
                foreach (var p in Session.Instance.Peers.Where(p => p != from))
                    p.SendChange(Msg.Lot, w => { w.Write(guid); w.WriteText(structure); w.Write(0); w.Write(0); });
        }

        // The same walls and floors without their paint, one text for each. Every machine lists them in its own order, and keeps corners no wall uses any more.
        private static HashSet<string> Shape(string structure)
        {
            var s = JsonUtility.FromJson<Structure>(structure);
            foreach (var p in s.Zones.SelectMany(z => z.ZonePlatforms)) { p.Colors = null; p.ParaMaterialGUID = 0; p.FloorOrientation = 0; }
            foreach (var w in s.Walls.SelectMany(w => w.WallSections)) { w.ColorsSideA = w.ColorsSideB = w.FenceColors = null; w.ParaMaterialGUIDA = w.ParaMaterialGUIDB = 0; }
            foreach (var z in s.Zones) { z.AveragePosition = default; z.SurfaceArea = 0; }   // worked out by each machine
            foreach (var z in s.Zones) z.ZonePlatforms = z.ZonePlatforms.OrderBy(p => p.InstanceID).ToList();
            foreach (var w in s.Walls) w.WallSections = w.WallSections.OrderBy(p => p.InstanceID).ToList();
            var corners = new HashSet<int>(s.Walls.SelectMany(w => new[] { w.NodeAInstanceID, w.NodeBInstanceID }));
            return new HashSet<string>(s.Nodes.Where(n => corners.Contains(n.InstanceID)).Select(n => JsonUtility.ToJson(n)).Concat(s.Walls.Select(w => JsonUtility.ToJson(w))).Concat(s.Zones.Select(z => JsonUtility.ToJson(z)))
                .Append($"{s.LayerOffset} {s.MinimumLayer}"));
        }

        // The lot's own lists of pieces are only good while it loads.
        public static Dictionary<int, ZoneWallPlatformObject> Floors(AssetLot lot) => ZoneManager.Instance.GetLotZones(lot.GUID).OfType<ZoneWallObject>().SelectMany(z => z.Platforms).Where(p => p != null).GroupBy(p => p.InstanceID).ToDictionary(g => g.Key, g => g.First());
        public static Dictionary<int, SegmentWallSectionObject> Walls(AssetLot lot) => SegmentManager.Instance.GetLotSegments(lot.GUID).OfType<SegmentWallObject>().SelectMany(w => w.WallSections).Where(w => w != null).GroupBy(w => w.InstanceID).ToDictionary(g => g.Key, g => g.First());

        // Only paint changed: the house stays up, with whoever is sleeping or cooking in it.
        private static void Repaint(AssetLot lot, Structure s)
        {
            var floors = Floors(lot); var walls = Walls(lot);
            foreach (var p in s.Zones.SelectMany(z => z.ZonePlatforms))
            {
                if (!floors.TryGetValue(p.InstanceID, out var floor)) continue;
                floor.SurfaceGUID = p.ParaMaterialGUID; floor.Colors = p.Colors; floor.FloorOrientation = p.FloorOrientation;
                ZoneManager.Instance.DirtyPlatformMaterials.AddUnique(floor);
            }
            foreach (var w in s.Walls.SelectMany(w => w.WallSections))
            {
                if (!walls.TryGetValue(w.InstanceID, out var wall)) continue;
                wall.SurfaceSideAGUID = w.ParaMaterialGUIDA; wall.ColorsSideA = w.ColorsSideA;
                wall.SurfaceSideBGUID = w.ParaMaterialGUIDB; wall.ColorsSideB = w.ColorsSideB;
                wall.FenceColors = w.FenceColors;
                SegmentManager.Instance.DirtyMaterials.AddUnique(wall.Wall);
            }
            lot.IsSaveDirty = lot.IsImpostorDirty = true;
            Plugin.Log.LogInfo($"lot {lot.GUID} repainted");
        }

        private static void Rebuild(AssetLot lot, Structure s)
        {
            bool real = ItemSync.IsReal(lot);
            if (real)
            {
                var here = Shape(ReadStructure(lot)); var there = Shape(JsonUtility.ToJson(s));
                if (here.SetEquals(there) && !AlwaysRebuild) { Repaint(lot, s); return; }
                Plugin.Log.LogInfo($"lot {lot.GUID} rebuilt: {here.Except(there).Count()} pieces out, {there.Except(here).Count()} in, like {here.Except(there).FirstOrDefault()} -> {there.Except(here).FirstOrDefault()}");
            }
            var standing = CharacterManager.Instance.Characters.Where(c => c.IsVisualLoaded && LotManager.Instance.GetLotFromPosition(c.Data.Position) == lot.GUID)
                .Select(c => (c.Data, c.Data.Position, c.Data.Rotation)).ToList();
            if (real)
            {
                LotManager.Instance.FetchItems(lot);
                LotManager.Instance.BulldozeLot(lot.GUID, 0, true, true, true, false);
            }
            lot.Data.Nodes = s.Nodes; lot.Data.Walls = s.Walls; lot.Data.Zones = s.Zones;
            lot.Data.LayerOffset = s.LayerOffset; lot.Data.MinimumLayer = s.MinimumLayer;
            lot.IsSaveDirty = lot.IsImpostorDirty = true;
            if (!real) return;
            Settling.Until[lot.GUID] = Time.unscaledTime + 5f;
            SegmentManager.Instance.ChangedWallHeightWaitFrames = 2;
            LotManager.Instance.LoadLot(lot, false, default, true);
            // Outside a loading screen the game works out floor heights and draws walls only for the houses of its own family.
            Physics.SyncTransforms();
            ZoneManager.Instance.UpdateZonesForLot(lot, false);
            LotManager.Instance.RefreshClustersForLot(lot);
            foreach (var (data, position, rotation) in standing) { data.Position = position; data.Rotation = rotation; }
        }
    }

    // While a rebuilt lot has no colliders yet, the game believes its furniture lost the floor and sells it.
    // Whoever built already said what was removed.
    [HarmonyPatch(typeof(DeleteItemEvent), nameof(DeleteItemEvent.UpdateMessage))]
    internal static class Settling
    {
        public static readonly Dictionary<ulong, float> Until = new Dictionary<ulong, float>();

        private static bool Prefix(MessageDeleteItem message)
        {
            // Outside build mode the game itself sells what lost its support. On a client that is the host's call, and so is the money.
            if (Session.IsClient && message.CombineWithLastUndoRedo && !LotSync.Building) return false;
            var item = message.ItemToDelete;
            if (item == null || !Until.TryGetValue(item.LotPlacedOnGUID, out float until) || Time.unscaledTime > until) return true;
            if (item.FloorPlacedOn != null) ItemManager.Instance.ItemOnFloorInitialize.AddUnique(item);   // the check had cleared its placement
            if (item.WallSectionPlacedOn != null) ItemManager.Instance.ItemOnWallInitialize.AddUnique(item);
            return false;
        }
    }

    // Moving into a pre-built house gives it a new id. Everybody repeats the copy with the id the first one got.
    [HarmonyPatch(typeof(AssetManager), nameof(AssetManager.GetNewGUID))]
    internal static class ForcedGuid
    {
        public static ulong Next;
        private static bool Prefix(ref ulong __result)
        {
            if (Next == 0) return true;
            __result = Next; Next = 0;
            return false;
        }
    }

    [HarmonyPatch(typeof(LotManager), nameof(LotManager.CopyProxyLot))]
    public static class ProxyCopy
    {
        private static bool _replaying;

        private static void Postfix(ulong lotGUID, ulong proxyLotGUID, ulong __result)
        {
            if (!Session.Active || _replaying) return;
            Announce(null, lotGUID, proxyLotGUID, __result);
        }

        private static void Announce(Peer except, ulong lot, ulong proxy, ulong copy)
        {
            Action<BinaryWriter> write = w => { w.Write(lot); w.Write(proxy); w.Write(copy); };
            if (!Session.IsHost) Session.Instance.Server.Send(Msg.Proxy, write);
            else foreach (var p in Session.Instance.Peers) if (p != except) p.SendChange(Msg.Proxy, write);
        }

        public static void Apply(Peer from, BinaryReader r)
        {
            ulong lot = r.ReadUInt64(), proxy = r.ReadUInt64(), copy = r.ReadUInt64();
            var perimeter = ZoneManager.Instance.GetLotPerimeterZoneObjectByGUID(lot);
            if (perimeter == null || !perimeter.IsUsingProxyPremadeLot || AssetManager.Instance.GetAsset(copy) != null) return;
            _replaying = true;
            try { ForcedGuid.Next = copy; LotManager.Instance.CopyProxyLot(lot, proxy); }
            finally { _replaying = false; ForcedGuid.Next = 0; }
            if (Session.IsHost) Announce(from, lot, proxy, copy);
        }

        // Host: what the game does when a household starts being played, for a remote one.
        public static void MoveIn(AssetHousehold household)
        {
            CopyProxies(household);
            var d = household.Data;
            if (d.WasPlayedOnce || d.OwnedLots.Count == 0) return;
            var characters = d.Characters.Select(c => CharacterManager.Instance.GetCharacterByGUID(c)).Where(c => c != null).ToList();
            foreach (var c in characters) OccupationsManager.Instance.GiveVacationDay(c);
            HouseholdManager.Instance.PlaceCharactersAtFrontLotSegment(characters, d.OwnedLots[0]);
            d.WasPlayedOnce = d.BoughtLotOnce = true;
            household.IsSaveDirty = true;
        }

        private static void CopyProxies(AssetHousehold household)
        {
            foreach (ulong lot in household.Data.OwnedLots.ToList())
            {
                var perimeter = ZoneManager.Instance.GetLotPerimeterZoneObjectByGUID(lot);
                if (perimeter == null || !perimeter.IsUsingProxyPremadeLot) continue;
                ulong copy = LotManager.Instance.CopyProxyLot(perimeter.ProxyPremadeLotGUID);
                household.Data.OwnedLots.Remove(lot);
                household.Data.OwnedLots.AddUnique(copy);
                household.IsSaveDirty = true;
                TownManager.Instance.CurrentTown.LotPerimeters.IsSaveDirty = true;
            }
        }
    }

    public static class LotTrade
    {
        [HarmonyPatch(typeof(UILotInfo), "BuyLot")]
        private static class Buy
        {
            private static void Prefix(LotPerimeterZoneObject ____lot, out ulong __state)
            {
                __state = ____lot.LotGUID;
                if (Session.IsClient) NewArrivals.SendHouseholdIfNew();
            }
            private static void Postfix(LotPerimeterZoneObject ____lot, ulong __state) => Announce(__state, ____lot.LotGUID, true);
        }

        [HarmonyPatch(typeof(UILotInfo), nameof(UILotInfo.SellLot))]
        private static class Sell
        {
            private static void Postfix(LotPerimeterZoneObject ____lot)
            {
                if (!HouseholdManager.Instance.OwnsLot(____lot.LotGUID)) Announce(____lot.LotGUID, ____lot.LotGUID, false);
            }
        }

        // The price travels as a change to the household's money.
        public static void Announce(ulong before, ulong after, bool bought)
        {
            if (!Session.Active) return;
            Action<BinaryWriter> write = w => { w.Write(HouseholdManager.Instance.CurrentHouseholdGUID); w.Write(before); w.Write(after); w.Write(bought); };
            if (Session.IsHost) foreach (var p in Session.Instance.Peers) p.SendChange(Msg.Trade, write);
            else { DataSync.SendEdits(); Session.Instance.Server.Send(Msg.Trade, write); }
        }

        public static void Apply(Peer from, BinaryReader r)
        {
            ulong buyer = r.ReadUInt64(), before = r.ReadUInt64(), after = r.ReadUInt64();
            bool bought = r.ReadBoolean();
            var household = HouseholdManager.Instance.GetHouseholdByGUID(buyer);
            var owner = HouseholdManager.Instance.GetHouseholdOwnerOfLot(before);
            if (household == null || from != null && (buyer != from.Household || bought && owner != null && owner != household || !bought && owner != household))
            {
                Plugin.Log.LogWarning("lot trade rejected");
                from?.SentData.Remove((Kind.Household, buyer));   // sends the real state back
                return;
            }
            if (bought)
            {
                household.Data.OwnedLots.AddUnique(after);
                household.IsTemporaryHousehold = false;
                if (AssetManager.Instance.GetAsset(after) is AssetLot lot) { lot.Data.Bills.Clear(); lot.Data.TimePurchased = ParaTime.TotalMinutes; }
                if (from != null) ProxyCopy.MoveIn(household);
                Session.KeepLotLoaded(after);
            }
            else
            {
                household.Data.OwnedLots.Remove(before);
                // the seller now sees the house closed: nobody of theirs may stay inside
                var inside = household.Data.Characters.Select(CharacterManager.Instance.GetCharacterByGUID).Where(c => c != null && CharacterManager.Instance.GetLotForCharacter(c) == before).ToList();
                if (from != null && inside.Count > 0) HouseholdManager.Instance.PlaceCharactersAtFrontLotSegment(inside, before);
            }
            household.IsSaveDirty = true;
            TownManager.Instance.CurrentTown.LotPerimeters.IsSaveDirty = true;
            Plugin.Log.LogInfo($"{household.Data.GetHouseholdName()} {(bought ? "bought" : "sold")} lot {after}");
            if (from == null) return;
            foreach (var p in Session.Instance.Peers.Where(p => p != from))
                p.SendChange(Msg.Trade, w => { w.Write(buyer); w.Write(before); w.Write(after); w.Write(bought); });
        }
    }

    // Lots where any player lives stay loaded.
    [HarmonyPatch(typeof(LotManager), nameof(LotManager.ReplaceNonOwnedNonVisitedRealLotsWithImpostors))]
    internal static class KeepPlayersLots
    {
        private static void Prefix(ref List<ulong> lots) { if (Session.Active) lots = lots.Concat(Session.Instance.PlayersLots).Distinct().ToList(); }
    }

    // A bed rebuilt by somebody else's changes stays in this list as a destroyed object, and then no bed moves any more.
    [HarmonyPatch(typeof(UpdateCharacterBedDeformation), nameof(UpdateCharacterBedDeformation.LateUpdate))]
    internal static class LostBeds
    {
        private static void Prefix()
        {
            var beds = BedDeformationManager.Instance.BedDeformationCharacters;
            foreach (var bed in beds.Keys.Where(b => b == null || b.MeshFilter == null).ToList()) beds.Remove(bed);
        }
    }
}
