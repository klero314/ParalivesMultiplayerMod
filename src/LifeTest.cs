using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Setting;
using UnityEngine;

namespace ParalivesOnline
{
    // -Test life: what two players reported on 2026-12-25. A guest looks for a job, uses the phone, paints the house and sleeps.
    public static class LifeTest
    {
        private const ulong FindJob = 9128460330322809756, SocialMedia = 7307730583677487991, Sleep = 6859644280730418815, PhoneSkin = 7541417903208733682;

        private static void Report(string name, bool ok, string detail = "") => Plugin.Log.LogInfo($"TEST {name} {(ok ? "PASS" : "FAIL")} {detail}");
        private static AssetCharacter Get(ulong c) => CharacterManager.Instance.GetCharacterByGUID(c);
        private static Player Player => PlayerManager.Instance.HybridPlayer1.Player;
        private static AssetCharacter Adult(ulong household) => HouseholdManager.Instance.GetHouseholdByGUID(household).Data.Characters.Select(Get).OrderByDescending(c => c.Data.Age).First();

        private static void Order(AssetCharacter me, ulong act, ItemObjectRoot item = null, ulong skin = 0)
        {
            CharacterManager.Instance.SelectCharacter(me.GUID, 0);
            foreach (var q in me.Data.CurrentInteractionsInQueue.ToList()) InteractionManager.Instance.CancelInteractionFromQueue(me.GUID, q.GUID, q.InteractionSettingGUID, false);
            InteractionManager.Instance.AddToInteractionQueueOfSelectedCharactersFromPlayerInput(0, act,
                new InteractionTarget { WorldPosition = item != null ? item.transform.position : me.Data.Position, ItemInstanceID = item != null ? item.InstanceID : -1, InventoryItemInstanceID = -1 },
                item != null ? item.LotPlacedOnGUID : LotManager.Instance.GetLotFromPosition(me.Data.Position), skinGUID: skin);
        }

        private static bool Doing(AssetCharacter c, ulong act) => c.Data.CurrentInteractionsInQueue.Any(q => q.InteractionSettingGUID == act && q.State == AssetCharacterDataInteractionState.Running);

        private static IEnumerator Phone(string name, AssetCharacter me)
        {
            Player.CameraCurrentCharacterFollowTarget = me.GUID;
            Order(me, SocialMedia);
            int held = 0, seen = 0;
            string last = "", distances = $"lod bias {QualitySettings.lodBias}";
            for (int i = 0; i < 120 && held < 40; i++)
            {
                yield return new WaitForSecondsRealtime(0.25f);
                if (!Doing(me, SocialMedia)) continue;
                var clip = me.Data.CurrentInteractionsInQueue.Find(q => q.InteractionSettingGUID == SocialMedia).AnimationContainerPlayingData?.CurrentlyPlayingAnimation;
                foreach (var a in ItemManager.Instance.GetAnimationItems(me.GUID))
                {
                    held++;
                    var meshes = a.ItemObject.GetComponentsInChildren<Renderer>(true);
                    if (a.ItemObject.activeInHierarchy && meshes.Any(m => m.enabled && m.isVisible && m.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly && m.gameObject.activeInHierarchy && m.bounds.size.magnitude > 0.05f)) seen++;
                    last = $"{a.ItemObject.name} active {a.ItemObject.activeInHierarchy} {(a.ItemObject.transform.position - me.Data.Position).magnitude:F1} m away scale {a.ItemObject.transform.lossyScale.x:F2}, states [{string.Join(",", a.ItemObject.GetComponent<ItemObjectRoot>().StateValues.Select(s => s.Key + "=" + s.Value))}], "
                        + string.Join(" ", meshes.Select(m => $"({m.name} on {m.enabled} {m.gameObject.activeInHierarchy} {m.bounds.size.magnitude:F2} m, layer {m.gameObject.layer}, {m.sharedMaterial?.name} {m.sharedMaterial?.shader.name})"));
                }
                if (held == 0) last = $"nothing in the hands, clip {clip?.DisplayName}, needs {clip?.ItemsRequired?.Length ?? 0} items";
                var camera = PlayerManager.Instance.HybridPlayer1.HybridCamera.FreeCamera;
                var hand = ItemManager.Instance.GetAnimationItems(me.GUID).FirstOrDefault().ItemObject;
                if (hand != null) distances += $" {camera.Distance:F0}m:{(hand.GetComponentsInChildren<Renderer>().Any(m => m.isVisible && m.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly) ? "yes" : "NO")}";
                camera.TargetDistance = held < 14 ? 4 : held < 28 ? 8 : 14;
                if (held == 30) ScreenCapture.CaptureScreenshot($"{DataPathPatch.Override}/{name}.png");
            }
            Report(name, held > 10 && seen == held, $"seen {seen}/{held}: {distances}; {last}");
        }

