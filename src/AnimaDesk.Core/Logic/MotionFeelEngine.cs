using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Logic;

/// <summary>
/// 生命感微动引擎单帧输出的程序化变换（纯数据，WPF 层据此对精灵渲染做平移 / 缩放 / 旋转）。
/// OffsetX/OffsetY 单位物理像素，ScaleX/ScaleY 为相对基准缩放，RotationDeg 为顺时针角度。
/// </summary>
public readonly record struct MotionTransform(double OffsetX, double OffsetY, double ScaleX, double ScaleY, double RotationDeg);

/// <summary>
/// 程序化 2D 生命感物理微动引擎：纯数学、零 WPF 依赖，彻底消除硬切僵硬感。
/// 用一组二阶欠阻尼弹簧追踪各行为阶段的目标微动（呼吸律动、步行重心、飞行前倾、
/// 拖拽钟摆、下落拉伸），落地 / 摸头触发 Q 弹压扁脉冲再由弹簧自然回正。
/// 切换阶段只改变弹簧目标值，位移 / 速度连续，绝不跳变；输出严格钳制且绝不产生 NaN / Infinity。
/// </summary>
public sealed class MotionFeelEngine
{
    internal bool FlightIncludesHover { get; set; }
    private const double MaxStepMs = 50.0;      // 单帧步长钳制，防弹簧发散
    private const double SubStepMs = 1000.0 / 120.0; // 内部积分子步长，保证刚性弹簧稳定

    // 输出范围硬钳制（绝不越界、绝不发散）。
    private const double ScaleMin = 0.82, ScaleMax = 1.18;
    private const double RotLimit = 18.0;
    private const double OffsetLimit = 20.0;

    private readonly Spring _offsetX = new(0.0, 600.0, 0.85);
    private readonly Spring _offsetY = new(0.0, 600.0, 0.85);
    private readonly Spring _scaleX = new(1.0, 160.0, 0.55);
    private readonly Spring _scaleY = new(1.0, 160.0, 0.55);
    private readonly Spring _rotation = new(0.0, 110.0, 0.50);

    private double _breathMs; // 连续累积的律动相位计时（跨阶段不重置，保证切换平滑）

    /// <summary>构造一台处于默认静止状态 (0, 0, 1, 1, 0) 的微动引擎。</summary>
    public MotionFeelEngine()
    {
    }

    /// <summary>
    /// 触发一次落地 Q 弹缓冲脉冲：按冲击速度自动缩放压扁幅度
    /// （ScaleY 降到约 0.88~0.93、ScaleX 胀到约 1.05~1.09），随后由欠阻尼弹簧回正并轻微过冲。
    /// </summary>
    /// <param name="impactSpeed">落地竖直冲击速度 px/s（取绝对值参与缩放，非法值回退 300）。</param>
    public void TriggerLandingSquash(double impactSpeed = 300.0)
    {
        double speed = Math.Abs(Sanitize(impactSpeed, 300.0));
        ApplyLanding(speed, 1);
    }

    private void ApplyLanding(double speed, double weight)
    {
        double k = Math.Clamp(speed / 600.0, 0.0, 1.0); // 0~600px/s 线性映射压扁强度
        _scaleY.Pos += weight * (.93 - .05 * k - _scaleY.Pos);
        _scaleX.Pos += weight * (1.05 + .04 * k - _scaleX.Pos);
        _scaleY.Vel *= 1 - weight;
        _scaleX.Vel *= 1 - weight;
        _offsetY.Vel += 60 * k * weight;
    }

    /// <summary>
    /// 触发一次摸头 / 互动轻柔 Q 弹脉冲：轻压 ScaleY 到约 0.93、ScaleX 微胀，
    /// 并给竖直位移一个向上的小冲量形成微抬回弹，随后弹簧自然归位。
    /// </summary>
    public void TriggerPatBounce()
    {
        _scaleY.Pos = 0.93;
        _scaleY.Vel = 0.0;
        _scaleX.Pos = 1.03;
        _scaleX.Vel = 0.0;
        _offsetY.Vel = -60.0; // 微抬回弹
    }

    /// <summary>清空所有弹簧位移 / 速度，回到默认 (0, 0, 1, 1, 0) 并重置律动相位。</summary>
    public void Reset()
    {
        _offsetX.Reset(0.0);
        _offsetY.Reset(0.0);
        _scaleX.Reset(1.0);
        _scaleY.Reset(1.0);
        _rotation.Reset(0.0);
        _breathMs = 0.0;
    }

