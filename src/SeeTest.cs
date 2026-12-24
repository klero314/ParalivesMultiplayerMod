using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Setting;
using UnityEngine;

namespace ParalivesOnline
{
    // -Test see: players see each other all the time, from far, near and after leaving; neighbours around the guest walk instead of sliding.
    public static class SeeTest
    {
        private static void Report(string name, bool ok, string detail = "") => Plugin.Log.LogInfo($"TEST {name} {(ok ? "PASS" : "FAIL")} {detail}");
        private static AssetCharacter Get(ulong c) => CharacterManager.Instance.GetCharacterByGUID(c);
        private static Player Player => PlayerManager.Instance.HybridPlayer1.Player;
        private static AssetCharacter Adult(ulong household) => HouseholdManager.Instance.GetHouseholdByGUID(household).Data.Characters.Select(Get).OrderByDescending(c => c.Data.Age).First();

        private const float Afar = 45;

        private static IEnumerator Watch(string name, AssetCharacter who, float seconds, AssetCharacter lookAt = null)
        {
            Player.CameraCurrentCharacterFollowTarget = (lookAt ?? who).GUID;
            yield return new WaitForSecondsRealtime(4);
            int seen = 0, all = 0;
            var why = new Dictionary<string, int>();
            for (float end = Time.realtimeSinceStartup + seconds; Time.realtimeSinceStartup < end; all++)
            {
                string not = Presence.NotDrawn(who);
                if (not == null) seen++; else why[not] = why.TryGetValue(not, out int n) ? n + 1 : 1;
                yield return new WaitForSecondsRealtime(0.25f);
            }
            Report(name, seen == all, $"{who.Data.FullName} at {((lookAt ?? who).Data.Position - who.Data.Position).magnitude:F0} m seen {seen}/{all} {string.Join("; ", why.Select(w => w.Key + " x" + w.Value))}");
        }

        public static IEnumerator Host()
        {
            while (!Session.Instance.Peers.Any(p => p.Ready)) yield return null;
            var me = Adult(HouseholdManager.Instance.CurrentHouseholdGUID);
            var guest = Adult(Session.Instance.Peers.First(p => p.Ready).Household);
            foreach (var c in new[] { me, guest }) c.Data.Occupations.Clear();   // nobody leaves for work
            var stroll = Session.Instance.StartCoroutine(Stroll(me));
            yield return new WaitForSecondsRealtime(15);
            yield return Watch("see-host-sees-guest", guest, 30);
            Player.CameraCurrentCharacterFollowTarget = me.GUID;
            yield return new WaitForSecondsRealtime(35);
            // visits a house that is only an outer shell on the guest's side
            Session.Instance.StopCoroutine(stroll);
            foreach (var i in me.Data.CurrentInteractionsInQueue.ToList()) InteractionManager.Instance.CancelInteractionFromQueue(me.GUID, i.GUID, i.InteractionSettingGUID, false);
            for (float end = Time.realtimeSinceStartup + 75; Time.realtimeSinceStartup < end;)
            {
                if (((me.Data.Position - guest.Data.Position).magnitude - Afar) is < -5 or > 5) { me.Data.Position = guest.Data.Position + new Vector3(Afar, 0, 0); PathfindingManager.Instance.Unstuck(me); }
                yield return new WaitForSecondsRealtime(1);
            }
            var from = me.Data.Position;
            var owned = Session.Instance.PlayersLots.ToList();
            var visit = LotManager.Instance.Lots.Where(l => l.ImpostorObject != null && !owned.Contains(l.GUID)).Select(l => ZoneManager.Instance.GetLotPerimeterZoneObjectByGUID(l.GUID))
                .Where(z => z != null).OrderBy(z => (z.RandomPositionInZone() - from).magnitude).First(z => (z.RandomPositionInZone() - from).magnitude > 40);
            foreach (var i in me.Data.CurrentInteractionsInQueue.ToList()) InteractionManager.Instance.CancelInteractionFromQueue(me.GUID, i.GUID, i.InteractionSettingGUID, false);
            me.Data.Position = visit.RandomPositionInZone();
            PathfindingManager.Instance.Unstuck(me);
            Plugin.Log.LogInfo($"host visits lot {visit.RealLotGUID} at {me.Data.Position}");
            Plugin.Log.LogInfo("HOST DONE");
        }

