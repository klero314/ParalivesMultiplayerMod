using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using Setting;
using UnityEngine;

namespace ParalivesOnline
{
    // Furniture, food, doors, lights... The host walks its items and sends the ones whose fingerprint changed.
    public static class ItemSync
    {
        private const int PerFrame = 400;
        private static int _cursor;
        private static HashSet<int> _carried = new HashSet<int>();
        public static readonly List<(ulong lot, int id)> Destroyed = new List<(ulong, int)>();
        private static readonly Dictionary<ItemObjectRoot, ulong> LastLot = new Dictionary<ItemObjectRoot, ulong>();

        // Two lots copied from the same design reuse the same item ids, so an item is only known by lot and id together.
        // One in somebody's hands still counts as being from the lot it was taken from.
        private static ulong LotOf(ItemObjectRoot item) => item.LotPlacedOnGUID != 0 ? item.LotPlacedOnGUID : item.PreviousLotPlacedOnGUID;
        private static (ulong lot, int id) Key(ItemObjectRoot item) => (LotOf(item), item.InstanceID);

        public static ItemObjectRoot Find(ulong lotGuid, int id)
        {
            var lot = LotManager.Instance.GetLotByGUID(lotGuid);
            var item = lot?.LotItems.Find(i => i != null && i.InstanceID == id);
            return item != null ? item : ItemManager.Instance.AllItems.Find(i => i != null && i.InstanceID == id && LotOf(i) == lotGuid);
        }

        // Some food is spawned from a prefab that is not in the catalogue, so its saved data alone cannot rebuild it.
        private static readonly Dictionary<ItemObjectRoot, ulong> Prefabs = new Dictionary<ItemObjectRoot, ulong>();
        private static ulong _prefab;   // the one to use for the item being created

        [HarmonyPatch(typeof(ItemManager), nameof(ItemManager.SpawnItemFromPrefab))]
        private static class RememberPrefab
        {
            private static void Postfix(ulong catalogueGUID, ulong prefabGUID, ItemObjectRoot __result)
            {
                if (__result != null && Settings.Get<Items>().GetItemByGUID(catalogueGUID) == null) Prefabs[__result] = prefabGUID;
            }
        }

        [HarmonyPatch(typeof(ItemManager), nameof(ItemManager.SpawnItemGeneric))]
        private static class UsePrefab
        {
            private static bool Prefix(ulong catalogueGUID, ulong lotGUID, Color[] colors, ref ItemObjectRoot __result)
            {
                if (_prefab == 0) return true;
                __result = ItemManager.Instance.SpawnItemFromPrefab(catalogueGUID, _prefab, lotGUID, colors);
                return false;
            }
        }

        public static int Unloading;   // > 0 while a lot is swapped for its impostor: those items still exist

        // ---------- host ----------

        public static Dictionary<(ulong, int), int> Baseline()
        {
            RefreshCarried();
            var all = new Dictionary<(ulong, int), int>();
            foreach (var item in ItemManager.Instance.AllItems) if (Travels(item) && !Prefabs.ContainsKey(item)) all[Key(item)] = Fingerprint(item);
            return all;
        }

        private static void RefreshCarried() => _carried = new HashSet<int>(CharacterManager.Instance.Characters.Select(c => c.Data.CarriedItemInstanceID).Where(i => i >= 0));

        // Props that only exist for an animation are spawned by each client's own animation.
        public static bool Travels(ItemObjectRoot item) =>
            item != null && item.InstanceID > 0 && !item.IsLotMovementItem && (item.LotPlacedOnGUID != 0 || _carried.Contains(item.InstanceID)) && !InEdition(item);

        private static bool InEdition(ItemObjectRoot item) => item == ItemManager.Instance.ItemInEditionRoot;

        public static int Fingerprint(ItemObjectRoot item)
        {
            unchecked
            {
                int h = item.CatalogueGUID.GetHashCode();
                h = h * 31 + item.LotPlacedOnGUID.GetHashCode();
                h = h * 31 + item.CharacterHoldingGUID.GetHashCode();
                h = h * 31 + item.CurrentSkinGUID.GetHashCode();
                h = h * 31 + (item.ItemPlacedOn != null ? item.ItemPlacedOn.InstanceID : 0);
                h = h * 31 + (item.gameObject.activeInHierarchy ? 1 : 0);
                if (item.CharacterHoldingGUID == 0)
                {
                    var p = item.CubeTransform.LocalPosition;
                    var r = item.transform.localEulerAngles;
                    h = h * 31 + Mathf.RoundToInt(p.x * 50) * 7 + Mathf.RoundToInt(p.y * 50) * 13 + Mathf.RoundToInt(p.z * 50);
                    h = h * 31 + Mathf.RoundToInt(r.y);
                }
                foreach (var seat in item.ItemChairSlots) if (seat.Value != null) h = h * 31 + seat.Value.ItemInSlotInstanceID;
                if (item.Colors != null) foreach (var c in item.Colors) h = h * 31 + c.GetHashCode();
                int states = 0;   // order does not matter
                foreach (var s in item.StateValues) states += s.Key.GetHashCode() * 31 + Mathf.RoundToInt(s.Value * 100);
                return h * 31 + states;
            }
        }

