using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Logic;

/// <summary>
/// 桌宠自主行为大脑：纯逻辑状态机，统一物理屏幕像素坐标。
/// 负责站立停靠、跨双屏无缝散步、重力下落与失足自动扑翅接住、主动扑翅飞行、
/// 拖拽甩手物理，以及活泼 / 安静双模式的自主决策。
/// 与渲染和动画播放彻底解耦：WPF 主窗每帧调用 Step，按返回的 BehaviorStepResult
/// 移动窗口并切换动画；拖拽与一次性互动通过 BeginDrag / UpdateDrag / EndDrag /
/// NotifyOneShotStarted / NotifyOneShotCompleted 通知大脑。
/// </summary>
public sealed class AutonomousPetBrain
{
    /// <summary>脚底高度比例，与 PetBodyState.FootY 严格一致：站立时 Top = surface.TopY - Height * FootRatio。</summary>
    public const double FootRatio = 0.965;

    private const double MaxStepMs = 100.0;        // 单帧最大步长，防卡顿穿模
    private const double Gravity = 1350.0;         // 重力加速度 px/s²
    private const double WalkSpeed = 175.0;        // 散步速度 px/s
    private const double FallToWingMs = 220.0;     // 持续下落超过此时长自动扑翅
    private const double FallToWingVy = 340.0;     // 竖直速度达到此值自动扑翅
    private const double GlideVy = 160.0;          // 扑翅缓冲后的温柔滑翔下降速度
    private const double MaxThrowSpeed = 900.0;    // 甩手速度钳制上限
    private const double GentleLandSpeed = 300.0;  // 松手直接吸附落台的速度上限
    private const double SnapTolerance = 16.0;     // 松手时脚底贴近平台的吸附容差
    private const double CrossGapMax = 32.0;       // 跨屏相邻地面允许的最大间隙
    private const double CrossHeightMax = 160.0;   // 跨屏相邻地面允许的最大高度差
    private const double FallCrossTolerance = 14.0;// 下落穿越平台顶面的上一帧容差
    private const double MinFlyDistance = 220.0;   // 主动飞行落点的最小距离
    private const double FlySpeed = 420.0;         // 飞行平均水平速度（用于估算时长）

    private static readonly PetActionState[] LivelyEmotes =
        { PetActionState.Think, PetActionState.Review, PetActionState.WaitConfirm, PetActionState.Jump, PetActionState.Wave };

    private readonly Random _random;

    private double _left;
    private double _top;
    private double _width;
    private double _height;
    private double _vx;
    private double _vy;
    private long? _perchedId;
    private PetBehaviorPhase _phase = PetBehaviorPhase.Idle;
    private bool _facingRight = true;
    private CompanionMode _lastMode = CompanionMode.Lively;
    private PetActionState _currentAnim = PetActionState.Idle;

    private double _decisionMs;   // Idle 自主决策倒计时
    private double _fallMs;       // Fall 阶段已下落时长
    private double _walkTargetX;  // 散步目标中心 X
    private int _walkDir;         // 散步方向（+1 右 / -1 左）
    private PetActionState _emoteState; // 当前 Emote 动作
    private double _emoteMs;      // Emote 剩余时长（安全超时，外部播完会提前通知）

    // 飞行插值参数
    private PerchSurface _flyTarget;
    private double _flyTargetX;
    private double _flyStartX;
    private double _flyStartFootY;
    private double _flyTargetFootY;
    private double _flyMs;
    private double _flyDuration;
    private double _flyArc;

    // 上一帧停靠平台的位置（用于检测窗口平移并跟随）
    private double _prevPerchLeft;
    private double _prevPerchTopY;

    // 当前帧世界总工作区包围盒（Step 开始时刷新）
    private double _minX, _minY, _maxX, _maxY;

    /// <summary>身体实时位置、尺寸、速度与停靠平台快照。</summary>
    public PetBodyState Body => new(_left, _top, _width, _height, _vx, _vy, _perchedId);

    /// <summary>当前行为阶段。</summary>
    public PetBehaviorPhase Phase => _phase;

    /// <summary>当前朝向（true 朝右）。</summary>
    public bool FacingRight => _facingRight;