        private static IEnumerator Stroll(AssetCharacter me)
        {
            CharacterManager.Instance.SelectCharacter(me.GUID, 0);
            var all = Settings.Get<Interactions>();
            var floor = new List<ulong>();
            all.GetAllChildrenInteractionsOfGroup(floor, all.FloorInteractions);
            ulong go = floor.Find(g => all.GetInteractionByGUID(g)?.DisplayName == "GoHere");
            var home = me.Data.Position;
            for (int i = 0; Session.Active; i++)
            {
                var to = home + Quaternion.Euler(0, i * 100, 0) * new Vector3(0, 0, 4 + i % 3 * 5);
                InteractionManager.Instance.AddToInteractionQueueOfSelectedCharactersFromPlayerInput(0, go, new InteractionTarget { WorldPosition = to, ItemInstanceID = -1, InventoryItemInstanceID = -1 }, LotManager.Instance.GetLotFromPosition(to));
                yield return new WaitForSecondsRealtime(9);
            }
        }

        public static IEnumerator Client()
        {
            var session = Session.Instance;
            var host = Adult(session.PlayerHouseholds.First(h => h != session.MyHousehold));
            var mine = Adult(session.MyHousehold);
            yield return Watch("see-guest-sees-host", host, 40);
            yield return Watch("see-own", mine, 5);
            yield return Watch("see-host-again", host, 10);

            for (int i = 0; i < 60 && Mathf.Abs((host.Data.Position - mine.Data.Position).magnitude - Afar) > 8; i++) yield return new WaitForSecondsRealtime(1);
            yield return Watch("see-host-from-afar", host, 15, mine);
            var before = host.Data.Position;
            for (int i = 0; i < 90 && (host.Data.Position - before).magnitude < 30; i++) { before = i % 5 == 0 ? host.Data.Position : before; yield return new WaitForSecondsRealtime(1); }
            yield return Watch("see-host-in-another-house", host, 20);

            // the neighbours: go from one that walks to the next, far from the host's house
            int walking = 0, sliding = 0, shown = 0;
            var examples = new HashSet<string>();
            var since = new Dictionary<ulong, float>();
            float longest = 0;
            float until = Time.realtimeSinceStartup + 90;
            for (int stop = 0; stop < 5 && Time.realtimeSinceStartup < until;)
            {
                var passer = session.Replicas.Where(r => r.Value.Speed > 0.4f && (r.Value.Position - host.Data.Position).magnitude > 60).Select(r => Get(r.Key))
                    .FirstOrDefault(c => c != null && !c.IsDummy && !Presence.IsPlayers(c.GUID) && c.Data.CurrentRabbitHole == 0);
                if (passer == null) { yield return new WaitForSecondsRealtime(3); continue; }
                stop++;
                Player.CameraCurrentCharacterFollowTarget = passer.GUID;
                yield return new WaitForSecondsRealtime(6);
                for (int i = 0; i < 24; i++)
                {
                    foreach (var (guid, r) in session.Replicas)
                    {
                        var c = Get(guid);
                        if (c == null || !c.IsVisualLoaded || Presence.IsPlayers(guid) || Presence.NotDrawn(c) != null) continue;
                        shown++;
                        if (r.Slides) 
                        {
                            sliding++;
                            if (!since.ContainsKey(guid)) since[guid] = Time.realtimeSinceStartup;
                            longest = Mathf.Max(longest, Time.realtimeSinceStartup - since[guid]);
                            examples.Add($"{c.Data.FullName} {r.Speed:F1} m/s {r.Describe()}");
                        }
                        else { since.Remove(guid); if (r.Speed > 0.4f) walking++; }
                    }
                    yield return new WaitForSecondsRealtime(0.25f);
                }
            }
            Report("see-neighbours-walk", walking > 20 && longest < 1.5f, $"shown {shown}, walking {walking}, sliding {sliding}, longest {longest:F1} s: {string.Join(" | ", examples.Take(12))}");
            Plugin.Log.LogInfo("TESTS DONE");
        }
    }
}
