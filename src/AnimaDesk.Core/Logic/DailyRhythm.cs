using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Logic;

/// <summary>本地时间决定一天的起伏，近期活动只影响本次运行，不保存行为记录。</summary>
internal sealed class DailyRhythm
{
    private double _sleepiness;
    private double _fatigue;
    internal bool Started { get; private set; }
    internal double Drowsiness => Math.Clamp(_sleepiness + .3 * _fatigue, 0, 1);

    internal void UpdateClock(DateTime local)
    {
        Started = true;
        double hour = local.Hour + local.Minute / 60.0;
        // 早上逐渐清醒，午后有一段浅低谷，傍晚起慢慢放松。午夜两侧连续。
        _sleepiness = hour switch
        {
            < 6 => 1,
            < 9 => (9 - hour) / 3,
            < 12 => 0,
            < 16 => .50 * (1 - Math.Abs(hour - 14) / 2),
            < 19 => 0,
            _ => (hour - 19) / 5
        };
    }

    internal void Advance(PetBehaviorPhase phase, double dtMs)
    {
        if (!Started) return;
        // 以一分钟为单位。飞行最耗精力，学习较慢，空闲与熟睡能恢复。
        double rate = phase switch
        {
            PetBehaviorPhase.Fly => .15,
            PetBehaviorPhase.Walk => .10,
            PetBehaviorPhase.Activity => .05,
            PetBehaviorPhase.Idle or PetBehaviorPhase.Sit => -.04,
            PetBehaviorPhase.Sleep => -.15,
            _ => 0
        };
        _fatigue = Math.Clamp(_fatigue + rate * dtMs / 60_000, 0, 1);
    }
}
