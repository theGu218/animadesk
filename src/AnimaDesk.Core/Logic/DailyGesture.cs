namespace AnimaDesk.Core.Logic;

internal enum DailyGesture
{
    TailPeek, WingStretch, DrowsyNod,
    SlowBlink, HeadTilt, ShyGlance, TailSway, WingFlick,
    WeightShift, CuffTidy, BodyStretch, EyeRub, HappyHop
}

internal readonly record struct DailyPose(DailyGesture Kind, double Seconds, double Strength)
{
    internal double StretchProgress
    {
        get
        {
            double t = Math.Clamp(Seconds * 1000 / DurationMs(DailyGesture.BodyStretch), 0, 1);
            return t < .5 ? t * Strength : 1 - (1 - t) * Strength;
        }
    }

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
        DailyGesture.HappyHop => 1250,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    // ---- 开心跳（HappyHop）的整身腾空与挤压拉伸 ----
    // 以脚底为锚点，单位与渲染层 MotionScale / MotionTranslate 相同（100% 缩放下的逻辑像素）。
    // 只需改左边界即可整体提前或推迟：
    //   0.00 蓄力下蹲 → 0.18 起跳拔高 → 0.62 落地压扁 → 0.90 回弹过冲 → 1.18 收稳。
    internal const double HopHeightPx = 24.0;
    private const double HopAirStart = .18, HopAirEnd = .62;

    /// <summary>从 from 平滑升到 1（到 at 为 1）、保持到 hold 再平滑回到 0（到 until 为 0）的窗口。</summary>
    internal static double Window(double t, double from, double at, double hold, double until)
    {
        double Up(double v, double a, double b)
        {
            double u = Math.Clamp((v - a) / (b - a), 0, 1);
            return u * u * (3 - 2 * u);
        }
        return Up(t, from, at) * (1 - Up(t, hold, until));
    }

    /// <summary>腾空高度系数（0 落地，1 最高点），供渲染层翼翅与头发跟随使用。</summary>
    internal static double HopAirAt(double t) =>
        t > HopAirStart && t < HopAirEnd ? Math.Sin(Math.PI * (t - HopAirStart) / (HopAirEnd - HopAirStart)) : 0.0;

    private static double HopCrouch(double t) => Window(t, 0, .14, .16, .22);
    private static double HopStretch(double t) => Window(t, .18, .26, .30, .44);
    private static double HopLand(double t) => Window(t, .62, .69, .72, .96);
    private static double HopRebound(double t) => Window(t, .90, .99, 1.00, 1.18);

    private double HopWeight => Math.Clamp(Strength, 0.0, 1.0);

    /// <summary>脚底离地高度（逻辑像素，向上为正）。</summary>
    internal double HopLift => Kind == DailyGesture.HappyHop
        ? HopHeightPx * HopAirAt(Seconds) * HopWeight
        : 0.0;

    /// <summary>整身横向挤压系数（1 为原样）。与渲染层弹簧微动相乘。</summary>
    internal double HopScaleX
    {
        get
        {
            if (Kind != DailyGesture.HappyHop) return 1.0;
            double t = Seconds;
            double raw = (1 + .07 * HopCrouch(t)) * (1 - .045 * HopStretch(t))
                * (1 + .06 * HopLand(t)) * (1 - .015 * HopRebound(t));
            return 1 + (raw - 1) * HopWeight;
        }
    }

    /// <summary>整身纵向挤压系数（1 为原样）。蓄力与落地压扁，起跳拉伸，末尾轻微过冲。</summary>
    internal double HopScaleY
    {
        get
        {
            if (Kind != DailyGesture.HappyHop) return 1.0;
            double t = Seconds;
            double raw = (1 - .13 * HopCrouch(t)) * (1 + .07 * HopStretch(t))
                * (1 - .12 * HopLand(t)) * (1 + .03 * HopRebound(t));
            return 1 + (raw - 1) * HopWeight;
        }
    }
}