        public static void HostTick(List<Peer> peers)
        {
            var all = ItemManager.Instance.AllItems;
            if (_cursor >= all.Count)
            {
                _cursor = 0;
                RefreshCarried();
                if (LastLot.Count > all.Count * 2) foreach (var dead in LastLot.Keys.Where(i => i == null).ToList()) LastLot.Remove(dead);
                foreach (var dead in Prefabs.Keys.Where(i => i == null).ToList()) Prefabs.Remove(dead);
            }
            for (int end = Math.Min(all.Count, _cursor + PerFrame); _cursor < end; _cursor++)
            {
                var item = all[_cursor];
                if (!Travels(item)) continue;
                int print = Fingerprint(item);
                string json = null;
                var key = Key(item);
                if (LastLot.TryGetValue(item, out ulong was) && was != key.lot) Destroyed.Add((was, item.InstanceID));   // moved to another lot
                LastLot[item] = key.lot;
                foreach (var peer in peers)
                {
                    if (!peer.Ready || peer.Backlog > 50 || peer.SentItems.TryGetValue(key, out int old) && old == print) continue;
                    peer.SentItems[key] = print;
                    json ??= JsonUtility.ToJson(ItemManager.Instance.RootToAsset(item));
                    peer.Send(Msg.Item, w => { w.Write(key.lot); w.Write(Prefabs.TryGetValue(item, out ulong prefab) ? prefab : 0); w.Write(item.gameObject.activeSelf); w.WriteText(json); });
                }
            }
        }

        public static void Forget(ItemObjectRoot item) { Destroyed.Add(Key(item)); LastLot.Remove(item); }

        public static void SendDestroyed(List<Peer> peers)
        {
            foreach (var peer in peers)
            {
                if (Destroyed.Count > 0) peer.GoneItems.AddRange(Destroyed.Where(peer.SentItems.Remove));
                if (!peer.Ready || peer.GoneItems.Count == 0) continue;   // still joining: kept for later
                peer.Send(Msg.ItemGone, w => { w.Write(peer.GoneItems.Count); peer.GoneItems.ForEach(g => { w.Write(g.lot); w.Write(g.id); }); });
                peer.GoneItems.Clear();
            }
            Destroyed.Clear();
        }

        // ---------- receiving side ----------

        public static bool IsReal(AssetLot lot) => lot != null && lot.ImpostorObject == null && (lot.LotItems.Count > 0 || lot.LoadedItems.Count > 0 || lot.LoadedWalls.Count > 0);

        public static void Remove(ulong lotGuid, int id)
        {
            var item = Find(lotGuid, id);
            if (item != null) { ItemManager.Instance.DisconnectItemKeepingOwner(item); ItemManager.Instance.DestroyItem(item); return; }
            var lot = LotManager.Instance.GetLotByGUID(lotGuid);
            if (lot != null && !IsReal(lot)) lot.Data.Items.RemoveAll(i => i.InstanceID == id);
        }

