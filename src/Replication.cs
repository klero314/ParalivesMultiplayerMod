using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Setting;
using UnityEngine;

namespace ParalivesOnline
{
    [Serializable]
    public class QueueWire
    {
        public List<AssetCharacterDataInteraction> Queue = new List<AssetCharacterDataInteraction>();
        public List<ulong> Leaf = new List<ulong>();   // animation clip unit playing now, per interaction
        public ulong Carrying, CarriedBy;
        public int CarriedState, CarriedItem, Bed;   // the bed whose covers are over this character
        public ItemIDAndSlotOption RestrictedOnItem;
    }

    public static class CharacterState
    {
        public static int BedOf(ulong character) => BedDeformationManager.Instance.BedDeformationCharacters.Keys
            .FirstOrDefault(b => b != null && b.OccupiedItemSlotData.Any(s => s.CharacterGUID == character && s.State is not (BedDeformationSlotState.AnimateCharacterGetOutOpening or BedDeformationSlotState.GetOutDelayClose or BedDeformationSlotState.AnimateCharacterGetOutClosing)))
            ?.GetComponent<ItemObjectRoot>().InstanceID ?? 0;

        public static string SerializeQueue(AssetCharacter c)
        {
            var d = c.Data;
            var wire = new QueueWire
            {
                Queue = d.CurrentInteractionsInQueue, Carrying = d.CarryingCharacterGUID, CarriedBy = d.CarriedByCharacterGUID,
                CarriedState = (int)d.CarriedState, CarriedItem = d.CarriedItemInstanceID, RestrictedOnItem = d.RestrictedOnItem, Bed = BedOf(c.GUID),
            };
            foreach (var i in d.CurrentInteractionsInQueue)
            {
                var a = i.AnimationContainerPlayingData;
                wire.Leaf.Add(a == null || a.CompletedTheAnimationContainer ? 0 : a.CurrentlyPlayingAnimation?.GUID ?? 0);
            }
            return JsonUtility.ToJson(wire);
        }

        public static void WriteTransform(BinaryWriter w, AssetCharacterData d)
        {
            w.Write(d.Position.x); w.Write(d.Position.y); w.Write(d.Position.z);
            w.Write(d.Rotation.x); w.Write(d.Rotation.y); w.Write(d.Rotation.z); w.Write(d.Rotation.w);
            w.Write(d.CurrentPosture);
            w.Write(d.CurrentRabbitHole);
            w.Write((int)d.TownAutonomyDestinationState);
            w.Write(d.CurrentTownAutonomyTargetLot);
        }
    }

    // Client-side copy of one character.
    public class Replica
    {
        private Vector3 _position;
        private Quaternion _rotation = Quaternion.identity;
        private bool _placed;
        private float _readAt, _ended;

        public bool Loaded { get; private set; }   // the host has a model for it, so it really walks
        public Vector3 Position => _position;
        public float Speed { get; private set; }
        private QueueWire _wire;
        private string _waiting;   // the host sends the queue only when it changes: keep it until a newborn arrives

        public void Read(BinaryReader r, AssetCharacter character)
        {
            var before = _position;
            _position = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            float step = (_position - before).magnitude, time = Mathf.Max(0.02f, Time.unscaledTime - _readAt);
            Speed = step > 5f ? 0 : Mathf.Lerp(Speed, step / time, 0.3f);
            _readAt = Time.unscaledTime;
            _rotation = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            ulong posture = r.ReadUInt64();
            ulong rabbitHole = r.ReadUInt64();
            var destination = (TownAutonomyDestinationState)r.ReadInt32();
            ulong targetLot = r.ReadUInt64();
            Loaded = r.ReadBoolean();
            string queue = r.ReadBoolean() ? r.ReadString() : null;
            if (character == null) { _waiting = queue ?? _waiting; return; }   // born after we joined
            queue ??= _waiting;
            _waiting = null;

            var d = character.Data;
            d.CurrentPosture = posture;
            d.CurrentRabbitHole = rabbitHole;
            d.TownAutonomyDestinationState = destination;
            d.CurrentTownAutonomyTargetLot = targetLot;
            if (queue != null) {
                ApplyQueue(d, _wire = JsonUtility.FromJson<QueueWire>(queue));
                Cover(character.GUID, _wire);
            }
        }

        // Moves without playing any animation.
        public bool Slides => Speed > 0.4f && _wire != null && _wire.CarriedBy == 0 && _wire.Leaf.All(l => l == 0);

        public string Describe() => $"loaded {Loaded} " + (_wire == null ? "no queue" : string.Join(",", _wire.Queue.Select((q, i) => $"{Settings.Get<Interactions>().GetInteractionByGUID(q.InteractionSettingGUID)?.DisplayName} {q.State} leaf {_wire.Leaf[i] != 0} walking {q.IsLocomotionRunning}")));

