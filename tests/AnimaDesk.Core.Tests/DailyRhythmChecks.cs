using AnimaDesk.Core.Logic;
using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Tests;

public static partial class Program
{
    private static void RunDailyRhythmChecks(CharacterManifest manifest)
    {
        Run("作息：午后和晚间逐渐减少探索，下午恢复，白天不会自行入睡", () =>
        {
            (int Trips, int Tired) Observe(int hour, int minute)
            {
                int trips = 0, tired = 0;
                foreach (var seed in new[] { 31, 168, 20261231, 3903 })
                {
                    var world = MakeSingleWorld(out var floor, out _);
                    var sim = new PetSimulation(manifest, world, floor, seed: seed);
                    sim.Settings.Mode = CompanionMode.Lively;
                    sim.Brain.SetFrequency(ActivityFrequency.VeryEnergetic);
                    var start = new DateTime(2026, 12, 31, hour, minute, 0);
                    for (int ms = 0; ms < 600_000; ms += 100)
                    {
                        if (ms % 1000 == 0) sim.Brain.UpdateClock(sim.Settings, start.AddMilliseconds(ms), ms);
                        var before = sim.Brain.Phase;
                        var step = sim.Tick(100);
                        True(step.Phase != PetBehaviorPhase.Sleep, "白天或晚间不提前睡着");
                        if (step.Phase == before) continue;
                        if (step.Phase is PetBehaviorPhase.Walk or PetBehaviorPhase.Fly) trips++;
                        if (step.RequestedAnimation == PetActionState.Yawn ||
                            sim.Brain.DailyPose?.Kind is DailyGesture.EyeRub or DailyGesture.DrowsyNod or DailyGesture.SlowBlink)
                            tired++;
                    }
                }
                return (trips, tired);
            }
            var morning = Observe(10, 0);
            var noon = Observe(14, 0);
            var afternoon = Observe(16, 0);
            var evening = Observe(22, 30);
            var night = Observe(0, 30);
            Console.WriteLine($"作息 4×10分钟 (移动,困倦动作) 上午{morning} 午后{noon} 下午{afternoon} 晚间{evening} 午夜{night}");
            True(noon.Trips < morning.Trips && noon.Trips < afternoon.Trips && noon.Tired > morning.Tired, "午后应有低谷");
            True(evening.Trips < afternoon.Trips && night.Trips < evening.Trips && night.Tired > morning.Tired, "晚间应该渐懒");
        });

        Run("作息：跨午夜每天选一次就寝时间，完整入睡，早晨只唤醒自主睡眠", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var times = new List<int>();
            foreach (int seed in new[] { 1, 2, 3, 4 })
            {
                var sim = new PetSimulation(manifest, world, floor, ParkingMode.StandInPlace, seed);
                sim.Brain.SetFrequency(ActivityFrequency.VeryEnergetic);
                var start = new DateTime(2026, 12, 31, 23, 58, 0);
                int ms = 0;
                for (; ms < 125 * 60_000; ms += 100)
                {
                    if (ms % 1000 == 0) sim.Brain.UpdateClock(sim.Settings, start.AddMilliseconds(ms), ms);
                    var step = sim.Tick(100);
                    if (step.Phase != PetBehaviorPhase.Sleep) continue;
                    Eq(PetBehaviorPhase.Idle, sim.BeforeStep, "等在手动作收完才睡");
                    Eq(PetActionState.Yawn, sim.Player.CurrentState, "先打哈欠");
                    break;
                }
                int minute = ms / 60_000 - 62;
                True(minute >= 0 && minute < 60, $"期望凌晨一至两点入睡，实际偏移 {minute} 分钟");
                times.Add(minute);
                sim.Advance(8_000);
                Eq(PetActionState.Sleep, sim.Player.CurrentState, "蜷尾后熟睡");
                if (seed == 1)
                {
                    sim.Brain.RecallTo(new ScreenRect(1200, 770, 1422, 1010), world);
                    sim.Tick();
                    Eq(PetActionState.Sleep, sim.Player.CurrentState, "唤回主屏不重播入睡动作");
                }
                sim.Brain.UpdateClock(sim.Settings, start.AddMinutes(421), 421 * 60_000);
                Eq(PetBehaviorPhase.Sleep, sim.Tick().Phase, "06:59 继续睡");
                sim.Brain.UpdateClock(sim.Settings, start.AddMinutes(422), 422 * 60_000);
                Eq(PetActionState.Wake, sim.Tick().RequestedAnimation, "07:00 自然醒");
                sim.Advance(4500);
                sim.Brain.EnterSleep();
                sim.Advance(8000);
                sim.Brain.UpdateClock(sim.Settings, start.AddMinutes(482), 482 * 60_000);
                Eq(PetBehaviorPhase.Sleep, sim.Tick().Phase, "手动哄睡不会被作息擅自叫醒");
            }
            True(times.Distinct().Count() > 1, "不是固定打点睡觉");
            Console.WriteLine($"作息 四次模拟入睡分钟（凌晨一点后） {string.Join(", ", times)}");
        });

