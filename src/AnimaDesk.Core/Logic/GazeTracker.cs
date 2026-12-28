using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Logic;

/// <summary>
/// 一次眼神跟随计算的结果。
/// </summary>
/// <param name="IsLooking">是否正在注视鼠标（死区 / 超距 / 无方向时为 false）。</param>
/// <param name="Frame">应显示的精灵图网格坐标（不注视时为中性帧）。</param>
/// <param name="AngleDeg">鼠标相对角色的时钟方位角（0°=正上，顺时针；不注视时为 null）。</param>
/// <param name="DirectionIndex">命中的方向在原始 directions 列表中的下标（不注视时为 -1）。</param>
public readonly record struct GazeResult(bool IsLooking, GridCoord Frame, double? AngleDeg, int DirectionIndex);

/// <summary>
/// 16 方向眼神跟随计算器：把屏幕坐标增量映射到最近的方向帧，
/// 并通过「扇区滞回 + 最短保持时间」双重防抖，彻底消除边界与跨零点抖动。
/// 坐标系约定（屏幕坐标：向右为 +X，向下为 +Y）：
/// 0°=正上、90°=正右、180°=正下、270°=正左。
/// </summary>
public sealed class GazeTracker
{
    private readonly IReadOnlyList<LookDirectionSpec> _directions;
    private readonly GridCoord _neutralFrame;
    private readonly double _deadzoneRadius;
    private readonly double _maxLookDistance;
    private readonly double _hysteresisDeg;
    private readonly double _minHoldMs;

    // 按角度升序排列后的方向信息（_origIndex 保存其在原始列表中的下标）。
    private readonly double[] _angles;
    private readonly int[] _origIndex;
    private readonly double[] _halfWidth;

    // 当前锁定的方向（_angles 中的下标），-1 表示尚未锁定。
    private int _lockedPos = -1;
    // 自上次切换方向以来累计的毫秒数，用于 minHoldMs 防抖。
    private double _msSinceSwitch;

    /// <summary>
    /// 构造眼神跟随计算器。
    /// </summary>
    /// <param name="directions">方向表（可为空，空时始终返回不注视）。</param>
    /// <param name="neutralFrame">不注视时回退的中性帧。</param>
    /// <param name="deadzoneRadius">死区半径：距离小于该值视为不注视。</param>
    /// <param name="maxLookDistance">最大注视距离：距离大于该值视为不注视。</param>
    /// <param name="hysteresisDeg">滞回角度：锁定方向可额外容忍的角距。</param>
    /// <param name="minHoldMs">最短保持时间：切换后至少保持这么久才允许再次切换。</param>
    public GazeTracker(
        IReadOnlyList<LookDirectionSpec> directions,
        GridCoord neutralFrame,
        double deadzoneRadius = 28.0,
        double maxLookDistance = double.PositiveInfinity,
        double hysteresisDeg = 6.0,
        double minHoldMs = 45.0)
    {
        _directions = directions ?? throw new ArgumentNullException(nameof(directions));
        _neutralFrame = neutralFrame;
        _deadzoneRadius = deadzoneRadius;
        _maxLookDistance = maxLookDistance;
        _hysteresisDeg = hysteresisDeg;
        _minHoldMs = minHoldMs;

        int n = _directions.Count;
        _origIndex = Enumerable.Range(0, n).OrderBy(i => _directions[i].AngleDeg).ToArray();
        _angles = new double[n];
        _halfWidth = new double[n];
        for (int p = 0; p < n; p++)
            _angles[p] = _directions[_origIndex[p]].AngleDeg;

        // 每个方向的「半扇区宽度」取其到相邻方向角距的一半（均匀 16 方向时即 11.25°）。
        if (n == 1)
        {
            _halfWidth[0] = 180.0;
        }
        else
        {
            for (int p = 0; p < n; p++)
            {
                double prev = _angles[(p - 1 + n) % n];
                double next = _angles[(p + 1) % n];
                double gapPrev = CircularDistance(_angles[p], prev);
                double gapNext = CircularDistance(_angles[p], next);
                _halfWidth[p] = Math.Min(gapPrev, gapNext) / 2.0;
            }
        }
    }

    /// <summary>
    /// 输入鼠标相对角色的屏幕坐标增量与帧间隔，返回本帧应呈现的注视结果。
    /// </summary>
    public GazeResult Update(double deltaX, double deltaY, double elapsedMs)
    {
        // 非法输入或距离越界：重置锁定并回退中性帧。
        if (double.IsNaN(deltaX) || double.IsNaN(deltaY))
        {
            Reset();
            return NotLooking();
        }

        double distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
        if (_angles.Length == 0 || double.IsNaN(distance) ||
            distance < _deadzoneRadius || distance > _maxLookDistance)
        {
            Reset();
            return NotLooking();
        }

        // 累计保持时间（仅累加合法的正值帧间隔）。
        if (!double.IsNaN(elapsedMs) && !double.IsInfinity(elapsedMs) && elapsedMs > 0)
            _msSinceSwitch += elapsedMs;

        // 时钟方位角：0°=正上，顺时针增长，跨零点环绕。
        double angle = (Math.Atan2(deltaX, -deltaY) * 180.0 / Math.PI + 360.0) % 360.0;

        int nearest = FindNearest(angle);
        int chosen;
        if (_lockedPos >= 0)
        {
            double distToLock = CircularDistance(angle, _angles[_lockedPos]);
            bool withinHysteresis = distToLock < _halfWidth[_lockedPos] + _hysteresisDeg;
            bool holdNotExpired = _msSinceSwitch < _minHoldMs;
            // 仍在滞回带内、或最短保持时间未到：维持锁定，防止边界 / 跨零点抖动。
            chosen = (withinHysteresis || holdNotExpired) ? _lockedPos : nearest;
        }
        else
        {
            chosen = nearest;
        }

        if (chosen != _lockedPos)
        {
            _lockedPos = chosen;
            _msSinceSwitch = 0;
        }

        int orig = _origIndex[chosen];
        return new GazeResult(true, _directions[orig].ToCoord(), angle, orig);
    }

    /// <summary>
    /// 清空当前锁定与保持计时（例如角色被拖动、鼠标离开窗口时调用）。
    /// </summary>
    public void Reset()
    {
        _lockedPos = -1;
        _msSinceSwitch = 0;
    }

    private GazeResult NotLooking() => new(false, _neutralFrame, null, -1);

    // 按圆周最短角距寻找最近方向；角距相等时优先维持当前锁定，保证稳定。
    private int FindNearest(double angle)
    {
        int best = _lockedPos;
        double bestDist = _lockedPos >= 0
            ? CircularDistance(angle, _angles[_lockedPos])
            : double.MaxValue;

        for (int p = 0; p < _angles.Length; p++)
        {
            if (p == _lockedPos)
                continue;
            double d = CircularDistance(angle, _angles[p]);
            if (d < bestDist)
            {
                bestDist = d;
                best = p;
            }
        }

        return best;
    }

    // 两个角度之间的圆周最短角距（0..180），天然处理 359° <-> 1° 跨零点环绕。
    private static double CircularDistance(double a, double b)
    {
        double d = Math.Abs(a - b) % 360.0;
        return d > 180.0 ? 360.0 - d : d;
    }
}
