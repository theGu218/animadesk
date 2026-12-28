using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Logic;

/// <summary>
/// 单次注视判定结果。
/// </summary>
/// <param name="IsLooking">是否处于有效注视状态（死区 / 超距 / 正上方禁区 / 无方向时为 false）。</param>
/// <param name="Frame">应显示的精灵帧；未注视时为中性帧。</param>
/// <param name="AngleDeg">鼠标相对角色的时钟方位角（0°=正上，顺时针）；未注视时为 null。</param>
/// <param name="DirectionIndex">命中方向在 directions 中的索引；未注视时为 -1。</param>
public readonly record struct GazeResult(bool IsLooking, GridCoord Frame, double? AngleDeg, int DirectionIndex);

/// <summary>
/// 眼神跟随判定器：死区 / 超距过滤 + 正上方仰角柔和禁区 + 圆周最近方向选择
/// + 滞回与最短保持双重防抖 + 逐步顺滑转头（禁止跨越大缺口抄近路甩头）。
/// 屏幕坐标系约定：向右为 +X，向下为 +Y；0°=正上，90°=正右，180°=正下，270°=正左。
/// </summary>
public sealed class GazeTracker
{
    /// <summary>步进转头允许跨越的最大相邻角距（度）；超过它的缺口（如方向表顶部 90° 开口）禁止抄近路。</summary>
    private const double MaxStepGapDeg = 60.0;

    private readonly GridCoord _neutralFrame;
    private readonly double _deadzoneRadius;
    private readonly double _maxLookDistance;
    private readonly double _hysteresisDeg;
    private readonly double _minHoldMs;
    private readonly int _maxStepPerUpdate;
    private readonly double _topDeadConeHalfDeg;
    private readonly bool _hasTopDirection; // 方向表是否已含正上附近（禁区半角内）的方向

    private readonly double[] _angles;     // 各方向角（归一化到 [0,360)）
    private readonly GridCoord[] _frames;  // 各方向对应的精灵帧
    private readonly double[] _halfWidths; // 各方向的半扇区宽度

    private readonly int[] _order;         // 按角度升序排列的方向索引
    private readonly int[] _posOf;         // 每个方向索引在升序数组中的位置
    private readonly double[] _sortedGaps; // 升序相邻方向的角距（含末位绕回首位的缺口）

    private int _lockedIndex = -1; // 当前锁定的方向索引，-1 表示无锁定
    private double _holdMs;        // 自上次切换以来累计的毫秒数

