namespace AnimaDesk.Core.Logic;

/// <summary>
/// 待机眨眼节奏控制器：桌宠处于普通睁眼 Idle 时，每隔 3.5~6.0 秒随机眨一次眼，
/// 约 15% 概率俏皮地快速连眨两下（最多 2 下，绝不无限连眨）。
/// 纯逻辑、与渲染和动画播放彻底解耦：调用方按当前状态决定 canBlink
/// （正在播 Blink / Wave、拖拽或眼神跟随时传 false），Tick 返回 true 时播放一次 PetActionState.Blink。
/// </summary>
public sealed class IdleBlinkController
{
    private readonly double _minIntervalMs;
    private readonly double _maxIntervalMs;
    private readonly double _doubleBlinkChance;
    private readonly double _doubleBlinkGapMs;
    private readonly Random _random;

    private double _remainingMs;       // 距下一次眨眼剩余的毫秒数
    internal double RemainingMs => _remainingMs;
    private bool _awaitingSecondBlink; // 是否正在等待连眨的第二下（连眨最多 2 次）

    /// <summary>
    /// 构造眨眼控制器。非法参数（NaN / Infinity / 非正数）自动回退默认值；
    /// minIntervalMs 大于 maxIntervalMs 时自动交换，doubleBlinkChance 钳制到 [0,1]。
    /// </summary>
    /// <param name="minIntervalMs">正常眨眼间隔下限（毫秒）。</param>
    /// <param name="maxIntervalMs">正常眨眼间隔上限（毫秒）。</param>
    /// <param name="doubleBlinkChance">首次眨眼后接快速第二下的概率。</param>
    /// <param name="doubleBlinkGapMs">连眨两下之间的短间隔（毫秒）。</param>
    /// <param name="random">随机源；为 null 时内部新建，测试可注入确定性随机源。</param>
    public IdleBlinkController(
        double minIntervalMs = 3500.0,
        double maxIntervalMs = 6000.0,
        double doubleBlinkChance = 0.15,
        double doubleBlinkGapMs = 190.0,
        Random? random = null)
    {
        _minIntervalMs = SanitizePositive(minIntervalMs, 3500.0);
        _maxIntervalMs = SanitizePositive(maxIntervalMs, 6000.0);
        if (_maxIntervalMs < _minIntervalMs)
            (_minIntervalMs, _maxIntervalMs) = (_maxIntervalMs, _minIntervalMs);

        _doubleBlinkChance = double.IsNaN(doubleBlinkChance) ? 0.15 : Math.Clamp(doubleBlinkChance, 0.0, 1.0);
        _doubleBlinkGapMs = SanitizePositive(doubleBlinkGapMs, 190.0);
        _random = random ?? new Random();
        _remainingMs = NextNormalInterval();
    }

    /// <summary>
    /// 推进眨眼计时。返回 true 表示调用方应立即触发一次 PetActionState.Blink。
    /// canBlink 为 false 时不触发：若正在等待连眨第二下则短间隔继续倒计时
    /// （保证第一下播完后第二下能自然衔接），否则暂停计时，避免回到 Idle 的瞬间连发。
    /// 对 NaN / Infinity / 非正的 deltaMs 安全返回 false 且不消耗倒计时。
    /// </summary>
    public bool Tick(double deltaMs, bool canBlink)
    {
        if (double.IsNaN(deltaMs) || double.IsInfinity(deltaMs) || deltaMs <= 0.0)
            return false;

        if (!canBlink)
        {
            if (_awaitingSecondBlink)
                _remainingMs = Math.Max(0, _remainingMs - deltaMs);
            return false;
        }

        _remainingMs -= deltaMs;
        if (_remainingMs > 0.0)
            return false;

        if (_awaitingSecondBlink)
        {
            // 连眨第二下落地：连眨结束，回到正常随机间隔，绝不允许第三下短间隔连发。
            _awaitingSecondBlink = false;
            _remainingMs = NextNormalInterval();
            return true;
        }

        // 概率为 0 时直接跳过随机判定，不消耗随机源（也便于确定性测试）
        if (_doubleBlinkChance > 0.0 && _random.NextDouble() < _doubleBlinkChance)
        {
            _awaitingSecondBlink = true;
            _remainingMs = _doubleBlinkGapMs;
        }
        else
        {
            _remainingMs = NextNormalInterval();
        }
        return true;
    }

    /// <summary>重置计时器为新的正常随机间隔 [minIntervalMs, maxIntervalMs]，并清除连眨标志。</summary>
    public void Reset()
    {
        _awaitingSecondBlink = false;
        _remainingMs = NextNormalInterval();
    }

    // 在 [minIntervalMs, maxIntervalMs] 内随机取下一次正常眨眼间隔。
    private double NextNormalInterval()
        => _minIntervalMs + _random.NextDouble() * (_maxIntervalMs - _minIntervalMs);

    // 非法（NaN / Infinity / 非正）参数回退默认值。
    private static double SanitizePositive(double value, double fallback)
        => double.IsNaN(value) || double.IsInfinity(value) || value <= 0.0 ? fallback : value;
}