    /// <summary>
    /// 单帧推进微动引擎并输出当前变换。对 NaN / Infinity / 非正 deltaMs 安全返回当前变换；
    /// 单帧步长钳制到 50ms 防发散。justLanded 为 true 时自动按 |velocityY| 触发落地 Q 弹压扁。
    /// 各阶段目标微动均经弹簧平滑过渡，切换阶段绝不跳变；输出严格钳制且绝不产生 NaN / Infinity。
    /// </summary>
    /// <param name="deltaMs">帧增量毫秒。</param>
    /// <param name="phase">当前行为阶段（决定目标微动表现）。</param>
    /// <param name="velocityX">水平瞬时速度 px/s（驱动前倾 / 钟摆）。</param>
    /// <param name="velocityY">竖直瞬时速度 px/s（落地冲击缩放）。</param>
    /// <param name="justLanded">本帧是否刚落地（触发 Q 弹压扁脉冲）。</param>
    public MotionTransform Update(double deltaMs, PetBehaviorPhase phase, double velocityX, double velocityY, bool justLanded)
    {
        if (double.IsNaN(deltaMs) || double.IsInfinity(deltaMs) || deltaMs <= 0.0)
            return Snapshot();

        double dtMs = Math.Min(deltaMs, MaxStepMs);
        double dt = dtMs / 1000.0;
        velocityX = Sanitize(velocityX, 0.0);
        velocityY = Sanitize(velocityY, 0.0);

        if (justLanded)
        {
            // 平飞减速到零或鼠标轻放时没有冲击。保留当前呼吸相位，随垂直速度平滑增加缓冲。
            double impact = Math.Abs(velocityY);
            double fraction = Math.Min(1, impact / 160);
            ApplyLanding(impact, fraction * fraction * (3 - 2 * fraction));
        }

        _breathMs += dtMs;
        double t = _breathMs;

        // 各阶段目标微动（弹簧目标，切换时位移 / 速度连续，绝不跳变）。
        double targetOx = 0.0, targetOy = 0.0, targetSx = 1.0, targetSy = 1.0, targetRot = 0.0;
        switch (phase)
        {
            case PetBehaviorPhase.Idle:
            {
                double b = Math.Sin(Tau * t / 3600.0);   // 3.6 秒呼吸
                double sway = Math.Sin(Tau * t / 5400.0); // 5.4 秒极轻左右摇晃
                targetSy = 1.0 + 0.020 * b;
                targetSx = 1.0 - 0.013 * b;
                targetRot = 0.9 * sway;                 // ±0.9°，以脚底为轴，静止时不再像一张定格图
                targetOx = 1.4 * Math.Sin(Tau * t / 7200.0); // 7.2 秒极慢横向漂移
                break;
            }
            case PetBehaviorPhase.Sleep:
            {
                double b = Math.Sin(Tau * t / 5000.0); // 缓慢深沉 5.0 秒呼吸
                targetSy = 1.0 + 0.020 * b;
                targetSx = 1.0 - 0.012 * b;
                break;
            }
            case PetBehaviorPhase.Sit:
            {
                double b = Math.Sin(Tau * t / 3600.0); // 轻柔呼吸
                targetSy = 1.0 + 0.012 * b;
                targetSx = 1.0 - 0.008 * b;
                targetRot = 1.2 * Math.Sin(Tau * t / 4200.0); // 极微弱左右轻摇 ±1.2°
                break;
            }
            case PetBehaviorPhase.Activity:
            case PetBehaviorPhase.Emote:
            {
                double b = Math.Sin(Tau * t / 3600.0);
                targetSy = 1.0 + 0.012 * b;
                targetSx = 1.0 - 0.008 * b;
                break;
            }
            case PetBehaviorPhase.Walk:
            {
                // 原画已包含抬腿和落脚的高度变化，只让重心随实际速度前倾。
                targetRot = Math.Clamp(velocityX / 175.0 * 1.2, -1.2, 1.2);
                break;
            }
            case PetBehaviorPhase.Fly:
            case PetBehaviorPhase.WingCatch:
            {
                // 小翼图集已有身体起伏，平飞只留一点前倾，避免接管时大幅反摆。
                targetRot = FlightIncludesHover
                    ? 6 * Math.Tanh(velocityX / 420)
                    : Math.Clamp(velocityX * 0.026, -11.0, 11.0);
                if (!FlightIncludesHover)
                    targetOy = 6.0 * Math.Sin(Tau * t / 1800.0);
                break;
            }
            case PetBehaviorPhase.Dragged:
            {
                // 钟摆效果：随拖拽水平速度反向轻摆（钳制 ±14°），停手时弹簧自然回正。
                targetRot = FlightIncludesHover
                    ? -7 * Math.Tanh(velocityX / 480)
                    : Math.Clamp(-velocityX * 0.02, -14.0, 14.0);
                targetOx = Math.Clamp(-velocityX * 0.006, -5.0, 5.0); // 轻微水平滞后
                break;
            }
            case PetBehaviorPhase.Fall:
            {
                targetSy = 1.04; // 微弱竖直拉伸
                targetSx = 0.97;
                break;
            }
        }

        _offsetX.Target = targetOx;
        _offsetY.Target = targetOy;
        _scaleX.Target = targetSx;
        _scaleY.Target = targetSy;
        _rotation.Target = targetRot;

        // 子步积分，保证刚性弹簧在大步长下依旧稳定不发散。
        double remaining = dt;
        while (remaining > 1e-9)
        {
            double h = Math.Min(remaining, SubStepMs / 1000.0);
            _offsetX.Step(h);
            _offsetY.Step(h);
            _scaleX.Step(h);
            _scaleY.Step(h);
            _rotation.Step(h);
            remaining -= h;
        }

        GuardSprings();
        return Snapshot();
    }