        private static string Paint(AssetLot lot) =>
            string.Join(" ", LotSync.Floors(lot).Values.Select(p => p.InstanceID + ":" + p.SurfaceGUID + (p.Colors?.Length > 0 ? p.Colors[0].ToString() : "")).OrderBy(x => x)
                .Concat(LotSync.Walls(lot).Values.Select(w => w.InstanceID + ":" + w.SurfaceSideAGUID + (w.ColorsSideA?.Length > 0 ? w.ColorsSideA[0].ToString() : "")).OrderBy(x => x)));

        private static string Difference(string a, string b) { var old = new HashSet<string>(a.Split(' ')); return string.Join(" ", b.Split(' ').Where(x => !old.Contains(x))); }

        private static void BuiltOnce(string name, AssetLot lot)
        {
            var walls = SegmentManager.Instance.GetLotSegments(lot.GUID); var rooms = ZoneManager.Instance.GetLotZones(lot.GUID);
            int once = walls.Select(w => w.InstanceID).Distinct().Count();
            Report(name, once > 0 && walls.Count == once && rooms.Count == rooms.Select(z => z.InstanceID).Distinct().Count(), $"{walls.Count} walls, {once} different");
        }

        public static IEnumerator Host()
        {
            LotSync.AlwaysRebuild = System.Environment.GetEnvironmentVariable("PMP_REBUILD") != null;   // a house put up again must keep its beds within reach
            while (!Session.Instance.Peers.Any(p => p.Ready)) yield return null;
            var peer = Session.Instance.Peers.First(p => p.Ready);
            var me = Adult(HouseholdManager.Instance.CurrentHouseholdGUID);
            var guest = Adult(peer.Household);
            foreach (var c in new[] { me, guest }) c.Data.Occupations.Clear();
            guest.Data.NeedSaveData.ForEach(n => n.Value *= 0.4f);
            var lot = HouseholdManager.Instance.GetHouseholdByGUID(peer.Household).Data.OwnedLots.Select(LotManager.Instance.GetLotByGUID).First();
            var offers = UI.Get<UIOccupationOffers>(0);
            bool window = false, painted = false;
            Session.Instance.StartCoroutine(Phone("life-phone-host", me));
            string before = Paint(lot);
            int asleep = 0, up = 0;
            for (float end = Time.realtimeSinceStartup + 215; Time.realtimeSinceStartup < end;)
            {
                window |= offers.IsVisible;
                if (!painted && Paint(lot) != before) { painted = true; ScreenCapture.CaptureScreenshot(DataPathPatch.Override + "/paint.png"); Plugin.Log.LogInfo("PAINT host " + Difference(before, Paint(lot))); }
                if (Doing(guest, Sleep)) { asleep++; if (HeadHeight(guest) > 1.1f) up++; }
                yield return new WaitForSecondsRealtime(0.25f);
            }
            Report("life-job-not-on-host-screen", !window);
            Report("life-paint-reaches-host", painted);
            BuiltOnce("life-house-once-host", lot);
            Plugin.Log.LogInfo($"host saw the guest asleep {asleep} times, standing {up}");

            // two more windows that belong to the guest: who a wish is for, and where to travel
            var about = new OutcomeData { CharacterGUID = guest.GUID, BrainLogicGUID = 1 };
            OutcomeManager.Instance.ProcessOutcome(new Outcome { Type = OutcomeType.PerformOutcomeOnTargetCharacter, OutcomesToPerformOnTargetCharacter = new[] { new Outcome() } }, about);
            Report("life-wish-not-on-host-screen", !UI.Get<UICharacters>(0).IsInTargetCharacterSelectionMode);
            yield return new WaitForSecondsRealtime(5);
            int money = HouseholdManager.Instance.GetHouseholdByGUID(peer.Household).Data.Money, mine = HouseholdManager.Instance.CurrentHousehold.Data.Money;
            var map = Settings.Get<FastTravelMethods>().AllFastTravelMethods.First(m => m.NeedsMapSelectionBasedOnItem);
            OutcomeManager.Instance.ProcessOutcome(new Outcome { Type = OutcomeType.FastTravel, FastTravelMethod = map.GUID }, about);
            Report("life-map-not-on-host-screen", Player.TownMapForFastTravelMethod == 0);
            yield return new WaitForSecondsRealtime(12);
            Report("life-travel-host", (guest.Data.Position - me.Data.Position).magnitude < 12f && HouseholdManager.Instance.CurrentHousehold.Data.Money == mine,
                $"{(guest.Data.Position - me.Data.Position).magnitude:F1} m away, cost {map.Cost}, guest paid {money - HouseholdManager.Instance.GetHouseholdByGUID(peer.Household).Data.Money}");
            Plugin.Log.LogInfo("HOST DONE");
        }

