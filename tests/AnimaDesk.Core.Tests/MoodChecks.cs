using AnimaDesk.Core.Logic;
using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Tests;

public static partial class Program
{
    private static void RunMoodChecks(CharacterManifest manifest)
    {
        Run("情绪：深夜摸头仍走得慢，白天的轻快步态逐渐恢复，再摸头只刷新 90 秒", () =>
        {
            double PeakSpeed(int hour, int elapsed, bool refresh = false, bool recorded = false)
            {
                var world = MakeSingleWorld(out var floor, out _);
                var brain = NewBrain(new ScriptedRandom());
                brain.RecordedWalkEnabled = recorded;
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
            double night = PeakSpeed(1, 0, recorded: true);
            Near(night, PeakSpeed(1, 90_000, recorded: true), .01, "日用步态夜间摸头不提速");
            True(night > 0 && night < PeakSpeed(10, 90_000, recorded: true)
                && PeakSpeed(10, 90_000, recorded: true) < PeakSpeed(10, 0, recorded: true),
                "日用图集的步速也能区分困倦、平静和开心");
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

        Run("情绪：站立时连续戳身前四次返回已接受，委屈期间再次戳身返回拒收", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var sim = new PetSimulation(manifest, world, floor, ParkingMode.StandInPlace);
            for (int i = 0; i < 4; i++)
                True(sim.Brain.Poke(i * 1000), $"第 {i + 1} 次戳身应有回应");
            Eq(CompanionMood.Upset, sim.Brain.Personality.Mood, "第 4 次后进入委屈");
            sim.Advance(4000);
            Eq(PetBehaviorPhase.Idle, sim.Brain.Phase, "垂翅收完回到站立");
            True(!sim.Brain.Poke(9000), "委屈冷却期戳身返回 false，不触发动作或回弹");
        });

        Run("情绪：同一批附近活动场景，开心偏向轻快动作，委屈偏向安静动作，平复后恢复", () =>
        {
            var world = MakeSingleWorld(out _, out _);
            var clips = manifest.Animations.Keys.ToHashSet();
            var settings = new PetSettings { Choice = ParkingChoice.Nearby, Mode = CompanionMode.Lively,
                Frequency = ActivityFrequency.Custom, CustomIdleMinSeconds = 2, CustomIdleMaxSeconds = 2 };
            (int Trips, int Playful, int Gentle, int Greetings) Observe(CompanionMood mood, int hour = 10, int age = 0)
            {
                int trips = 0, playful = 0, gentle = 0, greetings = 0;
                for (int seed = 0; seed < 800; seed++)
                {
                    var b = new AutonomousPetBrain(1610, 50, 192, 208, new Random(seed)) { DailyGesturesEnabled = true };
                    b.RestoreParking(settings, world, clips);
                    var start = new DateTime(2027, 1, 1, hour, 0, 0);
                    b.UpdateClock(settings, start, 0);
                    if (mood == CompanionMood.Content) b.Personality.Pat(0);
                    if (mood == CompanionMood.Upset)
                    {
                        // 让捉弄时的随机回应不影响后续自主选择的随机序列。
                        var input = new Random(seed);
                        for (int i = 0; i < 4; i++) b.Personality.Poke(i, input);
                    }
                    for (int ms = 100; ms <= 6000; ms += 100)
                    {
                        b.UpdateClock(settings, start.AddMilliseconds(age + ms), age + ms);
                        var step = b.Step(100, world, settings.Mode, false, true, clips);
                        if (step.Phase == PetBehaviorPhase.Idle) continue;
                        True(ms >= 2000, "不缩短设置中的等待");
                        if (step.Phase is PetBehaviorPhase.Walk or PetBehaviorPhase.Fly) trips++;
                        var pose = b.DailyPose?.Kind;
                        if (pose is DailyGesture.TailSway or DailyGesture.WingFlick) playful++;
                        if (pose is DailyGesture.SlowBlink or DailyGesture.CuffTidy) gentle++;
                        if (pose is DailyGesture.Greet or DailyGesture.HappyHop) greetings++;
                        True(pose != DailyGesture.Droop, "不会无缘无故垂翅");
                        break;
                    }
                }
                return (trips, playful, gentle, greetings);
            }
            var calm = Observe(CompanionMood.Calm);
            var joy = Observe(CompanionMood.Content);
            var upset = Observe(CompanionMood.Upset);
            var sleepy = Observe(CompanionMood.Content, hour: 1);
            Console.WriteLine($"情绪 800次选择 (出门,摆尾抖翼,慢眨理袖,挥手开心跳) 平静{calm} 愉悦{joy} 委屈{upset} 深夜摸头{sleepy}");
            True(joy.Trips > calm.Trips && joy.Playful > calm.Playful, "开心后更愿意外出、摆尾和抖翼");
            True(upset.Trips < calm.Trips && upset.Gentle > calm.Gentle, "委屈时少外出，更常慢眨眼、理袖口");
            True(calm.Greetings > 0 && upset.Greetings == 0 && sleepy.Greetings == 0, "委屈或困倦时不跳不挥");
            Eq(calm, Observe(CompanionMood.Upset, age: 91_000), "平复后恢复原本偏好");
        });
    }
}