    private const double Tau = 2.0 * Math.PI;

    // 内部安全钳制：即便极端输入也绝不发散；发现 NaN / Infinity 立即把该弹簧复位。
    private void GuardSprings()
    {
        _offsetX.Guard(-60.0, 60.0, 3000.0, 0.0);
        _offsetY.Guard(-60.0, 60.0, 3000.0, 0.0);
        _scaleX.Guard(0.5, 1.5, 12.0, 1.0);
        _scaleY.Guard(0.5, 1.5, 12.0, 1.0);
        _rotation.Guard(-60.0, 60.0, 1500.0, 0.0);
    }

    // 输出快照：严格钳制到合法范围，NaN / Infinity 回退默认值。
    private MotionTransform Snapshot()
    {
        return new MotionTransform(
            ClampSafe(_offsetX.Pos, -OffsetLimit, OffsetLimit, 0.0),
            ClampSafe(_offsetY.Pos, -OffsetLimit, OffsetLimit, 0.0),
            ClampSafe(_scaleX.Pos, ScaleMin, ScaleMax, 1.0),
            ClampSafe(_scaleY.Pos, ScaleMin, ScaleMax, 1.0),
            ClampSafe(_rotation.Pos, -RotLimit, RotLimit, 0.0));
    }

    private static double Sanitize(double v, double fallback)
        => double.IsNaN(v) || double.IsInfinity(v) ? fallback : v;

    private static double ClampSafe(double v, double min, double max, double fallback)
        => double.IsNaN(v) || double.IsInfinity(v) ? fallback : Math.Clamp(v, min, max);

    /// <summary>
    /// 单自由度二阶弹簧（半隐式欧拉积分）：a = k*(target - pos) - c*vel。
    /// 阻尼系数由刚度与阻尼比推导：c = 2*ζ*sqrt(k)，ζ&lt;1 为欠阻尼（带 Q 弹过冲）。
    /// </summary>
    private sealed class Spring
    {
        private readonly double _k;
        private readonly double _c;
        private readonly double _rest;

        public double Pos;
        public double Vel;
        public double Target;

        public Spring(double rest, double stiffness, double dampingRatio)
        {
            _rest = rest;
            _k = stiffness;
            _c = 2.0 * dampingRatio * Math.Sqrt(stiffness);
            Pos = rest;
            Target = rest;
            Vel = 0.0;
        }

        public void Step(double h)
        {
            double accel = _k * (Target - Pos) - _c * Vel;
            Vel += accel * h;
            Pos += Vel * h;
        }

        public void Reset(double rest)
        {
            Pos = rest;
            Vel = 0.0;
            Target = rest;
        }

        public void Guard(double posMin, double posMax, double velLimit, double fallback)
        {
            if (double.IsNaN(Pos) || double.IsInfinity(Pos) || double.IsNaN(Vel) || double.IsInfinity(Vel))
            {
                Reset(fallback);
                return;
            }
            Pos = Math.Clamp(Pos, posMin, posMax);
            Vel = Math.Clamp(Vel, -velLimit, velLimit);
        }
    }
}
