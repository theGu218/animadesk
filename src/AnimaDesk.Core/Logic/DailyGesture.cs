namespace AnimaDesk.Core.Logic;

internal enum DailyGesture { TailPeek, WingStretch, DrowsyNod }

internal readonly record struct DailyPose(DailyGesture Kind, double Seconds, double Strength)
{
    internal static double DurationMs(DailyGesture kind) => kind switch
    {
        DailyGesture.TailPeek => 2950,
        DailyGesture.WingStretch => 2620,
        DailyGesture.DrowsyNod => 3550,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
