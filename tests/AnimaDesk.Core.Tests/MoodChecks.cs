using AnimaDesk.Core.Logic;
using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Tests;

public static partial class Program
{
    private static void RunMoodChecks()
    {
        Run("情绪：深夜摸头仍走得慢，白天的轻快步态逐渐恢复，再摸头只刷新 90 秒", () =>
        {
            double PeakSpeed(int hour, int elapsed, bool refresh = false)
            {
                var world = MakeSingleWorld(out var floor, out _);
                var brain = NewBrain(new ScriptedRandom());
                LandOn(brain, floor, world, true, 900);
                var settings = new PetSettings();
                var start = new DateTime(2027, 1, 1, hour, 0, 0);
                brain.UpdateClock(settings, start, 0);
                brain.Personality.Pat(0);
                if (refresh) brain.Personality.Pat(45_000);
                brain.UpdateClock(settings, start.AddMilliseconds(elapsed), elapsed);
                brain.SetFrequency(ActivityFrequency.VeryEnergetic);
                var clips = AnimSet(PetActionState.Idle, PetActionState.RunLeft, PetActionState.RunRight);
                double peak = 0;
                for (int i = 0; i < 400; i++)
                {
                    var step = brain.Step(16, world, CompanionMode.Lively, true, false, clips);
                    if (step.Phase == PetBehaviorPhase.Walk) peak = Math.Max(peak, Math.Abs(step.VelocityX));
                    else if (peak > 0) break;
                }
                return peak;
            }
            Near(104, PeakSpeed(1, 0), .01, "摸头不抹掉深夜困意");
            double fresh = PeakSpeed(10, 0), halfway = PeakSpeed(10, 45_000), calm = PeakSpeed(10, 90_000);
            True(fresh > halfway && halfway > calm, "白天逐步恢复平静");
            Near(halfway, PeakSpeed(10, 90_000, true), .01, "第二次摸头刷新");
            Near(calm, PeakSpeed(10, 135_000, true), .01, "持续时间不叠加");
        });
    }
}