        // What is drawn here that is not what the host sent. Null if nothing.
        public string Wrong(AssetCharacter c)
        {
            var d = c.Data;
            if (Loaded && Presence.IsPlayers(c.GUID) && Presence.NotDrawn(c) is string why) return "player not seen: " + why;
            if (!c.IsVisualLoaded) return null;
            if (Slides) return "slides without animation";
            float off = (d.Position - _position).magnitude;
            if (off > 1.5f) return $"{off:F0} m away";
            if (_wire == null) return null;
            for (int i = 0; i < _wire.Queue.Count; i++)
            {
                if (_wire.Leaf[i] == 0 || _wire.Queue[i].State != AssetCharacterDataInteractionState.Running) continue;
                var mine = d.CurrentInteractionsInQueue.Find(x => x.GUID == _wire.Queue[i].GUID);
                ulong clip = mine?.AnimationContainerPlayingData?.HierarchyCursorLeaf() ?? 0;
                if (clip != _wire.Leaf[i]) return $"clip {clip} instead of {_wire.Leaf[i]} in interaction {_wire.Queue[i].InteractionSettingGUID}";
            }
            return null;
        }

        private static void ApplyQueue(AssetCharacterData d, QueueWire wire)
        {
            var old = d.CurrentInteractionsInQueue;
            for (int i = 0; i < wire.Queue.Count; i++)
            {
                var now = wire.Queue[i];
                var before = old.Find(x => x.GUID == now.GUID);
                now.Item = now.ItemInstanceID == -1 ? null : ItemManager.Instance.GetItemByInstanceID(now.ItemInstanceID);
                var container = before?.AnimationContainerPlayingData;
                ulong leaf = wire.Leaf[i];
                if (leaf == 0) container = null;
                else if (container == null || container.HierarchyCursorLeaf() != leaf)
                    container = Playing(now.AnimationContainerPlayingData.RootAnimationUnitGUID, leaf);
                now.AnimationContainerPlayingData = container;
            }
            d.CurrentInteractionsInQueue = wire.Queue;
            ApplyCarrying(d, wire);
            d.CarriedItemInstanceID = wire.CarriedItem;
            d.RestrictedOnItem = wire.RestrictedOnItem;
        }

        // The covers follow an action, which only the host runs.
        private static void Cover(ulong character, QueueWire wire)
        {
            int bed = CharacterState.BedOf(character);
            if (bed == wire.Bed) return;
            if (bed != 0) BedDeformationManager.Instance.StartAnimateRemoveCharacterInBedDeformation(character, bed);
            var used = wire.Queue.Select(q => q.UsedItem).FirstOrDefault(u => u.IsSome(out var place) && place.ItemInstanceID == wire.Bed);
            if (wire.Bed != 0) BedDeformationManager.Instance.StartCharacterGetInBedDeformation(character, used);
        }

        // Pointing the cursor at the clip skips the random and conditional choices the host already made.
        private static AnimationContainerPlayingData Playing(ulong root, ulong leaf) => new AnimationContainerPlayingData(root)
        {
            HierarchyCursor = new List<AnimationContainerHierarchyCursor> { new AnimationContainerHierarchyCursor { AnimationUnitGUID = leaf } },
            LastPlayingAnimationGUID = leaf,
        };

        // A clip that ended here while the host still plays it: either the next one is on its way, or the host repeats it (sleeping), which sends nothing.
        // Without this the character stood up next to the bed.
        private void KeepPlaying(AssetCharacterData d)
        {
            if (_wire == null) return;
            bool ended = false;
            for (int i = 0; i < _wire.Queue.Count; i++)
            {
                var q = _wire.Queue[i];
                if (_wire.Leaf[i] == 0 || q.State != AssetCharacterDataInteractionState.Running || q.AnimationContainerPlayingData?.CompletedTheAnimationContainer != true) continue;
                ended = true;
                d.FrameSinceNoAnimationPlayingOnCharacter = 0;   // holds the last pose
                if (_ended > 0.4f) q.AnimationContainerPlayingData = Playing(q.AnimationContainerPlayingData.RootAnimationUnitGUID, _wire.Leaf[i]);
            }
            _ended = ended && _ended <= 0.4f ? _ended + Time.unscaledDeltaTime : 0;
        }

        private static void ApplyCarrying(AssetCharacterData d, QueueWire wire)
        {
            d.CarryingCharacterGUID = wire.Carrying;
            d.CarriedByCharacterGUID = wire.CarriedBy;
            d.CarriedState = (CharacterCarriedStates)wire.CarriedState;
        }

        public void Smooth(AssetCharacter character)
        {
            if (character == null) return;
            var d = character.Data;
            // The game drops anybody whose model is not loaded yet, such as a baby that has just arrived.
            if (_wire != null && (d.CarryingCharacterGUID != _wire.Carrying || d.CarriedByCharacterGUID != _wire.CarriedBy)) ApplyCarrying(d, _wire);
            KeepPlaying(d);
            bool jump = !_placed || (d.Position - _position).sqrMagnitude > 9f;
            float t = jump ? 1f : 1f - Mathf.Exp(-12f * Time.unscaledDeltaTime);
            d.Position = Vector3.Lerp(d.Position, _position, t);
            d.Rotation = Quaternion.Slerp(d.Rotation, _rotation, t);
            _placed = true;
        }
    }

    internal static class ContainerExtensions
    {
        public static ulong HierarchyCursorLeaf(this AnimationContainerPlayingData c) => c.CurrentlyPlayingAnimation?.GUID ?? c.LastPlayingAnimationGUID;
    }
}