    /// <summary>
    /// 构造大脑。非法尺寸（NaN / Infinity / 非正）回退默认 192x208，非法位置回退 0。
    /// </summary>
    /// <param name="initialLeft">初始左上角物理 X。</param>
    /// <param name="initialTop">初始左上角物理 Y。</param>
    /// <param name="width">身体宽度（物理像素）。</param>
    /// <param name="height">身体高度（物理像素）。</param>
    /// <param name="random">随机源；为 null 时内部新建，测试可注入确定性随机源。</param>
    public AutonomousPetBrain(double initialLeft, double initialTop, double width, double height, Random? random = null)
    {
        _left = Sanitize(initialLeft, 0.0);
        _top = Sanitize(initialTop, 0.0);
        _width = SanitizePositive(width, 192.0);
        _height = SanitizePositive(height, 208.0);
        _random = random ?? new Random();
        _decisionMs = RollIdleInterval(CompanionMode.Lively);
    }

    /// <summary>
    /// 同步身体几何（首次就位或缩放后对齐）。若当前正停靠在可用平台上，
    /// 保持脚底紧贴该平台顶面并把水平中心钳制在平台内。
    /// </summary>
    public void SyncBodyGeometry(double left, double top, double width, double height, WorldSnapshot world, bool windowPerchEnabled)
    {
        _left = Sanitize(left, _left);
        _top = Sanitize(top, _top);
        _width = SanitizePositive(width, _width);
        _height = SanitizePositive(height, _height);

        if (!IsGrounded() || _perchedId is not long id)
            return;

        var surfaces = AvailableSurfaces(world, windowPerchEnabled);
        var perch = FindById(surfaces, id);
        if (perch is null)
        {
            _perchedId = null; // 平台已不可用，解除绑定
            return;
        }

        var s = perch.Value;
        _top = s.TopY - _height * FootRatio;
        _left = ClampCenter(CenterX, s) - _width * 0.5;
        _prevPerchLeft = s.Left;
        _prevPerchTopY = s.TopY;
        _vx = 0.0;
        _vy = 0.0;
    }

    /// <summary>进入 Dragged：清空速度与平台绑定，记录抓起位置。</summary>
    public void BeginDrag(double left, double top)
    {
        _phase = PetBehaviorPhase.Dragged;
        _perchedId = null;
        _vx = 0.0;
        _vy = 0.0;
        _left = Sanitize(left, _left);
        _top = Sanitize(top, _top);
    }

    /// <summary>更新拖拽中位置，并记录柔和钳制后的甩手速度（|v| &lt;= 900 px/s）。</summary>
    public void UpdateDrag(double left, double top, double velocityX, double velocityY)
    {
        _left = Sanitize(left, _left);
        _top = Sanitize(top, _top);
        _vx = Math.Clamp(Sanitize(velocityX, 0.0), -MaxThrowSpeed, MaxThrowSpeed);
        _vy = Math.Clamp(Sanitize(velocityY, 0.0), -MaxThrowSpeed, MaxThrowSpeed);
    }

    /// <summary>
    /// 松手：若脚底刚好贴近某可用平台（容差 16px、水平在平台内且速度不大）则直接落台回 Idle；
    /// 否则带着甩手速度进入 Fall 重力下落。
    /// </summary>
    public void EndDrag(WorldSnapshot world, bool windowPerchEnabled)
    {
        var surfaces = AvailableSurfaces(world, windowPerchEnabled);
        double foot = FootY;
        double cx = CenterX;
        bool gentle = Math.Abs(_vx) <= GentleLandSpeed && Math.Abs(_vy) <= GentleLandSpeed;

        PerchSurface? best = null;
        double bestDist = double.MaxValue;
        if (gentle)
        {
            foreach (var s in surfaces)
            {
                if (!CenterInSurface(cx, s))
                    continue;
                double d = Math.Abs(foot - s.TopY);
                if (d <= SnapTolerance && d < bestDist)
                {
                    bestDist = d;
                    best = s;
                }
            }
        }

        if (best is not null)
            LandOn(best.Value);
        else
            EnterFall(_vx, _vy);
    }

    /// <summary>
    /// 外部一次性互动动作开始（轻点 / 右键 / 提醒）。若非 Dragged/Fall/WingCatch/Fly，
    /// 切入 Emote 并重置自主计时；动作播完由 NotifyOneShotCompleted 通知回 Idle。
    /// </summary>
    public void NotifyOneShotStarted(PetActionState state)
    {
        if (_phase is PetBehaviorPhase.Dragged or PetBehaviorPhase.Fall
            or PetBehaviorPhase.WingCatch or PetBehaviorPhase.Fly)
            return;
        EnterEmote(state, 6000.0); // 安全超时：外部若忘记通知完成也不会永远卡住
    }