        private static float HeadHeight(AssetCharacter c)
        {
            var visual = CharacterManager.Instance.GetLoadedCharacterVisual(c.GUID);
            return visual == null || visual.CharacterAnimator == null ? 0 : visual.CharacterAnimator.HeadRoot.transform.position.y - c.Data.Position.y;
        }

        public static IEnumerator Client()
        {
            var me = Adult(Session.Instance.MyHousehold);
            ParaTime.SetTimeSpeed(0);
            Player.CameraCurrentCharacterFollowTarget = me.GUID;
            var offers = UI.Get<UIOccupationOffers>(0);
            bool quick = System.Environment.GetEnvironmentVariable("PMP_QUICK") != null;   // straight to the paint and the bed
            while (!HouseholdManager.Instance.CurrentPlayerHouseholdLots.Any(ItemSync.IsReal) || GameLoadingManager.Instance.RunningRequestCount + GameLoadingManager.Instance.PendingRequestCount > 0) yield return null;
            yield return new WaitForSecondsRealtime(3);
            if (quick) { ParaTime.SetTimeSpeed(1); goto paint; }
            Order(me, FindJob, skin: PhoneSkin);
            for (int i = 0; i < 120 && !offers.IsVisible; i++) yield return new WaitForSecondsRealtime(0.25f);
            Report("life-job-window", offers.IsVisible, $"{offers.OccupationOffers?.Length ?? 0} offers");
            if (offers.IsVisible) offers.Hide();
            ParaTime.SetTimeSpeed(1);
            yield return Phone("life-phone-guest", me);

            paint:
            // paints with the brush, which the game treats as another mode than building
            var lot = HouseholdManager.Instance.CurrentPlayerHouseholdLots.First(ItemSync.IsReal);
            SystemManager.Instance.RegisterMessage(new MessageSetPlayerBuildMode { PlayerIndex = 0 });
            yield return new WaitForSecondsRealtime(2);
            string before = Paint(lot);
            BuiltOnce("life-house-once-guest", lot);
            var brush = new UpdatePaintMode();
            void Use(string method, params object[] args) => typeof(UpdatePaintMode).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(brush, args);
            Player.State = GameStates.Painting;
            yield return new WaitForSecondsRealtime(1);
            var floors = LotSync.Floors(lot).Values.Where(p => p.gameObject.activeInHierarchy && !p.IsCeiling && p.SurfaceGUID != 0).ToList();
            var wall = LotSync.Walls(lot).Values.First(w => !w.IsFence && w.SurfaceSideAGUID != 0 && w.gameObject.activeInHierarchy);
            Player.PlatformHovered = floors[0];
            Player.PlatformHoveredIsUnderside = false;
            Player.SelectedSurface = floors.Select(f => f.SurfaceGUID).FirstOrDefault(s => s != floors[0].SurfaceGUID);
            if (Player.SelectedSurface == 0) Player.SelectedSurface = floors[0].SurfaceGUID;
            Player.SelectedColors = new[] { Color.red, Color.blue, Color.green, Color.white };
            Use("PaintPlatform", Player, 0, false);
            Player.SegmentSideHovered = wall.SideA;
            Player.SelectedSurface = wall.SurfaceSideAGUID;
            Use("PaintWall", Player, 0, PaintMode.Segment);
            yield return new WaitForSecondsRealtime(3);
            Player.State = GameStates.BuildMode;
            yield return new WaitForSecondsRealtime(3);
            SystemManager.Instance.RegisterMessage(new MessageSetPlayerLiveMode { PlayerIndex = 0 });
            Plugin.Log.LogInfo("PAINT guest " + Difference(before, Paint(lot)));
            yield return new WaitForSecondsRealtime(6);

            var bed = lot.LotItems.First(i => i != null && i.gameObject.activeInHierarchy && i.GetComponent<ItemMeshDeformation>() != null);
            Player.CameraCurrentCharacterFollowTarget = me.GUID;
            Order(me, Sleep, bed);
            int lying = 0, standing = 0, up = 0, covered = 0;
            for (int i = 0; i < (quick ? 200 : 440); i++)
            {
                yield return new WaitForSecondsRealtime(0.25f);
                if (!Doing(me, Sleep)) continue;
                bool down = HeadHeight(me) < 1.1f;
                if (down) { lying++; standing += up; up = 0; } else if (lying > 8) up++;   // up and down again; waking up is fine
                if (bed != null && bed.GetComponent<ItemMeshDeformation>().OccupiedItemSlotData.Any(s => s.CharacterGUID == me.GUID)) covered++;
                if (lying == 60 && bed != null)
                {
                    PlayerManager.Instance.SetPlayerCameraLayer(Player, bed.FloorPlacedOn != null ? bed.FloorPlacedOn.WallZone.Layer : 3, lot.GUID);
                    PlayerManager.Instance.HybridPlayer1.HybridCamera.FreeCamera.TargetDistance = 9;
                    PlayerManager.Instance.HybridPlayer1.HybridCamera.FreeCamera.XAngleRatio = 1;
                }
                if (lying == 100) ScreenCapture.CaptureScreenshot(DataPathPatch.Override + "/sleep.png");
                if (up == 4) ScreenCapture.CaptureScreenshot(DataPathPatch.Override + "/sleep-standing.png");
            }
            Report("life-sleeps-lying", lying > (quick ? 60 : 150) && standing == 0, $"lying {lying}, standing {standing}");
            Report("life-under-the-covers", covered > (quick ? 60 : 100), $"{covered}");

            if (quick) { Plugin.Log.LogInfo("TESTS DONE"); yield break; }
            var picker = UI.Get<UISelectCharacters>(0);
            for (int i = 0; i < 480 && !picker.IsVisible; i++) yield return new WaitForSecondsRealtime(0.25f);
            Report("life-wish-window", picker.IsVisible);
            picker.Hide();
            for (int i = 0; i < 80 && Player.TownMapForFastTravelMethod == 0; i++) yield return new WaitForSecondsRealtime(0.25f);
            Report("life-map-window", Player.TownMapForFastTravelMethod != 0);
            var there = Adult(Session.Instance.PlayerHouseholds.First(h => h != Session.Instance.MyHousehold)).Data.Position;
            Settings.Get<FastTravelMethods>().DoFastTravel(new[] { me.GUID }, there, true, true, 0);
            Player.TownMapForFastTravelMethod = 0;
            yield return new WaitForSecondsRealtime(5);
            Report("life-travel-guest", (me.Data.Position - there).magnitude < 12f, $"{(me.Data.Position - there).magnitude:F1} m away");
            yield return new WaitForSecondsRealtime(8);
            Plugin.Log.LogInfo("TESTS DONE");
        }
    }
}
