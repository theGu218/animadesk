using AnimaDesk.Core.Logic;
using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Tests;

public static partial class Program
{
    private static void RunLifeRhythmChecks(CharacterManifest manifest)
    {
        Run("生活节奏：固定两秒决策也有长短不同的坐姿休息，期间允许点播和拖走", () =>
        {
            var seat = new PerchSurface(17, SurfaceKind.WindowTop, 150, 850, 180);
            var world = new WorldSnapshot([new ScreenRect(0, 0, 1200, 960)], [seat]);
            var sim = new PetSimulation(manifest, world, seat, ParkingMode.StandInPlace, seed: 491);
            sim.Grab();
            sim.Brain.UpdateDrag(404, 17, 0, 0);
            sim.Brain.EndDrag(world, true);
            sim.Brain.SetFrequency(new PetSettings { Frequency = ActivityFrequency.Custom,
                CustomIdleMinSeconds = 2, CustomIdleMaxSeconds = 2 });
            var rests = new List<int>();
            int start = -1;
            for (int ms = 0; ms < 600_000; ms += 50)
            {
                var before = sim.Brain.Phase;
                var step = sim.Tick(50);
                if (before == PetBehaviorPhase.Activity && step.Phase == PetBehaviorPhase.Idle) start = ms;
                if (before == PetBehaviorPhase.Idle && step.Phase == PetBehaviorPhase.Activity && start >= 0)
                    rests.Add(ms - start);
            }
            True(rests.Count >= 5 && rests.Min() >= 20_000 && rests.Max() - rests.Min() >= 10_000,
                $"坐姿休息缺少变化 {string.Join(",", rests)}");
            sim.Play(PetActionState.ReadBook);
            sim.Advance(16_000);
            Eq(PetBehaviorPhase.Idle, sim.Brain.Phase, "阅读完毕进入空手坐姿");
            sim.Play(PetActionState.Coding);
            Eq(PetActionState.Coding, sim.Tick().RequestedAnimation, "休息期间点播不受限制");
            sim.Grab();
            Eq(PetBehaviorPhase.Dragged, sim.Tick().Phase, "拖起接管");
        });

        Run("生活节奏：站立时学完先放松，随后恢复普通选择，手动短按不锁住学习", () =>
        {
            var world = MakeSingleWorld(out _, out _);
            var b = NewBrain(new ScriptedRandom());
            b.DailyGesturesEnabled = true;
            var set = AnimSet(PetActionState.Idle, PetActionState.ReadBook, PetActionState.Coding);
            b.RestoreParking(new PetSettings { Parking = ParkingMode.StandInPlace,
                Frequency = ActivityFrequency.VeryEnergetic }, world, set);
            void Tick(int ms)
            {
                for (int i = 0; i < ms; i += 50) b.Step(50, world, CompanionMode.Lively, true, false, set);
            }
            b.NotifyOneShotStarted(PetActionState.ReadBook);
            Tick(14_950);
            b.NotifyOneShotCompleted();
            Tick(3000);
            True(b.DailyPose?.Kind is DailyGesture.SlowBlink or DailyGesture.TailSway or DailyGesture.WeightShift
                or DailyGesture.WingFlick or DailyGesture.ShyGlance, "合书后的日常动作应当轻柔");
            for (int i = 0; i < 65 && b.Phase != PetBehaviorPhase.Activity; i++) Tick(1000);
            Eq(PetBehaviorPhase.Activity, b.Phase, "休息后恢复自主学习");
        });

        Run("生活节奏：手动短按不锁住学习", () =>
        {
            var world = MakeSingleWorld(out _, out _);
            var set = AnimSet(PetActionState.Idle, PetActionState.ReadBook, PetActionState.Coding);
            var shortPlay = NewBrain(new ScriptedRandom());
            shortPlay.RestoreParking(new PetSettings { Parking = ParkingMode.StandInPlace,
                Frequency = ActivityFrequency.VeryEnergetic }, world, set);
            shortPlay.NotifyOneShotStarted(PetActionState.ReadBook);
            shortPlay.Step(50, world, CompanionMode.Lively, true, false, set);
            shortPlay.NotifyOneShotCompleted();
            for (int i = 0; i < 60; i++) shortPlay.Step(50, world, CompanionMode.Lively, true, false, set);
            Eq(PetBehaviorPhase.Activity, shortPlay.Phase, "极短的预演不应产生完整休息");
        });

        foreach (string scene in new[] { "原地站立", "只能坐", "附近活动" })
        {
            Run($"生活节奏：{scene}十分钟的学习、留白和连续切换", () =>
            {
                const int dt = 50, duration = 600_000;
                bool seated = scene == "只能坐", nearby = scene == "附近活动";
                var world = new WorldSnapshot([new ScreenRect(0, 0, 2560, 1400)],
                    [new PerchSurface(-1, SurfaceKind.TaskbarFloor, 0, 2560, 1400),
                     new PerchSurface(10, SurfaceKind.WindowTop, 1500, 2560, 290)]);
                var settings = new PetSettings { Parking = ParkingMode.StandInPlace, RoamNearby = nearby,
                    Frequency = ActivityFrequency.VeryEnergetic };
                settings.RememberSelection(PetActionState.ReadBook);
                var clips = manifest.Animations.Keys.ToHashSet();
                int[] seeds = [20261231, 11, 8675309, 20270101];
                int books = 0, coding = 0, readMs = 0, codeMs = 0, idleMs = 0, quickChanges = 0, walks = 0, flights = 0;
                foreach (int seed in seeds)
                {
                    var b = new AutonomousPetBrain(2200, seated ? 21 : 80, 317, 343, new Random(seed))
                        { DailyGesturesEnabled = true, RecordedWalkEnabled = true };
                    b.UpdateClock(settings, new DateTime(2026, 12, 31, 10, 0, 0), 0);
                    b.RestoreParking(settings, world, clips);
                    var player = new SpriteTimelinePlayer(manifest);
                    player.OneShotCompleted += _ => b.NotifyOneShotCompleted();
                    int lastStudyEnd = -duration;
                    var previous = b.Phase;
                    for (int ms = 0; ms < duration; ms += dt)
                    {
                        if (b.ShouldAdvanceTimeline(player.CurrentState)) player.Advance(dt);
                        var step = b.Step(dt, world, settings.Mode, true, settings.ActiveFlightPreference, clips);
                        if (step.RequestedAnimation is { } action) player.Play(action, step.RestartAnimation);
                        if (seated)
                            True(step.PerchedSurfaceId == 10 && player.CurrentState is PetActionState.SitDangle
                                or PetActionState.ReadBook or PetActionState.Coding, "只能坐时不得站起或离开");
                        if (!nearby) True(step.Phase is not (PetBehaviorPhase.Walk or PetBehaviorPhase.Fly), "原地不移动");
                        if (step.Phase == PetBehaviorPhase.Idle) idleMs += dt;
                        if (step.Phase == PetBehaviorPhase.Activity)
                        {
                            if (player.CurrentState == PetActionState.ReadBook) readMs += dt;
                            else codeMs += dt;
                            if (previous != step.Phase)
                            {
                                if (ms - lastStudyEnd <= 6000) quickChanges++;
                                if (player.CurrentState == PetActionState.ReadBook) books++;
                                else coding++;
                            }
                        }
                        else if (previous == PetBehaviorPhase.Activity) lastStudyEnd = ms;
                        if (previous != step.Phase && step.Phase == PetBehaviorPhase.Walk) walks++;
                        if (previous != step.Phase && step.Phase == PetBehaviorPhase.Fly) flights++;
                        previous = step.Phase;
                    }
                }
                double total = duration * seeds.Length;
                double share = (readMs + codeMs) / total;
                Console.WriteLine($"生活节奏 {scene} 4×10分钟 阅读 {books}/{readMs / 1000.0:F1}s 编程 {coding}/{codeMs / 1000.0:F1}s " +
                    $"学习 {share:P1} 待机 {idleMs / total:P1} 紧接学习 {quickChanges} 走 {walks} 飞 {flights}");
                True(books > 0 && coding > 0 && share < (seated ? .45 : .25), "学习仍过密或完全消失");
                Eq(0, quickChanges, "学习结束一轮等待后不要立即切换学习内容");
                if (nearby) True(walks > 0 && flights > 0, "仍有附近散步和飞行");
            });
        }
    }
}