    /// <summary>一次性动作播完：仅当前是 Emote 时切回 Idle 并重掷自主决策计时。</summary>
    public void NotifyOneShotCompleted()
    {
        if (_phase == PetBehaviorPhase.Emote)
            EnterIdle();
    }

    /// <summary>外部或测试直接命令扑翅飞往指定落脚点（进入 Fly）。</summary>
    public void ForceFlyTo(PerchSurface targetSurface, double targetCenterX)
    {
        StartFly(targetSurface, targetCenterX);
    }

    /// <summary>
    /// 核心单帧推进。对 NaN / Infinity / 非正 deltaMs 安全返回当前状态（不漂移不崩溃），
    /// 单帧步长钳制到 100ms。返回的 RequestedAnimation 仅在动作需要切换时给出。
    /// </summary>
    public BehaviorStepResult Step(double deltaMs, WorldSnapshot world, CompanionMode mode, bool windowPerchEnabled)
    {
        if (double.IsNaN(deltaMs) || double.IsInfinity(deltaMs) || deltaMs <= 0.0)
            return MakeResult(null, false);

        double dtMs = Math.Min(deltaMs, MaxStepMs);
        double dt = dtMs / 1000.0;
        _lastMode = mode;

        var surfaces = AvailableSurfaces(world, windowPerchEnabled);
        UpdateWorldBounds(world, surfaces);

        // 停靠平台同步与跟随（地面阶段）。平台消失或窗口开关关闭导致 WindowTop 被过滤时立即转入 Fall。
        if (IsGrounded() && _perchedId is long id)
            SyncPerch(surfaces, id);

        switch (_phase)
        {
            case PetBehaviorPhase.Idle:
                StepIdle(dtMs, surfaces);
                break;
            case PetBehaviorPhase.Walk:
                StepWalk(dt, surfaces);
                break;
            case PetBehaviorPhase.Emote:
                _emoteMs -= dtMs;
                if (_emoteMs <= 0.0)
                    EnterIdle();
                break;
            case PetBehaviorPhase.Fly:
                StepFly(dtMs, surfaces);
                break;
            case PetBehaviorPhase.Fall:
                StepFall(dtMs, dt, surfaces);
                break;
            case PetBehaviorPhase.WingCatch:
                StepWingCatch(dt, surfaces);
                break;
            case PetBehaviorPhase.Dragged:
                break; // 位置由 UpdateDrag 驱动，大脑不做物理推进
        }

        // 仅在动作状态需要切换时发出动画请求，避免每帧重启循环动画。
        PetActionState? desired = _phase switch
        {
            PetBehaviorPhase.Idle => PetActionState.Idle,
            PetBehaviorPhase.Walk => _walkDir >= 0 ? PetActionState.RunRight : PetActionState.RunLeft,
            PetBehaviorPhase.Emote => _emoteState,
            PetBehaviorPhase.Fly => PetActionState.DragHover,
            PetBehaviorPhase.WingCatch => PetActionState.DragHover,
            PetBehaviorPhase.Dragged => PetActionState.DragHover,
            _ => null // Fall 保持当前动画，进入 WingCatch 时再展开龙翼
        };

        if (desired is PetActionState anim && anim != _currentAnim)
        {
            _currentAnim = anim;
            return MakeResult(anim, true);
        }
        return MakeResult(null, false);
    }

    // ---------- 各阶段推进 ----------

    private void StepIdle(double dtMs, List<PerchSurface> surfaces)
    {
        _decisionMs -= dtMs;
        if (_decisionMs > 0.0)
            return;

        if (_lastMode == CompanionMode.Quiet)
        {
            // 安静模式：绝不主动 Walk / Fly，只极克制地偶尔播安静小动作。
            var quiet = _random.NextDouble() < 0.5 ? PetActionState.Think : PetActionState.Review;
            EnterEmote(quiet, 2000.0 + _random.NextDouble() * 1500.0);
            return;
        }

        double r = _random.NextDouble();
        if (r < 0.40)
        {
            if (!TryAutoWalk(surfaces))
                EnterEmote(PickLivelyEmote(), 1800.0 + _random.NextDouble() * 1600.0);
        }
        else if (r < 0.65)
        {
            EnterEmote(PickLivelyEmote(), 1800.0 + _random.NextDouble() * 1600.0);
        }
        else if (r < 0.87)
        {
            if (!TryAutoFly(surfaces) && !TryAutoWalk(surfaces))
                EnterEmote(PickLivelyEmote(), 1800.0 + _random.NextDouble() * 1600.0);
        }
        else
        {
            _decisionMs = RollIdleInterval(CompanionMode.Lively); // 继续待机一轮
        }
    }