        public static void Apply(ulong lotGuid, AssetLotDataItem data, ulong prefab = 0)
        {
            var items = ItemManager.Instance;
            var lot = LotManager.Instance.GetLotByGUID(lotGuid);
            var item = Find(lotGuid, data.InstanceID);
            if (item == null && lot != null && !IsReal(lot))
            {
                int at = lot.Data.Items.FindIndex(i => i.InstanceID == data.InstanceID);
                if (at >= 0) lot.Data.Items[at] = data; else lot.Data.Items.Add(data);
                lot.IsSaveDirty = true;
                return;
            }
            var onIt = new List<ItemObjectRoot>();
            if (item != null && (item.CatalogueGUID != data.CatalogueGUID || LooksDifferent(item, data)))
            {
                onIt = item.ItemsOnThis.Where(i => i != null && i != item).ToList();
                items.DestroyItem(item);
                item = null;
            }
            if (item == null)
            {
                if (lot == null) return;   // carried and not tied to any lot we know: it arrives again when put down
                lot.LoadedItems.Remove(data.InstanceID);
                _prefab = prefab;
                try { item = LotManager.Instance.LoadOneItem(lot, data, false, Vector3.zero); }
                finally { _prefab = 0; }
                lot.PlacementItemDatas.Clear();
                lot.AttachementItemDatas.Clear();
                if (item == null) { Plugin.Log.LogWarning("item not created: " + data.CatalogueGUID); return; }
                Place(item, data, lot);
                foreach (var child in onIt) PutOn(child, item);
            }
            else
            {
                if (item.CurrentSkinGUID != data.SkinGUID) item.SetupSkin(data.SkinGUID);   // in place: somebody may be using it
                ApplyStates(item, data);
                if (item.CharacterHoldingGUID != data.PlacedOn.HeldByCharacterGUID || PlacedOnId(item) != data.PlacedOn.InstanceID || item.CharacterHoldingGUID == 0
                    && ((Vector3)item.CubeTransform.LocalPosition - data.Position).sqrMagnitude > 0.0001f || Quaternion.Angle(item.transform.localRotation, data.Rotation) > 1f && item.CharacterHoldingGUID == 0)
                    Place(item, data, lot);
            }
            if (lot != null) Seats(item, data, lot);
        }

        // Which chair goes with which desk: without it nobody can sit down at a computer.
        private static void Seats(ItemObjectRoot item, AssetLotDataItem data, AssetLot lot)
        {
            foreach (var seat in data.ItemChairSlots)
            {
                if (item.ItemChairSlots.TryGetValue(seat.GUID, out var slot) && slot != null) slot.ItemInSlotInstanceID = seat.InstanceID;   // tables of adjustable size make theirs a frame later, from the same data
                if (seat.InstanceID > 0) Seat(item, seat.GUID, Find(lot.GUID, seat.InstanceID));
            }
            if (data.ChairSlotPlacedOnGUID == 0 || item.ItemAttachedTo != null) return;
            foreach (var desk in lot.LotItems)   // the chair came after the desk
                if (desk != null && ChairAt(desk, data.ChairSlotPlacedOnGUID) == item.InstanceID) { Seat(desk, data.ChairSlotPlacedOnGUID, item); return; }
        }

        private static int ChairAt(ItemObjectRoot desk, ulong seat)
        {
            if (desk.ItemChairSlots.TryGetValue(seat, out var slot) && slot != null) return slot.ItemInSlotInstanceID;
            foreach (var made in desk.ChairSlotInstanceIDByRepeaters.Values) if (made.TryGetValue(seat, out int chair)) return chair;
            return -1;
        }

        private static void Seat(ItemObjectRoot desk, ulong seat, ItemObjectRoot chair)
        {
            if (chair == null) return;
            if (chair.ItemAttachedTo != null && chair.ItemAttachedTo != desk) chair.ItemAttachedTo.ItemsAttachedToThis.Remove(chair);
            chair.ChairSlotPlacedOn = seat;
            chair.ItemAttachedTo = desk;
            desk.ItemsAttachedToThis.AddUnique(chair);
        }

        // Used up food and put away phones stay in the world, switched off.
        public static void Show(ulong lotGuid, int id, bool active)
        {
            var item = Find(lotGuid, id);
            if (item != null && item.gameObject.activeSelf != active) item.gameObject.SetActive(active);
        }

        private static int PlacedOnId(ItemObjectRoot i) =>
            i.FloorPlacedOn != null ? i.FloorPlacedOn.InstanceID : i.ItemPlacedOn != null ? i.ItemPlacedOn.InstanceID : i.WallSectionPlacedOn != null ? i.WallSectionPlacedOn.InstanceID : 0;

        private static bool LooksDifferent(ItemObjectRoot item, AssetLotDataItem data) =>
            data.SkinGUID == 0 && item.CurrentSkinGUID != 0 || item.IsFlipped != data.Flipped || item.IsResizable && ((Vector3)item.CubeTransform.Size - data.Size).sqrMagnitude > 0.0001f
            || item.Colors != null && data.Colors != null && !item.Colors.SequenceEqual(data.Colors);

        private static void ApplyStates(ItemObjectRoot item, AssetLotDataItem data)
        {
            item.Timer = data.Timer;
            foreach (var s in data.ItemStates)
                if (!item.StateValues.TryGetValue(s.GUID, out float old) || old != s.Value)
                    ItemManager.Instance.ProcessStateEffectRule(item, new ItemEffects
                    {
                        State = s.GUID, Value = s.Value, StateEffect = item.StateValues.ContainsKey(s.GUID) ? StateRuleEffect.SetValue : StateRuleEffect.AddState,
                    }, false);
            foreach (ulong gone in item.StateValues.Keys.Where(k => data.ItemStates.All(s => s.GUID != k)).ToList())
                ItemManager.Instance.ProcessStateEffectRule(item, new ItemEffects { State = gone, StateEffect = StateRuleEffect.RemoveState }, false);
        }

