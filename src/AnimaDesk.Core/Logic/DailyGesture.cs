namespace AnimaDesk.Core.Logic;

internal enum DailyGesture
{
    TailPeek, WingStretch, DrowsyNod,
    SlowBlink, HeadTilt, ShyGlance, TailSway, WingFlick,
    WeightShift, CuffTidy, BodyStretch, EyeRub
}

internal readonly record struct DailyPose(DailyGesture Kind, double Seconds, double Strength)
{
    internal static double DurationMs(DailyGesture kind) => kind switch
    {
        DailyGesture.TailPeek => 2950,
        DailyGesture.WingStretch => 2620,
        DailyGesture.DrowsyNod => 3550,
        DailyGesture.SlowBlink => 1600,
        DailyGesture.HeadTilt => 2350,
        DailyGesture.ShyGlance => 2100,
        DailyGesture.TailSway => 2400,
        DailyGesture.WingFlick => 1450,
        DailyGesture.WeightShift => 2950,
        DailyGesture.CuffTidy => 3250,
        DailyGesture.BodyStretch => 3650,
        DailyGesture.EyeRub => 3250,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