        Run("作息：凌晨启动先陪伴，打哈欠、蜷尾、熟睡时叫醒或拖走都不会立刻再睡", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var night = new DateTime(2027, 1, 1, 2, 0, 0);
            foreach (int delay in new[] { 0, 3000, 8000, -1 })
            {
                var sim = new PetSimulation(manifest, world, floor, ParkingMode.StandInPlace);
                sim.Brain.SetFrequency(ActivityFrequency.VeryEnergetic);
                void Clock(int ms) => sim.Brain.UpdateClock(sim.Settings, night.AddMilliseconds(ms), ms);
                Clock(0);
                for (int i = 0; i < 890; i++)
                {
                    Clock(i * 100);
                    True(sim.Tick(100).Phase != PetBehaviorPhase.Sleep, "刚启动不要睡着");
                }
                Clock(90_000);
                for (int i = 0; i < 350 && sim.Brain.Phase != PetBehaviorPhase.Sleep; i++) sim.Tick(100);
                Eq(PetBehaviorPhase.Sleep, sim.Brain.Phase, "深夜空闲后入睡");
                sim.Advance(delay < 0 ? 8000 : delay);
                Clock(130_000);
                if (delay < 0)
                {
                    sim.Grab();
                    sim.Brain.EndDrag(world, true);
                }
                else sim.Brain.WakeUp();
                for (int i = 0; i < 9000; i++)
                {
                    Clock(130_000 + i * 100);
                    True(sim.Tick(100).Phase != PetBehaviorPhase.Sleep, $"叫醒后保护不足 {delay}ms");
                }
                Clock(1_031_000);
                sim.Advance(35_000);
                Eq(PetBehaviorPhase.Sleep, sim.Brain.Phase, "陪伴一段时间后可以再睡");
            }
        });

        Run("作息：手动带她飞出去后先陪伴，要睡时能回家，安静和禁飞时原地睡", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var night = new DateTime(2027, 1, 1, 3, 0, 0);
            foreach (var (mode, fly) in new[] { (CompanionMode.Lively, true), (CompanionMode.Quiet, true), (CompanionMode.Lively, false) })
            {
                var sim = new PetSimulation(manifest, world, floor);
                sim.Settings.Choice = ParkingChoice.Nearby;
                sim.Settings.ActiveFlightPreference = fly;
                sim.Settings.Frequency = ActivityFrequency.VeryEnergetic;
                sim.Brain.BeginDrag(1600, 40);
                sim.Brain.RestoreParking(sim.Settings, world, manifest.Animations.Keys.ToHashSet());
                sim.Brain.UpdateClock(sim.Settings, night, 0);
                sim.Brain.UpdateClock(sim.Settings, night.AddMinutes(2), 120_000);
                True(sim.Brain.TryNearbyFlight(), "点飞行可以起飞");
                sim.Advance(4000);
                double away = sim.Brain.Body.Top;
                True(away > 90, "已离开常驻高度");
                sim.Advance(20_000);
                True(sim.Brain.Phase != PetBehaviorPhase.Sleep, "刚点过飞行不应立刻睡觉");
                sim.Settings.Mode = mode;
                sim.Brain.UpdateClock(sim.Settings, night.AddMinutes(4), 240_000);
                sim.Advance(60_000);
                Eq(PetBehaviorPhase.Sleep, sim.Brain.Phase, "深夜最终入睡");
                double expected = mode == CompanionMode.Lively && fly ? 40 : away;
                True(Math.Abs(sim.Brain.Body.Top - expected) < 1, "睡前返程尊重安静和飞行开关");
                sim.Settings.NightSleepEnabled = false;
                sim.Brain.UpdateClock(sim.Settings, night.AddMinutes(5), 300_000);
                Eq(PetActionState.Wake, sim.Tick().RequestedAnimation, "关闭自动入睡后自然醒");
            }
        });

        Run("作息：悬空、只能坐的窗沿或没有起身动作时不自动睡", () =>
        {
            var night = new DateTime(2027, 1, 1, 3, 0, 0);
            var seat = new PerchSurface(17, SurfaceKind.WindowTop, 150, 850, 180);
            var world = new WorldSnapshot([new ScreenRect(0, 0, 1200, 960)], [seat]);
            foreach (var (mode, top, missingWake) in new[] { (ParkingMode.FreeHover, 430, false),
                (ParkingMode.StandInPlace, 17, false), (ParkingMode.StandInPlace, 430, true) })
            {
                var clips = manifest.Animations.Keys.ToHashSet();
                if (missingWake) clips.Remove(PetActionState.Wake);
                var settings = new PetSettings { Parking = mode, Frequency = ActivityFrequency.VeryEnergetic };
                var brain = new AutonomousPetBrain(404, top, 192, 208, new Random(491));
                brain.BeginDrag(404, top);
                brain.RestoreParking(settings, world, clips);
                brain.UpdateClock(settings, night, 0);
                for (int ms = 120_000; ms < 240_000; ms += 100)
                {
                    brain.UpdateClock(settings, night.AddMilliseconds(ms), ms);
                    var step = brain.Step(100, world, CompanionMode.Quiet, true, false, clips);
                    True(step.Phase != PetBehaviorPhase.Sleep, $"不宜睡下 {mode} {top}");
                }
            }
        });

        Run("作息：持续活动会提前犯困，休息能恢复精力", () =>
        {
            var random = new ScriptedRandom();
            var evening = new DateTime(2026, 12, 31, 22, 0, 0);
            bool ReadyAtOneOhFive(bool rest)
            {
                var rhythm = new DailyRhythm();
                rhythm.UpdateClock(evening, 0, true, random);
                double initial = rhythm.Drowsiness;
                rhythm.Advance(PetBehaviorPhase.Walk, 10 * 60_000);
                True(rhythm.Drowsiness > initial, "连续走动后更困");
                if (rest)
                {
                    rhythm.Advance(PetBehaviorPhase.Idle, 30 * 60_000);
                    Eq(initial, rhythm.Drowsiness, "休息后恢复");
                }
                rhythm.UpdateClock(evening.AddMinutes(185), 185 * 60_000, true, random);
                return rhythm.Bedtime;
            }
            True(ReadyAtOneOhFive(false) && !ReadyAtOneOhFive(true), "同样的时间和随机数下，疲劳时会早些休息");
        });

        Run("作息：触摸、手动点播、在读和暂停都优先于深夜入睡", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var sim = new PetSimulation(manifest, world, floor, ParkingMode.StandInPlace);
            var night = new DateTime(2027, 1, 1, 3, 0, 0);
            sim.Brain.SetFrequency(ActivityFrequency.VeryEnergetic);
            sim.Brain.UpdateClock(sim.Settings, night, 0);
            sim.Brain.UpdateClock(sim.Settings, night.AddMinutes(2), 120_000);
            sim.Play(PetActionState.ReadBook);
            sim.Advance(9000);
            Eq(PetActionState.ReadBook, sim.Player.CurrentState, "不打断翻页");
            sim.Advance(25_000);
            True(sim.Brain.Phase != PetBehaviorPhase.Sleep, "手动点播后不抢睡");
            sim.Brain.UpdateClock(sim.Settings, night.AddMinutes(4), 240_000);
            sim.Brain.Personality.Pat(240_000);
            sim.Advance(25_000);
            True(sim.Brain.Phase != PetBehaviorPhase.Sleep, "摸头后不抢睡");
            sim.Settings.NightSleepEnabled = false;
            sim.Brain.UpdateClock(sim.Settings, night.AddMinutes(8), 480_000);
            sim.Advance(60_000);
            True(sim.Brain.Phase != PetBehaviorPhase.Sleep, "禁用后不睡");
        });

        Run("作息：午后低谷点头也能衔接哈欠，上午清醒时仍保持单发", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var sleepy = AnimSet(PetActionState.Idle, PetActionState.Yawn, PetActionState.CurlUp, PetActionState.Sleep);
            foreach (int hour in new[] { 10, 14 })
            {
                var b = new AutonomousPetBrain(0, 0, 192, 208, new ScriptedRandom(0, 0, 0, 0, .2, 0))
                    { DailyGesturesEnabled = true };
                LandOn(b, floor, world, true, 900);
                var settings = new PetSettings();
                b.UpdateClock(settings, new DateTime(2027, 1, 1, hour, 0, 0), 0);
                b.SetFrequency(ActivityFrequency.VeryEnergetic);
                BehaviorStepResult Advance(int ms)
                {
                    BehaviorStepResult last = default;
                    for (int left = ms; left > 0; left -= 50)
                        last = b.Step(Math.Min(50, left), world, CompanionMode.Lively, true, false, sleepy);
                    return last;
                }
                Advance(3000);
                Eq(DailyGesture.DrowsyNod, b.DailyPose?.Kind, $"自主困倦点头 {hour} 点");
                Advance((int)DailyPose.DurationMs(DailyGesture.DrowsyNod));
                Eq(PetBehaviorPhase.Idle, b.Phase, "先收势");
                var next = Advance(500);
                if (hour == 14)
                {
                    Eq(PetActionState.Yawn, next.RequestedAnimation, "午后困倦柔和衔接哈欠");
                    Eq(PetBehaviorPhase.Emote, next.Phase, "午后哈欠是独立表情不入睡");
                }
                else
                {
                    Eq(PetBehaviorPhase.Idle, next.Phase, "上午清醒不额外接哈欠");
                }
            }
        });
    }
}
