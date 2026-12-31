using AnimaDesk.Core.Logic;
using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Tests;

public static partial class Program
{
    private static void RunLifeRhythmChecks(CharacterManifest manifest)
    {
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
                    b.Personality.Update(settings, 10, 0);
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