    /// <summary>
    /// 构造眼神跟随判定器。全部参数带合理默认值，兼容既有命名参数调用。
    /// </summary>
    /// <param name="directions">角色包提供的注视方向表（时钟方位角）。</param>
    /// <param name="neutralFrame">未注视时回退的中性帧。</param>
    /// <param name="deadzoneRadius">死区半径（像素）：鼠标距角色小于它时不注视。</param>
    /// <param name="maxLookDistance">最大注视距离（像素）：超过它时不注视。</param>
    /// <param name="hysteresisDeg">滞回带附加角（度）：防止扇区边界来回抖动。</param>
    /// <param name="minHoldMs">每次方向切换（含顺滑步进的每一步）后的最短保持毫秒数。</param>
    /// <param name="maxStepPerUpdate">每次允许切换时最多沿方向表迈出的格数；1=逐格顺滑转头，&lt;=0=直接切换（旧行为）。</param>
    /// <param name="topDeadConeHalfDeg">正上方柔和禁区半角（度）：方向表缺少正上方向时，鼠标落在正上极高角内温和回退待机；0=禁用。</param>
    public GazeTracker(
        IReadOnlyList<LookDirectionSpec> directions,
        GridCoord neutralFrame,
        double deadzoneRadius = 36.0,
        double maxLookDistance = 540.0,
        double hysteresisDeg = 8.0,
        double minHoldMs = 130.0,
        int maxStepPerUpdate = 1,
        double topDeadConeHalfDeg = 22.0)
    {
        ArgumentNullException.ThrowIfNull(directions);

        _neutralFrame = neutralFrame;
        _deadzoneRadius = double.IsNaN(deadzoneRadius) ? 0.0 : deadzoneRadius;
        _maxLookDistance = double.IsNaN(maxLookDistance) ? double.PositiveInfinity : maxLookDistance;
        _hysteresisDeg = double.IsNaN(hysteresisDeg) ? 0.0 : hysteresisDeg;
        _minHoldMs = double.IsNaN(minHoldMs) ? 0.0 : minHoldMs;
        _maxStepPerUpdate = maxStepPerUpdate;
        _topDeadConeHalfDeg = double.IsNaN(topDeadConeHalfDeg) || topDeadConeHalfDeg < 0.0 ? 0.0 : topDeadConeHalfDeg;

        int n = directions.Count;
        _angles = new double[n];
        _frames = new GridCoord[n];
        _halfWidths = new double[n];
        _hasTopDirection = false;
        for (int i = 0; i < n; i++)
        {
            _angles[i] = NormalizeAngle(directions[i].AngleDeg);
            _frames[i] = directions[i].ToCoord();
            if (_topDeadConeHalfDeg > 0.0 && AngularDistance(_angles[i], 0.0) <= _topDeadConeHalfDeg)
                _hasTopDirection = true; // 角色包本身有正上方向时，禁区不生效，仍正常注视 0°
        }

        // 按角度升序建立索引映射与相邻角距表，供顺滑步进使用
        _order = Enumerable.Range(0, n).OrderBy(i => _angles[i]).ToArray();
        _posOf = new int[n];
        _sortedGaps = new double[n];
        for (int p = 0; p < n; p++)
            _posOf[_order[p]] = p;
        for (int p = 0; p < n; p++)
            _sortedGaps[p] = n <= 1 ? 360.0 : AngularDistance(_angles[_order[p]], _angles[_order[(p + 1) % n]]);

        // 按角度排序后，取相邻方向间隔的一半作为半扇区宽度（取两侧较小者，避免扇区重叠）
        for (int p = 0; p < n; p++)
        {
            int i = _order[p];
            if (n == 1)
            {
                _halfWidths[i] = 180.0; // 唯一方向覆盖整个圆周
                continue;
            }

            double prev = _angles[_order[(p - 1 + n) % n]];
            double next = _angles[_order[(p + 1) % n]];
            double gapPrev = AngularDistance(_angles[i], prev);
            double gapNext = AngularDistance(_angles[i], next);
            _halfWidths[i] = Math.Min(gapPrev, gapNext) / 2.0;
        }
    }

    /// <summary>清空当前锁定与保持计时。</summary>
    public void Reset()
    {
        _lockedIndex = -1;
        _holdMs = 0.0;
    }

    /// <summary>
    /// 根据鼠标相对角色的位移更新注视判定。elapsedMs 为距上次调用经过的毫秒数。
    /// </summary>
    public GazeResult Update(double deltaX, double deltaY, double elapsedMs)
    {
        double distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
        if (_angles.Length == 0 ||
            double.IsNaN(distance) || double.IsInfinity(distance) ||
            distance < _deadzoneRadius || distance > _maxLookDistance)
        {
            Reset(); // 未注视时彻底清除锁定，避免残留状态影响下次判定
            return new GazeResult(false, _neutralFrame, null, -1);
        }

        // 时钟方位角：0°=正上，90°=正右，180°=正下，270°=正左
        double angle = (Math.Atan2(deltaX, -deltaY) * 180.0 / Math.PI + 360.0) % 360.0;

        // 正上方仰角柔和禁区：方向表没有正上方向时，鼠标在正上极高角内温和回退待机，
        // 避免从 315° 猛甩到 45° 的抽搐；同时清除锁定，让鼠标离开禁区后从温和正面重新就近锁定。
        if (_topDeadConeHalfDeg > 0.0 && !_hasTopDirection && AngularDistance(angle, 0.0) < _topDeadConeHalfDeg)
        {
            Reset();
            return new GazeResult(false, _neutralFrame, null, -1);
        }

        int nearest = FindNearest(angle);

        // 累计保持计时（截断到 minHoldMs 上限，避免长时间运行后无限增长）
        double elapsed = double.IsNaN(elapsedMs) || elapsedMs < 0.0 ? 0.0 : elapsedMs;
        _holdMs = Math.Min(_holdMs + elapsed, _minHoldMs);

        if (_lockedIndex < 0)
        {
            _lockedIndex = nearest;
            _holdMs = 0.0;
        }
        else
        {
            double distToLocked = AngularDistance(angle, _angles[_lockedIndex]);
            bool withinHysteresis = distToLocked < _halfWidths[_lockedIndex] + _hysteresisDeg;
            bool stillHolding = _holdMs < _minHoldMs;
            if (!withinHysteresis && !stillHolding && nearest != _lockedIndex)
            {
                // 越过滞回带且保持期满才允许切换；切换时沿方向表逐格顺滑迈步，绝不瞬移甩头
                int nextPos = StepTowards(_posOf[_lockedIndex], _posOf[nearest]);
                _lockedIndex = _order[nextPos];
                _holdMs = 0.0; // 每一步都重新受 minHoldMs 约束，像真实平滑转头一样自然
            }
        }

        return new GazeResult(true, _frames[_lockedIndex], angle, _lockedIndex);
    }