    private void StepWalk(double dt, List<PerchSurface> surfaces)
    {
        if (_lastMode == CompanionMode.Quiet)
        {
            EnterIdle(); // 切安静模式立即平滑停步
            return;
        }

        var perch = _perchedId is long id ? FindById(surfaces, id) : null;
        if (perch is null)
        {
            EnterFall(0.0, 0.0);
            return;
        }
        var s = perch.Value;

        double move = WalkSpeed * dt * _walkDir;
        double newCenter = CenterX + move;
        bool handled = false;

        if (s.Kind == SurfaceKind.TaskbarFloor)
        {
            if (_walkDir > 0 && newCenter >= s.Right)
            {
                var next = FindAdjacentFloor(surfaces, s, +1);
                if (next is not null)
                {
                    TransferPerch(next.Value); // 无缝跨屏衔接，继续走向另一块屏的目标点
                    _left = newCenter - _width * 0.5;
                    handled = true;
                }
                else
                {
                    _left = ClampCenter(s.Right, s) - _width * 0.5;
                    EnterIdle();
                    handled = true;
                }
            }
            else if (_walkDir < 0 && newCenter <= s.Left)
            {
                var next = FindAdjacentFloor(surfaces, s, -1);
                if (next is not null)
                {
                    TransferPerch(next.Value);
                    _left = newCenter - _width * 0.5;
                    handled = true;
                }
                else
                {
                    _left = ClampCenter(s.Left, s) - _width * 0.5;
                    EnterIdle();
                    handled = true;
                }
            }
        }

        if (!handled)
        {
            _left += move;
            if (s.Kind == SurfaceKind.WindowTop)
            {
                double c = ClampCenter(CenterX, s);
                _left = c - _width * 0.5;
                if (c <= s.Left + 0.5 || c >= s.Right - 0.5)
                {
                    EnterIdle(); // 窗口上沿走到边界停下
                    handled = true;
                }
            }

            if (!handled && ((_walkDir > 0 && CenterX >= _walkTargetX) || (_walkDir < 0 && CenterX <= _walkTargetX)))
                EnterIdle(); // 到达目标点
        }

        _facingRight = _walkDir >= 0;
    }

    private void StepFall(double dtMs, double dt, List<PerchSurface> surfaces)
    {
        _fallMs += dtMs;
        _vy += Gravity * dt;
        _vx *= Math.Exp(-1.2 * dt); // 轻微水平阻尼

        double prevFoot = FootY;
        _left += _vx * dt;
        _top += _vy * dt;
        double newFoot = FootY;

        if (TryCrossLand(surfaces, prevFoot, newFoot))
            return;

        // 失足自动扑翅：持续下落超阈值或竖直速度过大仍未落地 -> 展开龙翼缓冲。
        if (_fallMs > FallToWingMs || _vy >= FallToWingVy)
            _phase = PetBehaviorPhase.WingCatch;
    }

    private void StepWingCatch(double dt, List<PerchSurface> surfaces)
    {
        // 竖直速度柔和缓冲至温柔滑翔下降。
        _vy += (GlideVy - _vy) * Math.Min(1.0, dt * 5.0);

        // 水平轻柔靠拢下方最近的安全平台；正下方有平台则直降，被拖出双屏则飞向最近地面。
        var safe = FindSafeLanding(surfaces, CenterX);
        double targetX = CenterInSurface(CenterX, safe) ? CenterX : ClampCenter(CenterX, safe);
        double desiredVx = Math.Clamp((targetX - CenterX) * 2.5, -420.0, 420.0);
        _vx += (desiredVx - _vx) * Math.Min(1.0, dt * 4.0);

        double prevFoot = FootY;
        _left += _vx * dt;
        _top += _vy * dt;
        double newFoot = FootY;

        if (TryCrossLand(surfaces, prevFoot, newFoot))
            return;

        // 终极兜底：已低于总工作区底边仍未落地，强制稳落在最近安全地面，绝不无限下坠。
        if (newFoot >= _maxY + 40.0)
        {
            _left = ClampCenter(CenterX, safe) - _width * 0.5;
            LandOn(safe);
        }
    }