        private static void Place(ItemObjectRoot item, AssetLotDataItem data, AssetLot lot)
        {
            var items = ItemManager.Instance;
            items.DisconnectItemKeepingOwner(item);
            item.PlacedOnTerrain = false;
            item.transform.localPosition = data.Position;
            item.transform.localRotation = data.Rotation;
            item.CubeTransform.LocalPosition = data.Position;
            item.PlacementSlotPlacedOn = data.PlacementSlotPlacedOnGUID;
            var on = data.PlacedOn;
            switch (on.Type)
            {
                case ColliderType.Terrain:
                    item.PlacedOnTerrain = true;
                    break;
                case ColliderType.Floor:
                case ColliderType.Wall:
                    if (lot == null) break;
                    if (!lot.LoadedPlatforms.ContainsKey(on.InstanceID) && !lot.LoadedWallSections.ContainsKey(on.InstanceID)) LotManager.Instance.LoadLotStructure(lot);
                    if (on.Type == ColliderType.Floor && lot.LoadedPlatforms.TryGetValue(on.InstanceID, out var floor) && floor != null)
                    {
                        item.FloorPlacedOn = floor;
                        floor.ItemsOnThis.AddUnique(item);
                    }
                    else if (on.Type == ColliderType.Wall && lot.LoadedWallSections.TryGetValue(on.InstanceID, out var wall) && wall != null)
                    {
                        item.WallSectionPlacedOn = wall;
                        wall.ItemsOnThis.AddUnique(item);
                        items.ItemOnWallInitialize.AddUnique(item);
                        SegmentManager.Instance.DirtyMeshes.AddUnique(wall.Wall);
                    }
                    break;
                case ColliderType.Object:
                    var under = lot != null ? Find(lot.GUID, on.InstanceID) : null;
                    if (under == null) break;
                    PutOn(item, under);
                    if (item.PlacementSlotPlacedOn != 0 && under.ItemPlacementSlots.TryGetValue(item.PlacementSlotPlacedOn, out var slot)) slot.ItemOnInstanceID = item.InstanceID;
                    break;
                case ColliderType.Character:
                    item.CharacterHoldingGUID = on.HeldByCharacterGUID;
                    item.CharacterHoldingBodyLocatorGUID = on.HeldByCharacterLocatorGUID;
                    items.AddAnimationItem(on.HeldByCharacterGUID, on.HeldByCharacterLocatorGUID, item.CatalogueGUID, item.gameObject, Vector3.zero, Vector3.zero);
                    break;
            }
        }

        private static void PutOn(ItemObjectRoot item, ItemObjectRoot under)
        {
            item.ItemPlacedOn = under;
            under.ItemsOnThis.AddUnique(item);
            ItemManager.Instance.ItemOnItemInitialize.AddUnique(item);   // without its relative position the game fails every frame
        }

        // The game's DisconnectItem also empties the character's hands, which the snapshot already decides.
        private static void DisconnectItemKeepingOwner(this ItemManager items, ItemObjectRoot item)
        {
            var holder = item.CharacterHoldingGUID != 0 ? CharacterManager.Instance.GetCharacterByGUID(item.CharacterHoldingGUID) : null;
            if (item.CharacterHoldingGUID != 0 && holder == null) { items.RemoveAnimationItem(item.CharacterHoldingGUID, item.InstanceID); item.CharacterHoldingGUID = 0; }
            int carried = holder?.Data.CarriedItemInstanceID ?? -1;
            items.DisconnectItem(item);
            if (holder != null) holder.Data.CarriedItemInstanceID = carried;
        }
    }

    [HarmonyPatch(typeof(ItemManager), nameof(ItemManager.DestroyItem))]
    internal static class ItemDestroyed
    {
        private static void Prefix(ItemObjectRoot itemToDestroy)
        {
            if (Session.IsHost && ItemSync.Unloading == 0 && itemToDestroy != null) ItemSync.Forget(itemToDestroy);
        }
    }

    [HarmonyPatch(typeof(LotManager), nameof(LotManager.BulldozeLot))]
    internal static class LotUnloading
    {
        private static void Prefix(bool fromPlayer, out bool __state) { __state = !fromPlayer; if (__state) ItemSync.Unloading++; }
        private static void Finalizer(bool __state) { if (__state) ItemSync.Unloading--; }
    }
}
