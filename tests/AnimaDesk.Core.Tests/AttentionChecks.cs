using AnimaDesk.Core.Logic;
using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Tests;

public static partial class Program
{
    private static void RunAttentionChecks(CharacterManifest manifest)
    {
        var world = MakeSingleWorld(out var floor, out _);
        var clips = manifest.Animations.Keys.ToHashSet();
        var morning = new DateTime(2027, 1, 1, 10, 0, 0);
        AutonomousPetBrain Stand(PetSettings settings, double scale = 1)
        {
            var b = new AutonomousPetBrain(100, 60, 192 * scale, 208 * scale, new ScriptedRandom())
                { DailyGesturesEnabled = true };
            b.RestoreParking(settings, world, clips);
            b.UpdateClock(settings, morning, 0);
            return b;
        }

        Run("关注：模拟八小时，分别统计三档机会和实际回应", () =>
        {
            int previous = 0;
            foreach (var level in Enum.GetValues<AttentionFrequency>())
            {
                var s = new PetSettings { Parking = ParkingMode.StandInPlace, Attention = level };
                var b = new AutonomousPetBrain(100, 60, 192, 208, new Random(20270101))
                    { DailyGesturesEnabled = true };
                b.RestoreParking(s, world, clips);
                var player = new SpriteTimelinePlayer(manifest);
                player.OneShotCompleted += _ => b.NotifyOneShotCompleted();
                int chances = 0, responses = 0;
                for (int t = 0; t < 8 * 3600000; t += 100)
                {
                    player.Advance(100);
                    b.UpdateClock(s, morning.AddMilliseconds(t), t);
                    bool due = b.NextAttentionAt <= t;
                    if (due) chances++;
                    var cue = b.ObserveAttention(s, t, null, 0);
                    if (t == 0 || due)
                    {
                        var (min, max) = s.AttentionMinutes;
                        True(b.NextAttentionAt - t >= min * 60000 && b.NextAttentionAt - t <= max * 60000, "间隔越界");
                    }
                    if (cue != AttentionCue.None)
                    {
                        True(due && cue == AttentionCue.Glance, "没有定时机会不应自行招呼");
                        responses++;
                    }
                    var step = b.Step(100, world, s.Mode, false, false, clips);
                    if (step.RequestedAnimation is { } action) player.Play(action, step.RestartAnimation);
                }
                Console.WriteLine($"关注 {level}：机会 {chances} 次，回应 {responses} 次");
                True(chances > previous && responses > 0 && responses < chances, "有主动关注，也有跳过");
                previous = chances;
            }
        });

        Run("关注：三档计时独立，错过不补，偷偷看时被发现能接上歪头", () =>
        {
            foreach (var (level, minutes) in new[] { (AttentionFrequency.Occasional, 20),
                (AttentionFrequency.Moderate, 8), (AttentionFrequency.Frequent, 3) })
            {
                var s = new PetSettings { Parking = ParkingMode.StandInPlace, Attention = level };
                var b = Stand(s);
                long interval = minutes * 60000;
                AttentionCue Sample(long time) => b.ObserveAttention(s, time, (900, 150), 0);
                Eq(AttentionCue.None, Sample(0), "启动");
                Eq(AttentionCue.None, Sample(interval - 1), "未到期");
                Eq(AttentionCue.None, b.ObserveAttention(s, interval, null, 70000), "用户静止");
                Eq(AttentionCue.None, Sample(interval + 120), "不补发");
                long due = interval * 2;
                Eq(AttentionCue.Glance, Sample(due), "按档位主动关注");
                Eq(DailyGesture.ShyGlance, b.DailyPose?.Kind, "偷偷看");
                b.ObserveAttention(s, due + 100, (195, 150), 0);
                for (int i = 0; i < 4; i++) b.Step(100, world, s.Mode, false, false, clips);
                Eq(AttentionCue.Noticed, b.ObserveAttention(s, due + 400, (195, 150), 0), "被发现");
                for (int i = 0; i < 3; i++) b.Step(100, world, s.Mode, false, false, clips);
                Eq(DailyGesture.HeadTilt, b.DailyPose?.Kind, "顺势歪头");
            }
        });

        Run("关注：切档、安静、隐藏重新计时，菜单期间消费机会，手动点播保留", () =>
        {
            var s = new PetSettings { Parking = ParkingMode.StandInPlace };
            var b = Stand(s);
            AttentionCue Sample(long t, bool blocked = false) => b.ObserveAttention(s, t, null, 0, blocked);
            Sample(0);
            s.Attention = AttentionFrequency.Frequent;
            Eq(AttentionCue.None, Sample(480000), "切档");
            s.Mode = CompanionMode.Quiet;
            Sample(650000);
            s.Mode = CompanionMode.Lively;
            Eq(AttentionCue.None, Sample(660000), "切回");
            b.SuspendAttention();
            Eq(AttentionCue.None, Sample(900000), "重显");
            Eq(AttentionCue.None, Sample(1080000, true), "打开菜单");
            Eq(AttentionCue.None, Sample(1080120), "关闭菜单");
            True(b.PlayDaily(DailyGesture.Greet), "可手动挥手");
        });

        Run("关注：空闲满十分钟恢复操作只回应一次，久别时挥手，入睡、重显和采样失败不补发", () =>
        {
            var s = new PetSettings { Parking = ParkingMode.StandInPlace };
            foreach (var reason in new[] { "短暂", "门槛", "久别", "睡觉", "隐藏", "失败", "忙碌", "就寝" })
            {
                var b = Stand(s);
                long idle = reason switch { "短暂" => 599999, "门槛" => 600000, _ => 1800000 };
                Eq(AttentionCue.None, b.ObserveAttention(s, 0, null, 0), "初次显示");
                Eq(AttentionCue.None, b.ObserveAttention(s, idle, null, idle), "静止期间");
                if (reason == "睡觉") b.EnterSleep();
                if (reason == "隐藏") b.SuspendAttention();
                if (reason == "失败") b.ObserveAttention(s, idle + 20, null, null);
                if (reason == "忙碌") b.NotifyOneShotStarted(PetActionState.ReadBook);
                if (reason == "就寝") b.UpdateClock(s, morning.AddHours(-7), idle);
                var result = b.ObserveAttention(s, idle + 120, null, 10);
                bool welcome = reason is "门槛" or "久别";
                Eq(welcome ? AttentionCue.Welcome : AttentionCue.None, result, reason);
                if (reason == "门槛") Eq(DailyGesture.HeadTilt, b.DailyPose?.Kind, "短暂回应");
                if (reason == "久别") Eq(DailyGesture.Greet, b.DailyPose?.Kind, "久别挥手");
                if (reason == "睡觉") Eq(PetBehaviorPhase.Sleep, b.Phase, "不惊醒");
                if (reason == "忙碌") Eq(PetBehaviorPhase.Activity, b.Phase, "不中断");
                Eq(AttentionCue.None, b.ObserveAttention(s, idle + 250, null, 30), "不要重复回应");
            }
        });

        Run("关注：安静、穿透、关闭跟随、手动接管及忙碌时不插入歪头，不事后补播", () =>
        {
            foreach (var reason in new[] { "安静", "穿透", "跟随", "读书", "拖动", "睡觉", "隐藏", "摸头", "悬停" })
            {
                var s = new PetSettings { Parking = reason == "悬停" ? ParkingMode.FreeHover : ParkingMode.StandInPlace };
                var b = Stand(s);
                b.ObserveAttention(s, 0, (900, 150));
                b.ObserveAttention(s, 200, (195, 150));
                switch (reason)
                {
                    case "安静": s.Mode = CompanionMode.Quiet; break;
                    case "穿透": s.ClickThroughEnabled = true; break;
                    case "跟随": s.GazeFollowEnabled = false; break;
                    case "读书": b.NotifyOneShotStarted(PetActionState.ReadBook); break;
                    case "拖动": b.BeginDrag(100, 60); break;
                    case "睡觉": b.EnterSleep(); break;
                    case "隐藏": b.SuspendAttention(); break;
                    case "摸头": b.Personality.Pat(500); break;
                }
                var phase = b.Phase;
                Eq(AttentionCue.None, b.ObserveAttention(s, 1800, (195, 150)), reason);
                Eq(phase, b.Phase, "原动作不中断");
                s.Mode = CompanionMode.Lively;
                s.ClickThroughEnabled = false;
                s.GazeFollowEnabled = true;
                Eq(AttentionCue.None, b.ObserveAttention(s, 4000, (195, 150)), "不补播 " + reason);
            }
        });

        Run("关注：右上角快速路过、停驻抖动不反复回应，缩放后仍可重新靠近", () =>
        {
            foreach (double scale in new[] { .5, 1, 2 })
            {
                var s = new PetSettings { Parking = ParkingMode.StandInPlace };
                var b = Stand(s, scale);
                void Mouse(long ms, double distance)
                {
                    b.UpdateClock(s, morning.AddMilliseconds(ms), ms);
                    b.ObserveAttention(s, ms, (b.Body.CenterX + distance * b.Body.Width, 60 + 104 * scale));
                }
                Mouse(0, 2);
                Mouse(200, .3);
                Mouse(400, 2);
                Mouse(2000, 2);
                True(b.DailyPose == null, "经过不打扰");
                Mouse(2200, .4);
                Mouse(3100, .3);
                True(b.DailyPose == null, "不到一秒");
                Mouse(3600, .3);
                Eq(DailyGesture.HeadTilt, b.DailyPose?.Kind, "停留后歪头");
                for (int i = 0; i < 30; i++) b.Step(100, world, s.Mode, false, false, clips);
                Mouse(7000, 2);
                Mouse(7300, .3);
                Mouse(8900, .3);
                True(b.DailyPose == null, "明显回应有间隔");
                Mouse(71000, .8);
                Mouse(71500, .45);
                Mouse(73500, .3);
                True(b.DailyPose == null, "停留和边界抖动不重触发");
                Mouse(74000, 2);
                Mouse(74500, .4);
                Mouse(76000, .4);
                Eq(DailyGesture.HeadTilt, b.DailyPose?.Kind, "离开后可以重新靠近");
            }
        });
    }
}