    private void StepFly(double dtMs, List<PerchSurface> surfaces)
    {
        _flyMs += dtMs;

        // 目标窗口消失（或窗口停靠被关闭）：优雅重选安全地面落脚点继续落稳。
        if (FindById(surfaces, _flyTarget.SurfaceId) is null)
        {
            var ground = FindSafeLanding(surfaces, CenterX);
            StartFly(ground, CenterX);
        }

        double t = Math.Clamp(_flyMs / _flyDuration, 0.0, 1.0);
        double e = SmoothStep(t);
        double cx = Lerp(_flyStartX, _flyTargetX, e);
        double footY = Lerp(_flyStartFootY, _flyTargetFootY, e) - _flyArc * Math.Sin(Math.PI * t);

        // 限制不飞出总工作区顶边。
        double minFoot = _minY + _height * FootRatio;
        if (footY < minFoot)
            footY = minFoot;

        _left = cx - _width * 0.5;
        _top = footY - _height * FootRatio;
        _facingRight = _flyTargetX >= _flyStartX;

        if (t >= 1.0)
            LandOn(_flyTarget);
    }

    // ---------- 停靠平台同步 ----------

    private void SyncPerch(List<PerchSurface> surfaces, long id)
    {
        var perch = FindById(surfaces, id);
        if (perch is null)
        {
            EnterFall(0.0, 0.0); // 平台消失 / 窗口停靠关闭：解除绑定轻微下坠
            return;
        }
        var s = perch.Value;

        if (s.Kind == SurfaceKind.WindowTop)
        {
            // 窗口平移跟随：相对上一帧移动 (dx, dy) 时同步移动桌宠。
            _left += s.Left - _prevPerchLeft;
            _top += s.TopY - _prevPerchTopY;
        }

        // 中心滑出平台且无紧邻接续地面 -> 失足下坠。
        if (!CenterInSurface(CenterX, s))
        {
            int dir = CenterX >= (s.Left + s.Right) * 0.5 ? +1 : -1;
            var cont = FindAdjacentFloor(surfaces, s, dir);
            if (cont is null)
            {
                EnterFall(0.0, 0.0);
                return;
            }
            TransferPerch(cont.Value);
            s = cont.Value;
        }

        // 脚底紧贴平台顶面并钳制水平中心在平台内。
        _top = s.TopY - _height * FootRatio;
        _left = ClampCenter(CenterX, s) - _width * 0.5;
        _prevPerchLeft = s.Left;
        _prevPerchTopY = s.TopY;
        _vx = 0.0;
        _vy = 0.0;
    }

    // ---------- 状态切换 ----------

    private void EnterIdle()
    {
        _phase = PetBehaviorPhase.Idle;
        _vx = 0.0;
        _vy = 0.0;
        _decisionMs = RollIdleInterval(_lastMode);
    }

    private void EnterFall(double vx, double vy)
    {
        _phase = PetBehaviorPhase.Fall;
        _perchedId = null;
        _fallMs = 0.0;
        _vx = Sanitize(vx, 0.0);
        _vy = Sanitize(vy, 0.0);
    }

    private void EnterEmote(PetActionState state, double durationMs)
    {
        _phase = PetBehaviorPhase.Emote;
        _emoteState = state;
        _emoteMs = durationMs;
        _vx = 0.0;
        _vy = 0.0;
    }

    private void StartWalk(double targetX)
    {
        _walkTargetX = targetX;
        _walkDir = targetX >= CenterX ? +1 : -1;
        _facingRight = _walkDir >= 0;
        _phase = PetBehaviorPhase.Walk;
    }

    private void StartFly(PerchSurface target, double targetX)
    {
        targetX = ClampCenter(targetX, target);
        _flyTarget = target;
        _flyTargetX = targetX;
        _flyStartX = CenterX;
        _flyStartFootY = FootY;
        _flyTargetFootY = target.TopY;
        double dist = Math.Abs(targetX - _flyStartX);
        _flyDuration = Math.Clamp(dist / FlySpeed * 1000.0, 700.0, 2400.0);
        _flyArc = 45.0 + _random.NextDouble() * 40.0; // 中段向上轻抬 45~85px
        _flyMs = 0.0;
        _perchedId = null;
        _vx = 0.0;
        _vy = 0.0;
        _facingRight = targetX >= _flyStartX;
        _phase = PetBehaviorPhase.Fly;
    }