    /// <summary>
    /// 从升序位置 fromPos 朝 targetPos 顺滑迈步：只走相邻角距不超过 MaxStepGapDeg 的真实路径，
    /// 两条环绕路径中取安全且步数更短者；每步最多移动 maxStepPerUpdate 格。
    /// 对于顶部有大于 60° 开口的非闭环方向表，禁止穿过缺口抄近路（宁可绕远也不猛甩）。
    /// </summary>
    private int StepTowards(int fromPos, int targetPos)
    {
        int n = _order.Length;
        if (fromPos == targetPos || n <= 1 || _maxStepPerUpdate <= 0)
            return targetPos; // 未启用步进（或无需移动）时保持直接切换的旧行为

        int forwardSteps = (targetPos - fromPos + n) % n;   // 沿升序前进所需步数
        int backwardSteps = n - forwardSteps;               // 沿升序后退所需步数
        bool forwardClear = IsPathClear(fromPos, forwardSteps, +1);
        bool backwardClear = IsPathClear(fromPos, backwardSteps, -1);

        int dir;
        int steps;
        if (forwardClear && backwardClear)
        {
            // 闭环方向表：两条路都安全，取步数更短者（平局取前进方向）
            if (forwardSteps <= backwardSteps) { dir = +1; steps = forwardSteps; }
            else { dir = -1; steps = backwardSteps; }
        }
        else if (forwardClear) { dir = +1; steps = forwardSteps; }
        else if (backwardClear) { dir = -1; steps = backwardSteps; }
        else
        {
            // 两条环绕路径都要穿过大缺口（方向表过于稀疏）：无安全步进路径，回退直接切换
            return targetPos;
        }

        int move = Math.Min(steps, _maxStepPerUpdate);
        return (fromPos + dir * move + n) % n;
    }

    /// <summary>检查从 fromPos 沿 dir 方向走 steps 格的路径上，每一段相邻角距是否都不超过 MaxStepGapDeg。</summary>
    private bool IsPathClear(int fromPos, int steps, int dir)
    {
        int n = _order.Length;
        for (int k = 0; k < steps; k++)
        {
            int gapIndex = dir > 0 ? (fromPos + k) % n : (fromPos - k - 1 + n) % n;
            if (_sortedGaps[gapIndex] > MaxStepGapDeg)
                return false;
        }
        return true;
    }

    /// <summary>按圆周最短角距选择最近方向（平局时取索引较小者）。</summary>
    private int FindNearest(double angle)
    {
        int best = 0;
        double bestDist = double.PositiveInfinity;
        for (int i = 0; i < _angles.Length; i++)
        {
            double d = AngularDistance(angle, _angles[i]);
            if (d < bestDist)
            {
                bestDist = d;
                best = i;
            }
        }
        return best;
    }

    /// <summary>圆周最短角距（0..180），天然支持 359° ↔ 1° 跨零点环绕。</summary>
    private static double AngularDistance(double a, double b)
    {
        double d = Math.Abs(a - b) % 360.0;
        return d > 180.0 ? 360.0 - d : d;
    }

    /// <summary>把任意角度归一化到 [0,360)。</summary>
    private static double NormalizeAngle(double angle) => ((angle % 360.0) + 360.0) % 360.0;
}
