using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ParalivesOnline
{
    public enum Kind : byte { Character, Visual, Household, World, Lot }

    // Mirrors the game's serializable data. Host to client: any field that changed.
    // Client to host: only fields a player can change through the UI, for their own household.
    public static class DataSync
    {
        // Lots carry thousands of items, which travel on their own (ItemSync), so only these fields are looked at.
        [Serializable]
        private class LotFields
        {
            public List<AssetBillData> Bills;
            public List<MailboxLetterData> MailboxLetters;
            public List<MasterStateData> MasterStates;
            public double TimePurchased;
        }

        private static readonly Dictionary<Kind, HashSet<string>> HostOnly = new Dictionary<Kind, HashSet<string>>
        {
            // Sent at 10 Hz in the snapshot, local to each machine, or bookkeeping that changes every frame.
            [Kind.Character] = new HashSet<string>
            {
                "Position", "Rotation", "CurrentInteractionsInQueue", "CurrentPosture", "CurrentRabbitHole", "TownAutonomyDestinationState", "CurrentTownAutonomyTargetLot",
                "CarryingCharacterGUID", "CarriedByCharacterGUID", "CarriedState", "CarriedItemInstanceID", "ItemCarryingState", "CarriedLocatorStateStartTime", "RestrictedOnItem",
                "AnimationContainerNotTiedToAnAction", "AnimationContainerEmotion", "AnimationContainerCarryingItem", "FrameSinceNoAnimationPlayingOnCharacter",
                "SerializedSelectedByPlayerAtIndexDoNotUseForGameplay", "IsNearCamera", "IdleAutonomyCooldown", "TimeLastTriedAutonomy", "LastUpdatedTownAutonomy",
            },
            [Kind.Visual] = new HashSet<string>(),
            [Kind.Household] = new HashSet<string>(),
            [Kind.World] = new HashSet<string>
            {
                "TotalMinutes", "LastTotalMinutes", "LatestInstanceID", "CurrentTownGUID", "CurrentHouseholdGUID", "VisitedLots", "SpecialLotSpawned", "DayOfLastStoryCardGiven",
                "IndexOfDayOnWhichLettersWereLastGenerated", "PlayerCameraPos", "PlayerCameraDistance", "PlayerCameraRotation", "PlayerCameraXAngleRatio", "PlayerCurrentSelectedFloorLayer",
            },
            [Kind.Lot] = new HashSet<string>(),
        };

        // shortcut: a client is trusted with these for its own household (co-op with friends), validate each one before opening public servers
        private static readonly Dictionary<Kind, HashSet<string>> FromClient = new Dictionary<Kind, HashSet<string>>
        {
            [Kind.Character] = new HashSet<string>
            {
                "FirstName", "MiddleName", "LastName", "NickName", "HasNickName", "HasFirstName", "HasMiddleName", "HasLastName", "InvertFirstAndLastName", "Gender", "VoiceActor",
                "Personality", "PersonalityLevel", "LifestagePersonalityUnlocksAvailable", "Skills", "Occupations", "OccupationExpertises", "OccupationIndexToGoTo", "MailboxLetters",
                "AssignedItemSlots", "FiltersToRemember", "Wants", "OfferedWants", "AbilityCardDailyUse", "Secrets", "GoalsSaveData", "TrackedGoal", "KnownSkins",
            },
            [Kind.Visual] = null,      // the creator may change anything
            [Kind.Household] = new HashSet<string> { "Money", "Collectibles", "Biography", "HouseholdName", "Inventory", "StoryCards", "StoryCardsReady", "BoughtLotOnce", "WasPlayedOnce", "WasSavedOnce" },
            [Kind.World] = new HashSet<string>
            {
                "MuseumDonationData", "MuseumRewardsClaimed", "CommunityCenterDonations", "CommunityCenterRewardsClaimed", "TakenRequests", "CalendarEvents", "MailboxQueue", "KnownInformationOnCharacters",
            },
            [Kind.Lot] = new HashSet<string> { "Bills", "MailboxLetters" },
        };

        public static int Edits;   // client: how many local changes were sent, for the tests

        public static bool Travels(Kind kind, string field) => !HostOnly[kind].Contains(field) && field != "MemoryLogSaveData";

        private static object Target(Kind kind, ulong guid)
        {
            switch (kind)
            {
                case Kind.Character: return CharacterManager.Instance.GetCharacterByGUID(guid)?.Data;
                case Kind.Visual: return CharacterManager.Instance.GetCharacterByGUID(guid)?.Visual?.Data;
                case Kind.Household: return HouseholdManager.Instance.GetHouseholdByGUID(guid)?.Data;
                case Kind.World: return SavedGameManager.Instance.CurrentSavedGame.Data;
                default: return LotManager.Instance.GetLotByGUID(guid)?.Data;
            }
        }

        private static readonly List<AssetCharacterDataInteraction> NoQueue = new List<AssetCharacterDataInteraction>();
        private static readonly List<AssetCharacterMemoryLogSaveData> NoMemories = new List<AssetCharacterMemoryLogSaveData>();

        // The memory log is most of a character, so it is left out (empty) unless asked for.
        public static Dictionary<string, string> Read(Kind kind, ulong guid, Dictionary<string, string> known = null, bool memories = false)
        {
            object target = Target(kind, guid);
            if (target == null) return null;
            if (target is AssetLotData lot)
                target = new LotFields { Bills = lot.Bills, MailboxLetters = lot.MailboxLetters, MasterStates = lot.MasterStates, TimePurchased = lot.TimePurchased };
            if (!(target is AssetCharacterData c)) return Fields.Split(JsonUtility.ToJson(target), known);
            var (queue, log) = (c.CurrentInteractionsInQueue, c.MemoryLogSaveData);
            c.CurrentInteractionsInQueue = NoQueue;   // travels in the snapshot
            if (!memories) c.MemoryLogSaveData = NoMemories;
            try { return Fields.Split(JsonUtility.ToJson(c), known); }
            finally { c.CurrentInteractionsInQueue = queue; c.MemoryLogSaveData = log; }
        }

        // ---------- host ----------

        private static int _next;
        private static float _nextHousehold, _nextOther;
        private static readonly Queue<(Kind, ulong)> Turn = new Queue<(Kind, ulong)>();   // one per frame, so no frame is long
        private static readonly Dictionary<(Kind, ulong), Dictionary<string, string>> LastRead = new Dictionary<(Kind, ulong), Dictionary<string, string>>();

        public static void HostTick(List<Peer> peers)
        {
            if (Turn.Count == 0 && Time.unscaledTime >= _nextHousehold)
            {
                _nextHousehold = Time.unscaledTime + 0.5f;
                foreach (ulong household in Session.Instance.PlayerHouseholds.ToList())
                {
                    var asset = HouseholdManager.Instance.GetHouseholdByGUID(household);
                    if (asset == null) continue;
                    Turn.Enqueue((Kind.Household, asset.GUID));
                    foreach (ulong c in asset.Data.Characters) Turn.Enqueue((Kind.Character, c));
                    foreach (ulong lot in asset.Data.OwnedLots) Turn.Enqueue((Kind.Lot, lot));
                }
                Turn.Enqueue((Kind.World, 0));
            }
            if (Turn.Count > 0) { var (kind, guid) = Turn.Dequeue(); Publish(peers, kind, guid, false); }
            if (Time.unscaledTime >= _nextOther)
            {
                _nextOther = Time.unscaledTime + 0.1f;
                var characters = CharacterManager.Instance.Characters;
                var households = HouseholdManager.Instance.AllHouseholds;
                _next = (_next + 1) % (characters.Count * 2 + households.Count);
                if (_next < characters.Count) { if (!characters[_next].IsDummy) Publish(peers, Kind.Character, characters[_next].GUID, true); }
                else if (_next < characters.Count * 2) { if (!characters[_next - characters.Count].IsDummy) Publish(peers, Kind.Visual, characters[_next - characters.Count].GUID, true); }
                else Publish(peers, Kind.Household, households[_next - characters.Count * 2].GUID, true);
            }
        }

        // The memory log is large and grows every frame, so it only goes out with the slow round (complete = true).
        public static void Publish(IEnumerable<Peer> peers, Kind kind, ulong guid, bool complete)
        {
            LastRead.TryGetValue((kind, guid), out var known);
            complete &= kind == Kind.Character && peers.Any(p => Session.Owns(p, guid));
            var now = Read(kind, guid, known, complete);
            if (now == null) return;
            LastRead[(kind, guid)] = now;
            // The game strikes unknown characters off its family for good, so a newborn has to get there before the list that names it.
            var members = kind == Kind.Household ? HouseholdManager.Instance.GetHouseholdByGUID(guid).Data.Characters.Where(c => CharacterManager.Instance.GetCharacterByGUID(c) != null).ToList() : null;
            foreach (var peer in peers)
            {
                if (!peer.Ready || peer.Backlog > 20) continue;
                if (members?.All(peer.Known.Contains) == false) continue;
                if (!peer.SentData.TryGetValue((kind, guid), out var sent)) peer.SentData[(kind, guid)] = sent = new Dictionary<string, string>();
                bool mine = kind != Kind.Character || Session.Owns(peer, guid);
                var changed = now.Where(f => !HostOnly[kind].Contains(f.Key) && (f.Key != "MemoryLogSaveData" || complete && mine)
                                             && (!sent.TryGetValue(f.Key, out string old) || old != f.Value)).ToList();
                if (changed.Count == 0) continue;
                foreach (var f in changed) sent[f.Key] = f.Value;
                peer.Send(Msg.Data, w => { w.Write((byte)kind); w.Write(guid); w.WriteText(Fields.Join(changed)); });
            }
        }

        public static void ApplyFromClient(Peer peer, BinaryReader r)
        {
            var kind = (Kind)r.ReadByte();
            ulong guid = r.ReadUInt64();
            int money = r.ReadInt32();
            var fields = Fields.Split(r.ReadText());
            bool allowed;
            switch (kind)
            {
                case Kind.Character: case Kind.Visual: allowed = Session.Owns(peer, guid); break;
                case Kind.Household: allowed = guid == peer.Household; break;
                case Kind.Lot: allowed = HouseholdManager.Instance.GetHouseholdByGUID(peer.Household)?.Data.OwnedLots.Contains(guid) == true; break;
                default: allowed = kind == Kind.World; break;
            }
            allowed &= FromClient[kind] == null || fields.Keys.All(FromClient[kind].Contains);
            object target = Target(kind, guid);
            if (!allowed || target == null) { Plugin.Log.LogWarning($"edit rejected: {kind} {guid} {string.Join(",", fields.Keys)}"); return; }
            if (kind == Kind.Household) { ((AssetHouseholdData)target).Money += money; fields.Remove("Money"); }
            Overwrite(kind, guid, target, fields);
        }

        // ---------- client ----------

        private static readonly Dictionary<(Kind, ulong), Dictionary<string, string>> Base = new Dictionary<(Kind, ulong), Dictionary<string, string>>();
        private static float _nextEdit;

        public static void Reset() { Base.Clear(); Unread.Clear(); Edits = 0; _styled = false; }

        private static IEnumerable<(Kind, ulong)> Mine()
        {
            var household = HouseholdManager.Instance.GetHouseholdByGUID(Session.Instance.MyHousehold);
            if (household == null) yield break;
            yield return (Kind.World, 0);
            yield return (Kind.Household, household.GUID);
            foreach (ulong c in household.Data.Characters) { yield return (Kind.Character, c); yield return (Kind.Visual, c); }
            foreach (ulong lot in household.Data.OwnedLots) yield return (Kind.Lot, lot);
        }

        private static readonly Queue<(Kind, ulong)> Unread = new Queue<(Kind, ulong)>();   // one per frame, so no frame is long

        public static void ClientTick()
        {
            LookForStyling();
            if (Unread.Count == 0)
            {
                if (Time.unscaledTime < _nextEdit) return;
                _nextEdit = Time.unscaledTime + 0.5f;
                foreach (var mine in Mine()) Unread.Enqueue(mine);
            }
            if (Unread.Count == 0) return;
            var (kind, guid) = Unread.Dequeue();
            SendEdits(kind, guid);
            if (Unread.Count == 0) _styled &= Styling;
        }

        private static bool Styling => PlayerManager.Instance.Players[0].State == GameStates.CharacterCreator || UI.Get<UICharacterOutfits>(0).IsVisible;
        private static void LookForStyling()
        {
            if (!Styling || _styled) return;
            _styled = true;
            Unread.Clear();   // a round that began before would forget it
        }

        // The client simulates nothing, so a difference with the last known host value was made by the player.
        public static void SendEdits()
        {
            LookForStyling();
            foreach (var (kind, guid) in Mine().ToList()) SendEdits(kind, guid);
            Unread.Clear();
            _styled &= Styling;
        }

        // Looks are only sent if the player had a window open to change them. The game also fills them in by itself (a baby's clothes, genetics)
        // whenever they are refreshed, on both machines, and each would answer the other for ever.
        private static bool _styled;

        private static void SendEdits(Kind kind, ulong guid)
        {
            if (kind == Kind.Visual && PlayerManager.Instance.Players[0].State == GameStates.CharacterCreator) return;   // sent once, on leaving
            var now = Editable(kind, guid);
            if (now == null) return;
            if (Base.TryGetValue((kind, guid), out var before) && (kind != Kind.Visual || _styled))
            {
                var changed = now.Where(f => !before.TryGetValue(f.Key, out string old) || old != f.Value).ToList();
                if (changed.Count > 0)
                {
                    int money = kind == Kind.Household && before.TryGetValue("Money", out string m) ? int.Parse(now["Money"]) - int.Parse(m) : 0;
                    Edits++;
                    Plugin.Log.LogInfo($"edit {kind} {guid}: {string.Join(",", changed.Select(f => f.Key))}");
                    Session.Instance.Server.Send(Msg.Edit, w => { w.Write((byte)kind); w.Write(guid); w.Write(money); w.WriteText(Fields.Join(changed)); });
                }
            }
            Base[(kind, guid)] = now;
        }

        private static Dictionary<string, string> Editable(Kind kind, ulong guid)
        {
            Base.TryGetValue((kind, guid), out var known);
            var now = Read(kind, guid, known);
            if (kind == Kind.Visual) { now?.Remove("CharacterHeight"); now?.Remove("HasComputedCharacterHeightOnce"); }   // each side measures its own model
            return now == null || FromClient[kind] == null ? now : now.Where(f => FromClient[kind].Contains(f.Key)).ToDictionary(f => f.Key, f => f.Value);
        }

        // Accept the current local values as already known by the host.
        public static void Rebase() { foreach (var (kind, guid) in Mine().ToList()) { var now = Editable(kind, guid); if (now != null) Base[(kind, guid)] = now; } }

        public static void ApplyFromHost(BinaryReader r)
        {
            var kind = (Kind)r.ReadByte();
            ulong guid = r.ReadUInt64();
            var fields = Fields.Split(r.ReadText());
            object target = Target(kind, guid);
            if (target == null) return;
            bool mine = Mine().Contains((kind, guid)) && (FromClient[kind] == null || fields.Keys.Any(FromClient[kind].Contains));   // needs and the like: nothing of the player's to look after
            if (kind == Kind.Visual && mine && PlayerManager.Instance.Players[0].State == GameStates.CharacterCreator) return;
            if (kind == Kind.Visual)
            {
                // Rebuilding a character stops the picture for about 0.2 s, and the first round describes everybody, changed or not.
                var now = Read(kind, guid);
                foreach (string same in fields.Keys.Where(f => now.TryGetValue(f, out string value) && value == fields[f]).ToList()) fields.Remove(same);
                if (fields.Keys.All(f => f == "CharacterHeight" || f == "HasComputedCharacterHeightOnce"))   // measured from the model, does not change it
                {
                    JsonUtility.FromJsonOverwrite(Fields.Join(fields), target);
                    return;
                }
            }
            if (kind == Kind.Visual && CharacterManager.Instance.GetCharacterByGUID(guid).IsVisualLoaded) BetaReport.Did("redraw " + guid + " " + string.Join(" ", fields.Keys));
            if (mine) SendEdits(kind, guid);   // before the local change is overwritten
            Overwrite(kind, guid, target, fields);
            if (mine) Base[(kind, guid)] = Editable(kind, guid);
        }

        // The windows hold on to the conversation they show, with the cards on offer: update that object instead of replacing it.
        private static void KeepGroups(List<SocialGroup> old, List<SocialGroup> now)
        {
            for (int i = 0; i < now.Count; i++)
            {
                var same = old.Find(g => g.GUID == now[i].GUID);
                if (same == null) continue;
                JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(now[i]), same);
                now[i] = same;
            }
        }

        private static void Overwrite(Kind kind, ulong guid, object target, Dictionary<string, string> fields)
        {
            var groups = (target as AssetSavedGameData)?.SocialGroupData.SocialGroups.ToList();
            JsonUtility.FromJsonOverwrite(Fields.Join(fields), target);
            if (groups != null && fields.ContainsKey("SocialGroupData")) KeepGroups(groups, ((AssetSavedGameData)target).SocialGroupData.SocialGroups);
            var asset = kind == Kind.World ? SavedGameManager.Instance.CurrentSavedGame : AssetManager.Instance.GetAsset(guid);
            if (asset != null) asset.IsSaveDirty = true;
            if (target is AssetHouseholdData household && fields.ContainsKey("Inventory")) household.IsInventoryDirty = true;
            if (target is AssetCharacterVisualData visual)
            {
                visual.CurrentCharacterModel = null;   // pointed into the list that was just replaced
                visual.IsTextureDirty = visual.IsAutoEquipedDirty = visual.IsMeshCompositionDirty = visual.IsStandaloneItemsDirty = visual.AreBoneDeformationsDirty = true;
                CharacterManager.Instance.GetCharacterByGUID(guid).Visual.IsSaveDirty = true;
            }
        }
    }
}