    private void TransferPerch(PerchSurface s)
    {
        _perchedId = s.SurfaceId;
        _top = s.TopY - _height * FootRatio;
        _prevPerchLeft = s.Left;
        _prevPerchTopY = s.TopY;
    }

    private void LandOn(PerchSurface s)
    {
        _perchedId = s.SurfaceId;
        _top = s.TopY - _height * FootRatio;
        _left = ClampCenter(CenterX, s) - _width * 0.5;
        _prevPerchLeft = s.Left;
        _prevPerchTopY = s.TopY;
        EnterIdle();
    }

    // ---------- 自主决策辅助 ----------

    private bool TryAutoWalk(List<PerchSurface> surfaces)
    {
        if (_perchedId is not long id)
            return false;
        var perch = FindById(surfaces, id);
        if (perch is null)
            return false;

        double target = ChooseWalkTarget(surfaces, perch.Value);
        if (Math.Abs(target - CenterX) < 40.0)
            return false;
        StartWalk(target);
        return true;
    }

    private bool TryAutoFly(List<PerchSurface> surfaces)
    {
        var candidates = new List<PerchSurface>();
        foreach (var s in surfaces)
        {
            bool eligible = s.Kind == SurfaceKind.WindowTop
                || (s.Kind == SurfaceKind.TaskbarFloor && s.SurfaceId != _perchedId);
            if (!eligible)
                continue;
            double sc = (s.Left + s.Right) * 0.5;
            if (Math.Abs(sc - CenterX) >= MinFlyDistance)
                candidates.Add(s);
        }
        if (candidates.Count == 0)
            return false;

        var pick = candidates[(int)(_random.NextDouble() * candidates.Count)];
        StartFly(pick, (pick.Left + pick.Right) * 0.5);
        return true;
    }

    // 沿当前连续可走走廊（含跨屏地面）选 160~560px 外的散步目标点。
    private double ChooseWalkTarget(List<PerchSurface> surfaces, PerchSurface start)
    {
        double left = start.Left, right = start.Right;
        var cur = start;
        while (FindAdjacentFloor(surfaces, cur, +1) is PerchSurface nextR)
        {
            right = Math.Max(right, nextR.Right);
            cur = nextR;
        }
        cur = start;
        while (FindAdjacentFloor(surfaces, cur, -1) is PerchSurface nextL)
        {
            left = Math.Min(left, nextL.Left);
            cur = nextL;
        }

        double minC = left + 2.0, maxC = right - 2.0;
        if (maxC < minC)
            (minC, maxC) = ((left + right) * 0.5, (left + right) * 0.5);

        double dist = 160.0 + _random.NextDouble() * 400.0;
        int dir = _random.NextDouble() < 0.5 ? -1 : +1;
        double target = Math.Clamp(CenterX + dir * dist, minC, maxC);
        if (Math.Abs(target - CenterX) < 80.0)
            target = Math.Clamp(CenterX - dir * dist, minC, maxC);
        return target;
    }

    private PetActionState PickLivelyEmote()
        => LivelyEmotes[(int)(_random.NextDouble() * LivelyEmotes.Length)];

    private double RollIdleInterval(CompanionMode mode)
        => mode == CompanionMode.Quiet
            ? 22000.0 + _random.NextDouble() * 18000.0
            : 4500.0 + _random.NextDouble() * 5000.0;

    // ---------- 几何与平台辅助 ----------

    private bool IsGrounded()
        => _phase is PetBehaviorPhase.Idle or PetBehaviorPhase.Walk or PetBehaviorPhase.Emote;

    private double CenterX => _left + _width * 0.5;
    private double FootY => _top + _height * FootRatio;

    private static bool CenterInSurface(double cx, PerchSurface s)
        => cx >= s.Left && cx <= s.Right;

    private static double ClampCenter(double cx, PerchSurface s)
        => s.Right >= s.Left ? Math.Clamp(cx, s.Left, s.Right) : (s.Left + s.Right) * 0.5;

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private static double SmoothStep(double t) => t * t * (3.0 - 2.0 * t);

    private static double Sanitize(double v, double fallback)
        => double.IsNaN(v) || double.IsInfinity(v) ? fallback : v;

    private static double SanitizePositive(double v, double fallback)
        => double.IsNaN(v) || double.IsInfinity(v) || v <= 0.0 ? fallback : v;

