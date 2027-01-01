using AnimaDesk.Core.Logic;
using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Tests;

public static partial class Program
{
    private static void RunMoodChecks(CharacterManifest manifest)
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

        Run("情绪：戳身只算最近十秒，垂翅一次，自己恢复，反复捉弄不续时", () =>
        {
            var random = new Random(334);
            var settings = new PetSettings();
            var p = new CompanionPersonality();
            const long origin = long.MaxValue - 5000;
            DailyGesture? Poke(int ms) => p.Poke(unchecked(origin + ms), random);
            foreach (int ms in new[] { 0, 1000, 7000, 10001 })
                True(Poke(ms) is DailyGesture.HeadTilt or DailyGesture.WingFlick, "超出十秒的戳身失效");
            Eq(DailyGesture.Droop, Poke(11000), "滚动十秒内第 4 次");
            for (int ms = 12000; ms < 41000; ms += 1000)
                True(Poke(ms) == null, "委屈期间不重复垂翅");
            True(p.Upset is > 0 and < 1, "未满三十秒时逐渐恢复");
            p.Update(settings, 12, unchecked(origin + 101000));
            Eq(CompanionMood.Calm, p.Mood, "九十秒内必定恢复");
            True(Poke(101001) != DailyGesture.Droop, "恢复后从第一次重新算");
        });

        Run("情绪：摸头清除戳身次数，安抚期间不叠加时长，也不会立刻兴奋", () =>
        {
            var p = new CompanionPersonality();
            var random = new Random(424);
            for (int i = 0; i < 3; i++) p.Poke(i, random);
            p.Pat(100);
            for (int i = 0; i < 3; i++) True(p.Poke(200 + i, random) != DailyGesture.Droop, "摸头清零");
            Eq(DailyGesture.Droop, p.Poke(300, random), "再次委屈");
            p.Pat(400);
            p.Pat(3400);
            True(p.Upset is > 0 and <= .5 && p.Joy == 0, "安抚后渐渐平静");
            p.Update(new PetSettings(), 12, 6400);
            Eq(CompanionMood.Calm, p.Mood, "首次安抚六秒内恢复");
        });

        Run("情绪：忙着读书时不抢动作，拖动不算戳身，站稳后不补播", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var sim = new PetSimulation(manifest, world, floor, ParkingMode.StandInPlace);
            sim.Grab();
            for (int i = 0; i < 4; i++) True(!sim.Brain.Poke(i), "拖动不算戳身");
            Near(0, sim.Brain.Personality.Upset, 0, "拖放不影响心情");
            sim.Brain.EndDrag(world, true);
            sim.Play(PetActionState.ReadBook);
            sim.Advance(1500);
            for (int i = 0; i < 4; i++) True(!sim.Brain.Poke(1500 + i), "忙时不打断");
            sim.Advance(900);
            Eq(PetActionState.ReadBook, sim.Player.CurrentState, "继续阅读");
            Eq(CompanionMood.Upset, sim.Brain.Personality.Mood, "仍感知互动");
            sim.Advance(12000);
            Eq(PetBehaviorPhase.Idle, sim.Brain.Phase, "阅读完毕没有补播");
        });
    }
}
