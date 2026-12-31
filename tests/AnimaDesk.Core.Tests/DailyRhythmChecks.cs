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
    }
}