    private static List<PerchSurface> AvailableSurfaces(WorldSnapshot world, bool windowPerchEnabled)
    {
        var list = new List<PerchSurface>();
        foreach (var s in world.Surfaces)
        {
            if (!windowPerchEnabled && s.Kind != SurfaceKind.TaskbarFloor)
                continue;
            if (double.IsNaN(s.Left) || double.IsNaN(s.Right) || double.IsNaN(s.TopY) || s.Right < s.Left)
                continue;
            list.Add(s);
        }
        return list;
    }

    private static PerchSurface? FindById(List<PerchSurface> surfaces, long id)
    {
        foreach (var s in surfaces)
            if (s.SurfaceId == id)
                return s;
        return null;
    }

    // 查找与当前平台水平紧挨（间隙 <= 32px）且高度差 <= 160px 的相邻屏幕地面。
    private static PerchSurface? FindAdjacentFloor(List<PerchSurface> surfaces, PerchSurface cur, int dir)
    {
        PerchSurface? best = null;
        double bestKey = double.MaxValue;
        foreach (var s in surfaces)
        {
            if (s.Kind != SurfaceKind.TaskbarFloor || s.SurfaceId == cur.SurfaceId)
                continue;
            if (Math.Abs(s.TopY - cur.TopY) > CrossHeightMax)
                continue;

            double gap = dir > 0 ? s.Left - cur.Right : cur.Left - s.Right;
            if (gap < -8.0 || gap > CrossGapMax)
                continue;
            if (dir > 0 && s.Right <= cur.Right)
                continue;
            if (dir < 0 && s.Left >= cur.Left)
                continue;

            double key = Math.Abs(gap);
            if (key < bestKey)
            {
                bestKey = key;
                best = s;
            }
        }
        return best;
    }

    // 下落 / 滑翔中检测是否穿过某可用平台顶面，穿过即稳稳落地并绑定。
    private bool TryCrossLand(List<PerchSurface> surfaces, double prevFoot, double newFoot)
    {
        foreach (var s in surfaces.OrderBy(x => x.TopY))
        {
            if (!CenterInSurface(CenterX, s))
                continue;
            if (prevFoot <= s.TopY + FallCrossTolerance && newFoot >= s.TopY)
            {
                LandOn(s);
                return true;
            }
        }
        return false;
    }

    // 找水平中心正下方或最近的安全地面；无任何平台时用工作区底边兜底。
    private PerchSurface FindSafeLanding(List<PerchSurface> surfaces, double cx)
    {
        var floors = new List<PerchSurface>();
        foreach (var s in surfaces)
            if (s.Kind == SurfaceKind.TaskbarFloor)
                floors.Add(s);

        foreach (var f in floors)
            if (CenterInSurface(cx, f))
                return f;

        if (floors.Count > 0)
            return floors.OrderBy(f => DistToRange(cx, f.Left, f.Right)).First();
        if (surfaces.Count > 0)
            return surfaces.OrderBy(s => DistToRange(cx, s.Left, s.Right)).First();

        return new PerchSurface(long.MinValue, SurfaceKind.TaskbarFloor, _minX, _maxX, _maxY);
    }

    private static double DistToRange(double x, double left, double right)
        => x < left ? left - x : x > right ? x - right : 0.0;

    private void UpdateWorldBounds(WorldSnapshot world, List<PerchSurface> surfaces)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var w in world.WorkAreas)
        {
            minX = Math.Min(minX, w.Left);
            minY = Math.Min(minY, w.Top);
            maxX = Math.Max(maxX, w.Right);
            maxY = Math.Max(maxY, w.Bottom);
        }
        if (minX > maxX)
        {
            foreach (var s in surfaces)
            {
                minX = Math.Min(minX, s.Left);
                maxX = Math.Max(maxX, s.Right);
                minY = Math.Min(minY, s.TopY - 400.0);
                maxY = Math.Max(maxY, s.TopY);
            }
        }
        if (minX > maxX)
        {
            minX = 0.0; minY = 0.0; maxX = 1920.0; maxY = 1080.0;
        }
        _minX = minX; _minY = minY; _maxX = maxX; _maxY = maxY;
    }

    private BehaviorStepResult MakeResult(PetActionState? request, bool restart)
    {
        bool allow = _phase == PetBehaviorPhase.Idle;
        return new BehaviorStepResult(_left, _top, _phase, request, restart, allow, allow, _perchedId);
    }
}
