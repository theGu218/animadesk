namespace AnimaDesk.Core.Logic;

internal enum DailyGesture
{
    TailPeek, WingStretch, DrowsyNod,
    SlowBlink, HeadTilt, ShyGlance, TailSway, WingFlick,
    WeightShift, CuffTidy, BodyStretch, EyeRub, HappyHop,
    Greet, Droop, Notice, Think, Review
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
        DailyGesture.Greet => 2250, // 含发尾/尾巴 0.24s 的跟随收势
        DailyGesture.Droop => 2950,
        DailyGesture.Notice => 2050, // 含发尾/尾巴 0.24s 的跟随收势
        DailyGesture.Think => 3400, // 托腮思考：抬臂 0.52s、托腮停留到 2.56s、放手 3.12s、收势 3.4s
        DailyGesture.Review => 4700, // 左右张望：看左 → 转到右 → 回正，含发尾/尾巴跟随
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

    // ---- 挥手打招呼（Greet）与垂翅委屈（Droop）的共用曲线 ----
    // Greet：0~0.30s 抬臂 → 0.30~1.55s 挥手（周期 0.42s，手腕比肩慢约 1.1 弧度）→ 1.55~1.98s 放下。
    internal static double GreetRaise(double t) => Window(t, 0, .30, 1.55, 1.98);
    internal static double GreetEnvelope(double t) => Window(t, .30, .46, 1.38, 1.55);
    internal static double GreetPhase(double t) => 2 * Math.PI * Math.Max(0, t - .30) / .42;
    internal static double GreetSwing(double t) => GreetEnvelope(t) * Math.Sin(GreetPhase(t));
    internal static double GreetWrist(double t) => GreetEnvelope(t) * Math.Sin(GreetPhase(t) - 1.1);

    // Droop：0.08~0.58s 蔫下去 → 保持到 1.95s（期间极轻左右轻摇）→ 2.62s 前自己缓过来。
    internal static double DroopEnvelope(double t) => Window(t, .08, .58, 1.95, 2.62);
    internal static double DroopSway(double t) => DroopEnvelope(t) * Math.Sin((t - .58) * 5.2);

    // ---- 新消息提醒预演（Notice）----
    // 0~0.44s 挺直并轻抖翅膀 → 0.22~1.78s 歪头看向一侧，中间 0.66~1.42s 轻点两下头 → 1.78s 前回正。
    internal static double NoticePerk(double t) => Window(t, 0, .14, .22, .44);
    internal static double NoticeTilt(double t) => Window(t, .22, .52, 1.38, 1.78);
    internal static double NoticeBeat(double t) => Window(t, .66, .78, 1.28, 1.42) * Math.Sin((t - .64) * 11.0);

    // ---- 托腮思考（Think）----
    // 0~0.52s 右手抬到脸颊托住；0.14~2.40s 停留思考（头轻晃、偶尔慢眨）；2.20~2.62s 想到似地轻点一下头；
    // 2.56~3.12s 手放下，3.12s 后头先回正，发尾/尾巴在 3.4s 前收稳。
    internal static double ThinkRaise(double t) => Window(t, 0, .52, 2.56, 3.12);
    internal static double ThinkEnvelope(double t) => Window(t, .14, .62, 2.40, 2.94);
    internal static double ThinkRock(double t) => ThinkEnvelope(t) * Math.Sin((t - .64) * 2.6);
    internal static double ThinkAha(double t) => Window(t, 2.20, 2.36, 2.42, 2.62);

    // ---- 左右张望（Review）----
    // 先挺一下，望向画面左侧（0.50s 到位，停到 1.48s），1.70~2.12s 转到画面右侧并停到 3.12s，3.72s 前回正。
    // 视线比头早约 0.1s 到位。
    internal static double ReviewLeft(double t) => Window(t, .08, .50, 1.48, 1.92);
    internal static double ReviewRight(double t) => Window(t, 1.70, 2.12, 3.12, 3.72);
    internal static double ReviewPerk(double t) => Window(t, 0, .22, 3.40, 4.02);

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
