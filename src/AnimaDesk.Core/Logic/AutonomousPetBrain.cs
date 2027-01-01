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
public sealed partial class AutonomousPetBrain
{
    /// <summary>脚底高度比例，与 PetBodyState.FootY 严格一致：站立时 Top = surface.TopY - Height * FootRatio。</summary>
    public const double FootRatio = 0.965;

    private const double MaxStepMs = 100.0;        // 单帧最大步长，防卡顿穿模
    private const int WakeTimeoutMs = 4200; // 跨图集倒放最多 96 格蜷尾原速 40ms/格 = 3840ms，留出两拍余量
    // 发出 Wake 请求的那一拍已扣时，播放器从下一拍才推进。再留一拍余量。
    internal const double WakePlaybackBudgetMs = WakeTimeoutMs - 2 * MaxStepMs;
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
    private const double FlySpeed = 420.0;         // 飞行平均速度（用于估算时长）
    private const double WalkAccelMs = 160.0;      // 起步柔和加速时长（50% 速升到 100% 速）
    private const double WalkDecelMs = 160.0;      // 从巡航匀减速到停稳所需时长
    private const double WalkStartSpeedRatio = 0.50; // 起步初始速度比例

    private readonly Random _random;

    private double _left;
    private double _top;
    private double _width;
    private double _height;
    private double _vx;
    private double _vy;
    private long? _perchedId;
    private long? _latestSurfaceId;
    private long? _previousSurfaceId;
    private ParkingMode _parkingMode;
    private bool _roamNearby;
    internal NearbyArea? Nearby { get; private set; }
    private bool _parked; // 手动放在空白处，只有开启探索或明确起飞才离开。
    private PetBehaviorPhase _phase = PetBehaviorPhase.Idle;
    private bool _facingRight = true;
    private CompanionMode _lastMode = CompanionMode.Lively;
    private PetActionState _currentAnim = PetActionState.Idle;

    private (int Min, int Max) _idleSeconds = PresetRange(ActivityFrequency.Moderate);
    private double _decisionMs;   // Idle 到下一次自主决策或已预留后续的倒计时
    private double _fallMs;       // Fall 阶段已下落时长
    private double _walkTargetX;  // 散步目标中心 X
    internal const double TurnBackDistance = 5;  // 余下这段距离时收拢双脚，开始回正。
    internal double WalkRemaining => _phase == PetBehaviorPhase.Walk ? Math.Abs(_walkTargetX - CenterX) : 0;
    internal bool RecordedWalkEnabled { get; set; }
    // 停步回正专用真实转身图集：左向 turn-left-v1.png、右向为它的镜像 turn-right-v1.png。
    // App 在图集可用时各自开启；未开启时该方向回正沿用 RecordedWalkFrame 的旧序列，时长与行为不变。
    internal bool RecordedTurnLeftEnabled { get; set; }
    internal bool RecordedTurnRightEnabled { get; set; }
    // 每个方向 32 格转身、32 格步态。每半圈迈一步，走完整数步再回正。
    private const double WalkTurnMs = 600;
    // 回正按原图格号倒序计时。两端缓入缓出，分区换向时减速，避免整段缓动反而加速中段。
    private static int WalkReturnFrameMs(int frame) => frame switch
    {
        31 => 40, // 接住最后一步
        30 => 22,
        >= 11 and <= 20 => 25, // 包含左侧第 78 → 77 格
        >= 1 and <= 4 => 25,   // 接回原画前放慢，50ms 内最多跨两格
        0 => 33,
        _ => 17
    };
    private static readonly int WalkReturnMs = Enumerable.Range(0, 32).Sum(WalkReturnFrameMs);
    // 双向真实转身图集各 128 格（左 turn-left-v1：0=停步姿势，与旧 walk 第 95 格逐像素相同；
    // 1=入场桥接；2..125=真实转身 124 帧；126/127=出场桥接回原画。右 turn-right-v1 为它整体镜像
    // 并重做出口桥接，第 0 格 == walk 第 31 格）。匀速 20ms/格、不抽帧，128 格 = 2.56 秒。
    private const int TurnReturnCells = 128;
    private const int TurnReturnFrameMs = 20;
    private static readonly int TurnReturnMs = TurnReturnCells * TurnReturnFrameMs;
    private double _stepLength, _walkDistance;
    private double? _returnMs;
    internal int? RecordedWalkFrame
    {
        get
        {
            if (_phase != PetBehaviorPhase.Walk || _stepLength <= 0) return null;
            int start = _walkDir > 0 ? 0 : 64;
            if (_returnMs is double back)
            {
                for (int frame = 31; frame > 0; frame--)
                {
                    back -= WalkReturnFrameMs(frame);
                    if (back < 0) return start + frame;
                }
                return start;
            }
            if (_walkMs < WalkTurnMs)
                return start + (int)(_walkMs * 32 / WalkTurnMs);

            int phase = (int)Math.Round(16 * _walkDistance / _stepLength) % 32;
            // 回正首格只与循环第 0 格配准。奇数步在双脚交叠处从 15 收到 0，
            // 仅替换终点这一格，途中换脚、困倦歇脚仍保留第 16 格。
            if (phase == 16 && WalkRemaining < _stepLength / 16) phase = 0;
            return start + 32 + phase;
        }
    }
    // 回正进行中的真实转身图集帧号（0..127）：左向取 turn-left-v1，右向取 turn-right-v1。
    // 匀速 20ms/格正向播放；旧序列仍由 RecordedWalkFrame 提供，作为图集缺失或加载失败时的回退。
    internal int? RecordedTurnFrame
    {
        get
        {
            if (_phase != PetBehaviorPhase.Walk || _stepLength <= 0) return null;
            if (_returnMs is not double back) return null;
            if (!(_walkDir < 0 ? RecordedTurnLeftEnabled : RecordedTurnRightEnabled)) return null;
            return Math.Min(TurnReturnCells - 1, (int)(back / TurnReturnFrameMs));
        }
    }
    // 正面转身权重。侧身走动和离开散步阶段时返回空，避免抢占拖拽等操作。
    internal double? TurnProgress
    {
        get
        {
            if (_phase != PetBehaviorPhase.Walk) return null;
            // 有侧看姿势的角色多留一小段转身时间，不改变脚下加速和收步距离。
            double progress = Math.Min(_walkMs / _turnMs, WalkRemaining / TurnBackDistance);
            return progress < 1 ? progress : null;
        }
    }
    private int _walkDir;         // 散步方向（+1 右 / -1 左）
    private PetActionState _emoteState; // 当前 Emote 动作
    private double _emoteMs;      // Emote 剩余时长（安全超时，外部播完会提前通知）

    // 自主乱飞开关与可用动画清单（按清单动态解锁新场景动作，有图就播、没图不空播）。
    private bool _allowRandomFlight = true;
    private IReadOnlySet<PetActionState>? _availableAnimations;

    private double _walkMs;       // Walk 已持续时长（用于起步柔和加速）
    private double _turnMs = WalkAccelMs;
    private double _cruiseSpeed = WalkSpeed;
    private double? _stopRemaining; // 困倦长途只在一个接触帧稍歇
    private double _resumeAtMs;
    private PetActionState _sleepStage;
    private double _yawnCooldownMs;
    private const double SeatTransitionMs = 320;
    private const double SeatDepth = .18;
    internal static double RequiredClearance(double height, IReadOnlySet<PetActionState>? animations)
        => height * (FootRatio - (animations?.Contains(PetActionState.SitDangle) == true ? SeatDepth : 0));
    private readonly HashSet<long> _seatedEdges = new();
    private bool NeedsSeat => _perchedId is long id && _seatedEdges.Contains(id);
    private double _seatProgress;
    private double _seatDrop;
    private bool _detachedWhileStudying;
    private double _sitMs;        // Sit（窗沿晃腿）剩余时长
    internal bool HoldingPose
    {
        get;
        set
        {
            field = value;
            if (value) CancelRoutine();
        }
    }
    internal bool DailyGesturesEnabled { get; set; }
    internal int FlightPreparationMs { get; set; }
    internal bool CanPlayDaily => DailyGesturesEnabled && !NeedsSeat &&
        !(_parked && _parkingMode == ParkingMode.FreeHover) &&
        _phase is PetBehaviorPhase.Idle or PetBehaviorPhase.Emote;
    private DailyGesture? _lastDaily;
    private DailyGesture? _queuedDaily;
    private double _dailyElapsed;
    private double _releaseMs;

    // 新动作沿用站立原画，独立计时。收势只改变关节权重，不快进眼睛和尾巴。
    internal DailyPose? DailyPose => _phase == PetBehaviorPhase.Emote &&
        _emoteState == PetActionState.Idle && _lastDaily is { } kind
        ? new(kind, _dailyElapsed / 1000, _queuedDaily == null ? 1 : SmoothStep(_emoteMs / _releaseMs))
        : null;

    // 正在学习或移动时也能感知点击，但不打断正在进行的动作。
    internal bool Poke(long now)
    {
        if (_phase is PetBehaviorPhase.Sleep or PetBehaviorPhase.Dragged) return false;
        RecordInteraction();
        var reaction = Personality.Poke(now, _random);
        return reaction is { } kind && (_phase == PetBehaviorPhase.Idle || DailyPose.HasValue) && PlayDaily(kind);
    }

    internal bool PlayDaily(DailyGesture kind)
    {
        CancelRoutine();
        if (!CanPlayDaily) return false;
        RecordInteraction();
        BlendDaily(kind);
        return true;
    }

    private void BlendDaily(DailyGesture kind)
    {
        if (DailyPose != null)
        {
            if (_queuedDaily == null)
                _releaseMs = _emoteMs = Math.Min(_emoteMs, 240);
            _queuedDaily = kind;
        }
        else StartDaily(kind);
    }

    private void StartDaily(DailyGesture kind)
    {
        _watching = false;
        _dailyElapsed = 0;
        _queuedDaily = null;
        _lastDaily = kind;
        _lastChoice = PetActionState.Idle;
        EnterEmote(PetActionState.Idle, Logic.DailyPose.DurationMs(kind));
    }

    // 垂翅委屈只用于手动点播或连续戳身后的回应；新消息提醒是手动预演动作；
    // 两个托腮动作和左右张望在 IdleChoices 中单独抽取，不重复计入日常网格动作。
    private static readonly DailyGesture[] DailyChoices = BuildDailyChoices();

    private static DailyGesture[] BuildDailyChoices()
    {
        var all = Enum.GetValues<DailyGesture>();
        var list = new List<DailyGesture>(all.Length);
        foreach (var kind in all)
            if (kind is not (DailyGesture.Droop or DailyGesture.Notice or DailyGesture.Think or DailyGesture.Review
                or DailyGesture.Greet or DailyGesture.ShyGlance))
                list.Add(kind);
        return list.ToArray();
    }

    private DailyGesture PickDaily(DailyGesture[] choices, double sample)
    {
        // 维持原来的动作间隔和不连选规则，只改变适合当前心情的候选权重。
        int tiredWeight = 1 + (int)Math.Round(3 * Drowsiness);
        int calmBonus = (int)Math.Round(4 * Personality.Upset);
        int playfulBonus = (int)Math.Round(2 * Playfulness);
        int Weight(DailyGesture kind) => kind == _lastDaily ? 0 : kind switch
        {
            DailyGesture.HappyHop when Drowsiness >= .5 || Personality.Upset > 0 => 0,
            DailyGesture.SlowBlink => tiredWeight + calmBonus,
            DailyGesture.CuffTidy => 1 + calmBonus,
            DailyGesture.DrowsyNod or DailyGesture.EyeRub => tiredWeight,
            DailyGesture.TailSway or DailyGesture.WingFlick => 1 + playfulBonus,
            _ => 1
        };
        int total = 0;
        foreach (var choice in choices) total += Weight(choice);
        int roll = (int)(sample * total);
        foreach (var choice in choices)
            if ((roll -= Weight(choice)) < 0) return choice;
        throw new InvalidOperationException("没有可用的日常动作");
    }

    internal CompanionPersonality Personality { get; } = new();
    private readonly DailyRhythm _rhythm = new();
    private DateTime _clockLocal;
    private double Drowsiness => _rhythm.Started ? _rhythm.Drowsiness : Personality.IsNight ? 1 : 0;
    private double Playfulness => Personality.Joy * Math.Max(0, 1 - 2 * Drowsiness);

    internal void UpdateClock(PetSettings settings, DateTime local, long now)
    {
        Personality.Update(settings, local.Hour, now);
        _attentionTime = now;
        _clockLocal = local;
        _rhythm.UpdateClock(local, now, settings.NightSleepEnabled, _random);
    }
    private double _activityMs;   // 收到播放完成回调时结束，超时只作兜底
    private readonly StudyRhythm _studyRhythm = new();
    private PetActionState? _lastActivity;
    private PetActionState? _lastChoice;
    private PetActionState _activityState; // 当前 Activity 动作（ReadBook / Coding）

    // 落地单帧脉冲：LandOn 时记录冲击速度，MakeResult 输出 JustLanded 的那一帧消费。
    private bool _justLanded;
    private double _landImpactVx;
    private double _landImpactVy;

    // 飞行插值参数
    private PerchSurface _flyTarget;
    private double _flyTargetX;
    private double _flyStartX;
    private double _flyStartFootY;
    private double _flyMs;
    private double _flyDuration;

    // 上一帧停靠平台的位置（用于检测窗口平移并跟随）
    private PerchSurface _prevPerch;

    // 当前帧世界总工作区包围盒（Step 开始时刷新）
    private double _minX, _minY, _maxX, _maxY;

    /// <summary>身体实时位置、尺寸、速度与停靠平台快照。</summary>
    public PetBodyState Body => new(_left, _top, _width, _height, _vx, _vy, _perchedId);

    /// <summary>当前行为阶段。</summary>
    public PetBehaviorPhase Phase => _phase;

    // 只读计时快照，单位为毫秒。飞行计时在起飞准备阶段允许为负。
    internal (double Decision, double Emote, double Activity, double Sit, double YawnCooldown,
        double Walk, double Fall, double Flight, double FlightDuration) Timers =>
        (_decisionMs, _emoteMs, _activityMs, _sitMs, _yawnCooldownMs,
         _walkMs, _fallMs, _flyMs, _flyDuration);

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
        // 即将合书时可能只做回弹，播放器不会进入 HoldingPose。
        Personality.Patted += CancelRoutine;
        Personality.Patted += () => RecordInteraction();
        _decisionMs = RollIdleInterval();
    }

    /// <summary>
    /// 同步身体几何（首次就位或缩放后对齐）。若当前正停靠在可用平台上，
    /// 保持脚底紧贴该平台顶面并把水平中心钳制在平台内。
    /// </summary>
    public void SyncBodyGeometry(double left, double top, double width, double height, WorldSnapshot world, bool windowPerchEnabled)
    {
        double oldWidth = _width, oldHeight = _height;
        _left = Sanitize(left, _left);
        _top = Sanitize(top, _top);
        _width = SanitizePositive(width, _width);
        _height = SanitizePositive(height, _height);

        if (_roamNearby && _phase != PetBehaviorPhase.Dragged)
        {
            // 缩放时常驻点和当前位置都按脚底中心对齐。
            ResetNearbyArea(world, Nearby?.HomeLeft + (oldWidth - _width) / 2 ?? _left,
                Nearby?.HomeTop + (oldHeight - _height) * FootRatio ?? _top);
            return;
        }

        if (_parked)
            KeepVisible(world);
        if (!IsGrounded() || _perchedId is not long id)
            return;

        var surfaces = AvailableSurfaces(world, windowPerchEnabled);
        var perch = FindById(surfaces, id);
        if (_followUp is { } pending && (perch is null || !CanContinue(pending.Kind, surfaces)))
            CancelRoutine();
        if (perch is null || (perch.Value.Kind == SurfaceKind.WindowTop && perch.Value != _prevPerch))
        {
            // 尺寸变更可能与关窗、窗沿突移或净空不足落在同一帧，共用正常跟随和解绑逻辑。
            SyncPerch(surfaces, id);
            if (_perchedId == null) KeepVisible(world);
            return;
        }

        var s = perch.Value;
        _top = s.TopY - _height * FootRatio;
        _left = ClampCenter(CenterX, s) - _width * 0.5;
        _prevPerch = s;
        _vx = 0.0;
        _vy = 0.0;
    }

    private void ResetNearbyArea(WorldSnapshot world, double homeLeft, double homeTop)
    {
        if (_followUp?.Kind == Routine.ReturnHome) CancelRoutine();
        if (_phase is PetBehaviorPhase.Walk or PetBehaviorPhase.Fly)
        {
            _parked = true;
            _vx = _vy = 0;
            FoldWingsOrIdle();
        }
        Nearby = null;
        KeepVisible(world);
        foreach (var area in world.WorkAreas)
        {
            if (!ValidArea(area) || !area.ContainsPoint(CenterX, _top + _height / 2)) continue;
            Nearby = new NearbyArea(area, homeLeft, homeTop, _width, _height);
            _left = Math.Clamp(_left, Nearby.Bounds.Left, Nearby.Bounds.Right);
            _top = Math.Clamp(_top, Nearby.Bounds.Top, Nearby.Bounds.Bottom);
            break;
        }
    }

    internal void RecallTo(ScreenRect rect, WorldSnapshot world)
    {
        bool sleeping = _phase == PetBehaviorPhase.Sleep;
        BeginDrag(rect.Left, rect.Top);
        SyncBodyGeometry(rect.Left, rect.Top, rect.Width, rect.Height, world, false);
        EndDrag(world, false);
        // 唤回只改变位置，保留入睡进度和自动醒来的时间。
        if (sleeping) _phase = PetBehaviorPhase.Sleep;
    }

    /// <summary>进入 Dragged：清空速度与平台绑定，记录抓起位置。</summary>
    public void BeginDrag(double left, double top)
    {
        RecordInteraction(wake: _phase == PetBehaviorPhase.Sleep);
        CancelRoutine();
        Nearby = null;
        _parked = false;
        _justLanded = false;
        _seatDrop = _seatProgress = 0;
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
    /// 原地站立时优先停靠允许的窗沿，否则在松手处收翅。自由悬停时若脚底靠近平台且速度不大则吸附；
    /// 轻放到空白处则自由停放，只有甩出才进入 Fall。
    /// </summary>
    public void EndDrag(WorldSnapshot world, bool windowPerchEnabled)
    {
        RecordInteraction();
        Nearby = null;
        if (_roamNearby)
        {
            // 空白处以放置高度为准。附近活动不吸附可能随时移动、或只够坐下的窗沿。
            _vx = _vy = 0;
            ParkHere(world);
            ResetNearbyArea(world, _left, _top);
            return;
        }
        bool standing = _parkingMode == ParkingMode.StandInPlace;
        var surfaces = AvailableSurfaces(world, windowPerchEnabled);
        double foot = FootY;
        double cx = CenterX;
        bool gentle = Math.Abs(_vx) <= GentleLandSpeed && Math.Abs(_vy) <= GentleLandSpeed;

        PerchSurface? best = null;
        double bestDist = double.MaxValue;
        if (standing || gentle)
        {
            foreach (var s in surfaces)
            {
                // 原地站立只吸附开启的窗沿，不把靠近桌面底边的放置点拉走。
                if (standing && s.Kind != SurfaceKind.WindowTop) continue;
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

        if (standing)
            _vx = _vy = 0; // 手动放下始终忽略甩出速度。
        if (best is not null)
            LandOn(best.Value);
        else if (standing || gentle)
            ParkHere(world);
        else
            EnterFall(_vx, _vy);
    }

    private void ParkHere(WorldSnapshot world)
    {
        _parked = true;
        _perchedId = null;
        KeepVisible(world);
        if (_parkingMode == ParkingMode.StandInPlace)
        {
            _justLanded = _phase == PetBehaviorPhase.Dragged;
            _landImpactVx = _landImpactVy = 0;
            FoldWingsOrIdle();
        }
        else
            EnterIdle();
    }

    // 在实际工作区内钳制位置，屏幕之间的空洞不算可用区域。
    private void KeepVisible(WorldSnapshot world)
    {
        double nearest = double.MaxValue, x = _left, y = _top;
        foreach (var area in world.WorkAreas)
        {
            if (!ValidArea(area)) continue;
            double left = Math.Clamp(_left, area.Left, Math.Max(area.Left, area.Right - _width));
            double top = Math.Clamp(_top, area.Top, Math.Max(area.Top, area.Bottom - _height * FootRatio));
            double dx = left - _left, dy = top - _top;
            double distance = dx * dx + dy * dy;
            if (distance >= nearest) continue;
            (x, y, nearest) = (left, top, distance);
            if (distance == 0) break;
        }
        (_left, _top) = (x, y);
    }

    /// <summary>
    /// 外部一次性互动动作开始（轻点 / 右键 / 提醒）。若非 Dragged/Fall/WingCatch/Fly，
    /// 切入 Emote 并重置自主计时；动作播完由 NotifyOneShotCompleted 通知回 Idle。
    /// </summary>
    public void NotifyOneShotStarted(PetActionState state)
    {
        RecordInteraction();
        CancelRoutine();
        if (_phase is PetBehaviorPhase.Dragged or PetBehaviorPhase.Fall
            or PetBehaviorPhase.WingCatch or PetBehaviorPhase.Fly)
            return;
        if (state is PetActionState.ReadBook or PetActionState.Coding)
        {
            EnterActivity(state);
            return;
        }
        if (state == PetActionState.SitDangle)
        {
            EnterSit(7200); // 手动播放三个完整周期。
            return;
        }
        EnterEmote(state, 6000.0); // 安全超时：外部若忘记通知完成也不会永远卡住
    }

    /// <summary>按当前阶段接续动作。拖拽、飞行等已抢占的状态不接受过期回调。</summary>
    public void NotifyOneShotCompleted()
    {
        if (_phase == PetBehaviorPhase.Sleep && _currentAnim == _sleepStage)
        {
            _sleepStage = _sleepStage == PetActionState.Yawn ? PetActionState.CurlUp : PetActionState.Sleep;
        }
        else if (_phase == PetBehaviorPhase.Activity && _currentAnim == _activityState)
            FinishActivity();
        else if (_phase == PetBehaviorPhase.Emote && DailyPose == null && _currentAnim == _emoteState)
            EnterIdle(); // 叫醒起身后稳稳回待机，不再硬接旧版低帧挥手
    }

    /// <summary>外部或测试直接命令扑翅飞往指定落脚点（进入 Fly）。</summary>
    public void ForceFlyTo(PerchSurface targetSurface, double targetCenterX)
    {
        if (_phase != PetBehaviorPhase.Dragged && double.IsFinite(targetCenterX) && ValidSurface(targetSurface))
        {
            RecordInteraction();
            if (Nearby != null) StartNearbyFlight();
            else StartFly(targetSurface, targetCenterX);
        }
    }

    /// <summary>
    /// 进入睡觉：若当前正停靠或站立（非 Dragged/Fall/WingCatch/Fly），切入 Sleep 相位并请求 Sleep 动画。
    /// 清单未配 Sleep 动画时播放器会自动回退 Idle，但脑子仍安静保持 Sleep 相位 + 深呼吸微动。
    /// 睡眠期间绝不自主 Walk/Fly/Emote；失去窗沿时原地站立继续睡，自由悬停自动醒来并扑翅落地。
    /// </summary>
    public void EnterSleep()
    {
        CancelRoutine();
        if (_phase is PetBehaviorPhase.Dragged or PetBehaviorPhase.Fall
            or PetBehaviorPhase.WingCatch or PetBehaviorPhase.Fly)
            return;
        if (_phase == PetBehaviorPhase.Sleep) return;
        SuspendAttention();
        _rhythm.SleepingSince = null;
        _phase = PetBehaviorPhase.Sleep;
        _sleepStage = PetActionState.Sleep;
        if (_availableAnimations?.Contains(PetActionState.Sleep) == true &&
            _availableAnimations.Contains(PetActionState.CurlUp))
            _sleepStage = _availableAnimations.Contains(PetActionState.Yawn) ? PetActionState.Yawn : PetActionState.CurlUp;
        _vx = 0.0;
        _vy = 0.0;
    }

    /// <summary>已趴下时先抬头起身。没有过渡素材或仍在打哈欠时可直接回应。</summary>
    public void WakeUp()
    {
        if (_phase != PetBehaviorPhase.Sleep) return;
        RecordInteraction(wake: true);
        _rhythm.SleepingSince = null;
        if (_currentAnim is PetActionState.CurlUp or PetActionState.Sleep &&
            _availableAnimations?.Contains(PetActionState.Wake) == true)
            EnterEmote(PetActionState.Wake, WakeTimeoutMs);
        else
            EnterIdle();
    }

    // 窗口先收到交互，再推进上一帧，最后才由 Step 发出新动作。
    // 反向过渡从屏幕上的那一格接续，不能让取消的动作在最后一格抢先触发完成事件。
    internal bool ShouldAdvanceTimeline(PetActionState playing) => playing switch
    {
        PetActionState.RunLeft or PetActionState.RunRight => false, // 步态按路程推进
        PetActionState.Fly => !(_phase == PetBehaviorPhase.Emote && _emoteState == PetActionState.Land),
        PetActionState.Idle or PetActionState.Blink or PetActionState.DragHover or PetActionState.SitDangle => true,
        _ => (_phase == PetBehaviorPhase.Sleep && _sleepStage == playing) ||
             (_phase == PetBehaviorPhase.Activity && _activityState == playing) ||
             (_phase == PetBehaviorPhase.Emote && _emoteState == playing)
    };

    /// <summary>
    /// 核心单帧推进（兼容旧 4 参数签名）：只有自由悬停默认允许自主飞行，不启用按清单解锁的新场景动作。
    /// </summary>
    public BehaviorStepResult Step(double deltaMs, WorldSnapshot world, CompanionMode mode, bool windowPerchEnabled)
        => Step(deltaMs, world, mode, windowPerchEnabled, allowRandomFlight: _parkingMode == ParkingMode.FreeHover, availableAnimations: null);

    /// <summary>
    /// 核心单帧推进（完整签名）。对 NaN / Infinity / 非正 deltaMs 安全返回当前状态（不漂移不崩溃），
    /// 单帧步长钳制到 100ms。返回的 RequestedAnimation 仅在动作需要切换时给出。
    /// BehaviorStepResult 精准填充瞬时速度 VelocityX/VelocityY 与落地单帧脉冲 JustLanded，驱动生命感微动。
    /// </summary>
    /// <param name="allowRandomFlight">是否允许 Lively 模式自主抽选乱飞；false 时原 Fly 概率平滑分配给 Walk 与 Emote/Activity，
    /// 但窗口消失 / 高空松手触发的 Fall-&gt;WingCatch 扑翅救场依旧正常，正在飞的那一程也允许优雅飞完落地。</param>
    /// <param name="availableAnimations">角色清单实际配置的动画集合；据此动态解锁 Fly/SitDangle/ReadBook/Coding 等新场景动作（有图就播、没图不空播）。</param>
    public BehaviorStepResult Step(double deltaMs, WorldSnapshot world, CompanionMode mode, bool windowPerchEnabled, bool allowRandomFlight, IReadOnlySet<PetActionState>? availableAnimations = null)
    {
        if (double.IsNaN(deltaMs) || double.IsInfinity(deltaMs) || deltaMs <= 0.0)
            return MakeResult(null, false, consumeLanded: false);

        double dtMs = Math.Min(deltaMs, MaxStepMs);
        double dt = dtMs / 1000.0;
        _yawnCooldownMs = Math.Max(0, _yawnCooldownMs - dtMs);
        _studyRhythm.Advance(_phase, HoldingPose, dtMs, _random);
        _rhythm.Advance(_phase, dtMs);
        _lastMode = mode;
        _allowRandomFlight = allowRandomFlight;
        _availableAnimations = availableAnimations;

        if (_roamNearby && _phase != PetBehaviorPhase.Dragged && world.WorkAreas.Count > 0 &&
            (Nearby == null || !world.WorkAreas.Contains(Nearby.Screen)))
            ResetNearbyArea(world, Nearby?.HomeLeft ?? _left, Nearby?.HomeTop ?? _top);

        if (mode == CompanionMode.Lively && _phase != PetBehaviorPhase.Sleep)
            Nearby?.Advance(_left, _top, dtMs);

        bool wasSeatedEdge = NeedsSeat;
        var surfaces = AvailableSurfaces(world, windowPerchEnabled);
        UpdateWorldBounds(world, surfaces);

        // 停靠平台同步与跟随（地面阶段）。平台消失时遵循当前停放方式。
        if (IsGrounded() && _perchedId is long id)
            SyncPerch(surfaces, id);

        if (_followUp is { } pending && !CanContinue(pending.Kind, surfaces))
            CancelRoutine();

        if (wasSeatedEdge && !NeedsSeat && _perchedId.HasValue && _phase == PetBehaviorPhase.Idle)
            EnterSit(SeatTransitionMs);
        if (NeedsSeat && (_phase == PetBehaviorPhase.Walk ||
            (_phase == PetBehaviorPhase.Emote && _emoteState == PetActionState.Land)))
            EnterIdle();

        switch (_phase)
        {
            case PetBehaviorPhase.Idle:
                if (!HoldingPose) StepIdle(dtMs, surfaces);
                break;
            case PetBehaviorPhase.Walk:
                StepWalk(dt, surfaces);
                break;
            case PetBehaviorPhase.Emote:
                bool daily = DailyPose.HasValue;
                // 视频收势时固定被打断的相位，由强度决定回到起点还是前进到终点。
                if (daily && !(_lastDaily == DailyGesture.BodyStretch && _queuedDaily != null))
                    _dailyElapsed += dtMs;
                _emoteMs = Math.Max(0, _emoteMs - dtMs);
                if (daily && !CanPlayDaily)
                    EnterIdle();
                else if (_emoteMs <= 0.0)
                {
                    if (daily && _queuedDaily is { } next) StartDaily(next);
                    else EnterIdle();
                }
                break;
            case PetBehaviorPhase.Fly:
                StepFly(dtMs, surfaces, world);
                break;
            case PetBehaviorPhase.Fall:
                if (surfaces.Count == 0) ParkHere(world);
                else StepFall(dtMs, dt, surfaces);
                break;
            case PetBehaviorPhase.WingCatch:
                StepWingCatch(dt, surfaces, world);
                break;
            case PetBehaviorPhase.Dragged:
                break; // 位置由 UpdateDrag 驱动，大脑不做物理推进
            case PetBehaviorPhase.Sleep:
                if (!_parked && _perchedId is null)
                    EnterFall(0.0, 0.0); // 悬空入睡兜底：轻柔下坠，落地自动醒来
                else if (_rhythm.TimeToWake)
                    WakeUp();
                break; // 安静深呼吸，绝不自主动作
            case PetBehaviorPhase.Sit:
                if (!_parked && _perchedId is null) { EnterFall(0.0, 0.0); break; }
                _sitMs = Math.Max(0, _sitMs - dtMs);
                if (_sitMs <= 0.0)
                    EnterIdle(); // 晃腿结束，回到待机重新决策
                break;
            case PetBehaviorPhase.Activity:
                if (!_parked && _perchedId is null) { EnterFall(0.0, 0.0); break; }
                if (!HoldingPose) _activityMs = Math.Max(0, _activityMs - dtMs);
                if (_activityMs <= 0.0)
                    FinishActivity();
                break;
        }

        if (NeedsSeat || _phase is PetBehaviorPhase.Sit or PetBehaviorPhase.Activity || _seatProgress > 0)
            UpdateSeatOffset(dtMs, world, surfaces);

        // 仅在动作状态需要切换时发出动画请求，避免每帧重启循环动画。
        PetActionState? desired = _phase switch
        {
            PetBehaviorPhase.Idle when _parked && _parkingMode == ParkingMode.FreeHover &&
                _availableAnimations?.Contains(PetActionState.Fly) == true
                => PetActionState.Fly,
            PetBehaviorPhase.Idle when NeedsSeat => PetActionState.SitDangle,
            PetBehaviorPhase.Idle => PetActionState.Idle,
            PetBehaviorPhase.Walk => _walkDir >= 0 ? PetActionState.RunRight : PetActionState.RunLeft,
            PetBehaviorPhase.Emote => _emoteState,
            // 有专属飞行图就播真飞行，否则平滑回退 DragHover（没图不空播）。
            PetBehaviorPhase.Fly or PetBehaviorPhase.WingCatch or PetBehaviorPhase.Dragged =>
                _availableAnimations is not null && _availableAnimations.Contains(PetActionState.Fly)
                    ? PetActionState.Fly
                    : PetActionState.DragHover,
            PetBehaviorPhase.Sleep => _sleepStage,
            PetBehaviorPhase.Sit => PetActionState.SitDangle,
            PetBehaviorPhase.Activity => _activityState,
            // 甩出时延续已展开的振翅循环。失足、旧版拖拽图下落时先收翅，接住时再展开。
            PetBehaviorPhase.Fall when _currentAnim == PetActionState.Fly &&
                _availableAnimations?.Contains(PetActionState.Fly) == true => PetActionState.Fly,
            PetBehaviorPhase.Fall => PetActionState.Idle,
            _ => null
        };

        if (desired is PetActionState anim && anim != _currentAnim)
        {
            HoldingPose = false; // 播放器切换动作时也会取消摸头和等待中的安全帧。
            _currentAnim = anim;
            return MakeResult(anim, true);
        }
        return MakeResult(null, false);
    }

    // ---------- 自主短片段 ----------

    // 自主决策最多预留一步。收腿或散步回正期间只保留意图，站稳后才开始计时。
    private enum Routine { AfterStudy, SleepyYawn, AfterWalk, ReturnHome }
    private readonly record struct FollowUp(Routine Kind, double Sample);
    private FollowUp? _followUp;
    private const double RoutinePauseMs = 500;
    private const double AutoEmoteTimeoutMs = 3200;
    private static readonly DailyGesture[] StudyFinishes = [DailyGesture.BodyStretch, DailyGesture.CuffTidy];
    private static readonly DailyGesture[] RelaxedGestures =
        [DailyGesture.SlowBlink, DailyGesture.TailSway, DailyGesture.WeightShift, DailyGesture.WingFlick];
    private static readonly DailyGesture[] WalkFinishes = [DailyGesture.TailSway, DailyGesture.WingFlick, DailyGesture.HeadTilt];

    private bool CanYawn => _yawnCooldownMs <= 0 && _availableAnimations?.Contains(PetActionState.Yawn) == true;

    // 只有自主选中且成功开始的动作才会走到这里。点播、后续动作本身都不再接龙。
    private FollowUp? PlanFollowUp(PetActionState first, double fraction, List<PerchSurface> surfaces)
    {
        (Routine kind, double chance) = first switch
        {
            PetActionState.ReadBook or PetActionState.Coding => (Routine.AfterStudy, .30),
            PetActionState.Idle when _lastDaily is DailyGesture.DrowsyNod or DailyGesture.EyeRub
                => (Routine.SleepyYawn, .40),
            PetActionState.RunRight => (Routine.AfterWalk, .18), // 两个方向共用一个散步名额。
            _ => (default, 0)
        };
        return fraction < chance && CanContinue(kind, surfaces) ? new(kind, fraction / chance) : null;
    }

    // 选中首动作时和等待期间都要满足条件，哪怕只失效一帧也不恢复。
    private bool CanContinue(Routine kind, List<PerchSurface> surfaces)
    {
        bool hasFooting = _perchedId.HasValue || (_parked && _parkingMode == ParkingMode.StandInPlace);
        if (!hasFooting || _lastMode != CompanionMode.Lively || !DailyGesturesEnabled ||
            NeedsSeat || _availableAnimations?.Contains(PetActionState.Idle) != true)
            return false;
        return kind switch
        {
            Routine.AfterStudy => true,
            Routine.ReturnHome => Nearby != null && CanWalkBothWays,
            Routine.SleepyYawn => Drowsiness >= .5 && CanYawn,
            Routine.AfterWalk => Nearby != null || _parkingMode == ParkingMode.FreeHover && _perchedId is long id &&
                FindById(surfaces, id) is { } s && (s.Kind == SurfaceKind.TaskbarFloor || s.Width >= _width),
            _ => false
        };
    }

    private void CancelRoutine()
    {
        if (_followUp == null) return;
        _followUp = null;
        // 已进入两步间的短暂停顿时，撤销后不能把剩余的几百毫秒当作活动间隔。
        if (_phase == PetBehaviorPhase.Idle) _decisionMs = RollIdleInterval();
    }

    // ---------- 各阶段推进 ----------

    private void StepIdle(double dtMs, List<PerchSurface> surfaces)
    {
        if (_followUp != null && _seatProgress > 0) return;
        _decisionMs = Math.Max(0, _decisionMs - dtMs);
        if (_decisionMs > 0.0)
            return;

        if (_followUp is { } next)
        {
            _followUp = null;
            if (next.Kind == Routine.ReturnHome)
            {
                StartWalk(Nearby!.HomeLeft + _width / 2);
                _lastChoice = PetActionState.RunRight;
            }
            else if (next.Kind == Routine.SleepyYawn)
            {
                // 和单发哈欠共用冷却和完成回调，绝不走哄睡流程。
                _lastChoice = PetActionState.Yawn;
                EnterEmote(PetActionState.Yawn, AutoEmoteTimeoutMs);
            }
            else
            {
                var finishes = next.Kind == Routine.AfterWalk ? WalkFinishes : StudyFinishes;
                StartDaily(PickDaily(finishes, next.Sample));
            }
            return;
        }

        // 空中延续振翅，不抽取站姿动作。松手后的第一次选择也必须等完整个待机间隔。
        if (_parked && _parkingMode == ParkingMode.FreeHover)
        {
            if (_lastMode == CompanionMode.Lively && _allowRandomFlight &&
                _availableAnimations?.Contains(PetActionState.Fly) == true && TryAutoFly(surfaces))
                return;
            _decisionMs = RollIdleInterval();
            return;
        }

        // 只从可用动作里选。运动若找不到落点，本轮去掉它再选，不重等一整个间隔。
        var choices = IdleChoices(surfaces);
        // 离家较久时，在下一个正常决策点优先返程。候选列表仍决定能不能走、能不能飞。
        bool bedtime = _rhythm.Bedtime && !NeedsSeat && _seatProgress <= 0 &&
            (_parked || _perchedId.HasValue) &&
            _availableAnimations?.Contains(PetActionState.Sleep) == true &&
            _availableAnimations.Contains(PetActionState.CurlUp) &&
            _availableAnimations.Contains(PetActionState.Wake);
        if (Nearby is { } home && (home.WantsHome || bedtime) && _lastMode == CompanionMode.Lively)
        {
            if (Math.Abs(_top - home.HomeTop) >= 1)
            {
                if (choices.Exists(c => c.Action == PetActionState.Fly) && StartNearbyFlight())
                {
                    _lastChoice = PetActionState.Fly;
                    return;
                }
            }
            else if (Math.Abs(_left - home.HomeLeft) >= 40 && choices.Exists(c => c.Action == PetActionState.RunRight))
            {
                StartWalk(home.HomeLeft + _width / 2);
                _lastChoice = PetActionState.RunRight;
                return;
            }
        }
        if (bedtime)
        {
            EnterSleep();
            _rhythm.FallAsleep();
            return;
        }
        while (choices.Count > 0)
        {
            int index = PickIdleChoice(choices, out double fraction);
            var action = choices[index].Action;
            choices.RemoveAt(index);
            switch (action)
            {
                case PetActionState.Idle: // 以待机原画为基础的分层小动作。
                    StartDaily(PickDaily(_studyRhythm.Unwinding ? RelaxedGestures : DailyChoices, _random.NextDouble()));
                    break;
                case PetActionState.RunRight: // 走路只占一个名额，方向由目标决定。
                    if (!TryAutoWalk(surfaces)) continue;
                    break;
                case PetActionState.Fly:
                    if (!TryAutoFly(surfaces)) continue;
                    break;
                case PetActionState.SitDangle:
                    EnterSit(8000 + _random.NextDouble() * 8000);
                    break;
                case PetActionState.ReadBook:
                case PetActionState.Coding:
                    EnterActivity(action);
                    break;
                case PetActionState.Review when CanPlayDaily:
                    StartDaily(DailyGesture.Review);
                    break;
                default:
                    EnterEmote(action, AutoEmoteTimeoutMs);
                    break;
            }
            _lastChoice = action;
            _followUp = PlanFollowUp(action, fraction, surfaces);
            return;
        }
        _decisionMs = RollIdleInterval();
    }

    private List<(PetActionState Action, int Weight)> IdleChoices(List<PerchSurface> surfaces)
    {
        var choices = new List<(PetActionState, int)>(10);
        bool quiet = _lastMode == CompanionMode.Quiet;
        bool standing = _parkingMode == ParkingMode.StandInPlace;
        bool Has(PetActionState action) => _availableAnimations?.Contains(action) == true;
        int TravelWeight(int normal, bool walking = false)
        {
            double interest = 1 - .6 * Personality.Upset + (walking ? .35 * Playfulness : 0);
            return Math.Max(1, (int)Math.Round(normal * (1 - .8 * Drowsiness) * interest));
        }

        // 旧版调用没有清单，沿用基础走动、拖拽飞行和表情，不推断已安装额外图集。
        bool legacy = _availableAnimations is null;
        if (!quiet)
        {
            if (!NeedsSeat && (!standing || Nearby != null) && (legacy || (Has(PetActionState.RunLeft) && Has(PetActionState.RunRight))))
                choices.Add((PetActionState.RunRight, TravelWeight(40, walking: true)));
            if (_allowRandomFlight && (legacy || Has(PetActionState.Fly) || Has(PetActionState.DragHover)))
                choices.Add((PetActionState.Fly, TravelWeight(standing ? 10 : 25)));
            if (!NeedsSeat && Has(PetActionState.SitDangle) && _perchedId is long id &&
                FindById(surfaces, id)?.Kind == SurfaceKind.WindowTop)
                choices.Add((PetActionState.SitDangle, 48));
        }

        // 两套素材都在时交替学习内容，穿插的短动作不抹掉学习记录。
        // 只限制下一次自主学习。只能坐时保留空手晃腿，仍按正常间隔检查能否飞走。
        bool read = !_studyRhythm.OnBreak && Has(PetActionState.ReadBook);
        bool code = !_studyRhythm.OnBreak && Has(PetActionState.Coding);
        bool bookFirst = quiet;
        if (read && code)
        {
            if (_lastActivity == PetActionState.ReadBook) read = false;
            else if (_lastActivity == PetActionState.Coding) code = false;
            else if (Personality.StudyBalance != 0)
                bookFirst = _random.NextDouble() < .5 + .12 * Personality.StudyBalance;
            else if (_random.NextDouble() >= .75) bookFirst = !bookFirst;
        }
        if (read || code)
            choices.Add((read && (!code || bookFirst) ? PetActionState.ReadBook : PetActionState.Coding,
                quiet ? 36 : 20));
        if (NeedsSeat) return choices;
        if (CanPlayDaily && Has(PetActionState.Idle))
            choices.Add((PetActionState.Idle, _studyRhythm.Unwinding ? 72 : quiet ? 36 : 32));
        if (CanYawn)
            choices.Add((PetActionState.Yawn, 12 + (int)Math.Round(16 * Drowsiness)));
        // 两套托腮图集共用原来的权重，缺其中一套时全部留给可用的那套。
        int gestureWeight = quiet ? 18 : 8;
        bool think = legacy || Has(PetActionState.Think);
        bool daydream = Has(PetActionState.Daydream);
        if (think && daydream)
        {
            bool resting = _studyRhythm.Unwinding || Drowsiness >= .35;
            int smaller = gestureWeight / 4;
            int thinkWeight = resting ? smaller : gestureWeight - smaller;
            choices.Add((PetActionState.Think, thinkWeight));
            choices.Add((PetActionState.Daydream, gestureWeight - thinkWeight));
        }
        else if (think || daydream)
            choices.Add((think ? PetActionState.Think : PetActionState.Daydream, gestureWeight));
        if (legacy || Has(PetActionState.Review)) choices.Add((PetActionState.Review, gestureWeight));
        return choices;
    }

    private static bool IsLongAction(PetActionState? action)
        => action is PetActionState.ReadBook or PetActionState.Coding or PetActionState.SitDangle;

    private int PickIdleChoice(List<(PetActionState Action, int Weight)> choices, out double fraction)
    {
        // 长动作后优先短动作或散步。只有同类可选时仍可继续，手动点播不经过此处。
        bool preferShort = IsLongAction(_lastChoice) && choices.Exists(c => !IsLongAction(c.Action));
        // 有其他选择时，不把两个相似的托腮姿势紧挨着播。
        static bool ChinPose(PetActionState? state) => state is PetActionState.Think or PetActionState.Daydream;
        bool skipChin = ChinPose(_lastChoice) && choices.Exists(c => !ChinPose(c.Action));
        int Weight((PetActionState Action, int Weight) c)
        {
            if (choices.Count > 1 && c.Action == _lastChoice) return 0;
            if (skipChin && ChinPose(c.Action)) return 0;
            if (preferShort && IsLongAction(c.Action)) return 0;
            return c.Weight;
        }

        int total = 0;
        foreach (var choice in choices) total += Weight(choice);
        double draw = _random.NextDouble() * total;
        for (int i = 0; i < choices.Count; i++)
        {
            int weight = Weight(choices[i]);
            if (draw < weight)
            {
                // 复用命中区间内的相对位置安排后续，不改变首动作权重和随机序列。
                fraction = draw / weight;
                return i;
            }
            draw -= weight;
        }
        fraction = 1;
        return choices.Count - 1;
    }

    private void StepWalk(double dt, List<PerchSurface> surfaces)
    {
        if (_lastMode == CompanionMode.Quiet)
        {
            EnterIdle(); // 切安静模式立即平滑停步
            return;
        }

        var perch = _perchedId is long id ? FindById(surfaces, id) : null;
        if (perch is null && Nearby is null)
        {
            EnterFall(0.0, 0.0);
            return;
        }

        _walkMs += dt * 1000.0;
        if (_returnMs is double back)
        {
            _vx = _vy = 0;
            _returnMs = back + dt * 1000.0;
            bool realTurn = _walkDir < 0 ? RecordedTurnLeftEnabled : RecordedTurnRightEnabled;
            if (_returnMs >= (realTurn ? TurnReturnMs : WalkReturnMs)) EnterIdle();
            return;
        }
        double remaining = (_walkTargetX - CenterX) * _walkDir; // 沿行进方向距目标的剩余距离
        if (_walkMs < _resumeAtMs && remaining > 0)
        {
            _vx = _vy = 0;
            return;
        }
        // 再起步时只重启速度曲线，保留朝向和已走过的步态相位。
        double accel = WalkStartSpeedRatio + (1 - WalkStartSpeedRatio) *
            SmoothStep(Math.Clamp((_walkMs - _resumeAtMs) / WalkAccelMs, 0, 1));
        if (_stopRemaining >= remaining) _stopRemaining = null; // 平台移动越过停留处
        double leg = Math.Max(0, remaining - (_stopRemaining ?? 0));
        // 距目标最后一段匀减速到停：速度按剩余路程开方收束（v ∝ √leg），
        // 代替旧的指数衰减——后者末段拖出数帧慢动作、最后一格最长停到约 180ms。
        double stopDist = _cruiseSpeed * WalkDecelMs / 2000.0;
        double decel = leg >= stopDist ? 1.0 : Math.Sqrt(Math.Max(0.0, leg / stopDist));
        double speed = _cruiseSpeed * accel * decel;
        double move = Math.Min(speed * dt, leg) * _walkDir;
        _walkDistance += Math.Abs(move);
        if (_stopRemaining != null && leg <= speed * dt)
        {
            _stopRemaining = null;
            _resumeAtMs = _walkMs + 320;
        }
        _vx = dt > 0 ? move / dt : 0; // 在停留前的最后半步也只按实际位移推进画面
        _vy = 0.0;

        double newCenter = CenterX + move;
        if (Nearby is { } local)
        {
            _left = Math.Clamp(_left + move, local.Bounds.Left, local.Bounds.Right);
            if (remaining <= speed * dt) FinishSteps();
            return;
        }
        var s = perch!.Value;
        bool handled = false;

        if (s.Kind == SurfaceKind.TaskbarFloor)
        {
            if (_walkDir > 0 && newCenter >= s.Right)
            {
                var next = FindAdjacentFloor(surfaces, s, +1);
                if (next is not null)
                {
                    TransferPerch(next.Value); // 无缝跨屏衔接，继续走向另一块屏的目标点
                    _walkTargetX = Math.Max(_walkTargetX, next.Value.Left);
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
                    _walkTargetX = Math.Min(_walkTargetX, next.Value.Right);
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
                    FinishSteps(); // 窗口上沿走到边界停下
                    handled = true;
                }
            }

            // 以本步开始时的剩余距离判定。中心换算为左上角再加回半宽会产生浮点尾差。
            if (!handled && remaining <= speed * dt)
                FinishSteps();
        }

        _facingRight = _walkDir >= 0;
    }

    private void StepFall(double dtMs, double dt, List<PerchSurface> surfaces)
    {
        _fallMs += dtMs;
        _vy += Gravity * dt;
        _vx *= Math.Exp(-1.2 * dt); // 轻微水平阻尼

        double prevFoot = FootY;
        MoveFalling(dt);
        double newFoot = FootY;

        if (TryCrossLand(surfaces, prevFoot, newFoot))
            return;

        // 失足自动扑翅：持续下落超阈值或竖直速度过大仍未落地 -> 展开龙翼缓冲。
        if (_fallMs > FallToWingMs || _vy >= FallToWingVy)
            _phase = PetBehaviorPhase.WingCatch;
    }

    private void MoveFalling(double dt)
    {
        // 拖动时允许跟手越界。松手后的惯性不能把角色推到虚拟桌面之外。
        double x = CenterX + _vx * dt;
        double y = _top + _vy * dt;
        if (x < _minX || x > _maxX) _vx = 0;
        if (y < _minY) _vy = 0;
        _left = Math.Clamp(x, _minX, _maxX) - _width / 2;
        _top = Math.Max(y, _minY);
    }

    private void StepWingCatch(double dt, List<PerchSurface> surfaces, WorldSnapshot world)
    {
        // 竖直速度柔和缓冲至温柔滑翔下降。
        _vy += (GlideVy - _vy) * Math.Min(1.0, dt * 5.0);

        // 水平轻柔靠拢下方最近的安全平台；正下方有平台则直降，被拖出双屏则飞向最近地面。
        if (FindSafeFloor(surfaces, CenterX) is not { } safe)
        {
            ParkHere(world);
            return;
        }
        double targetX = CenterInSurface(CenterX, safe) ? CenterX : ClampCenter(CenterX, safe);
        double desiredVx = Math.Clamp((targetX - CenterX) * 2.5, -420.0, 420.0);
        _vx += (desiredVx - _vx) * Math.Min(1.0, dt * 4.0);

        double prevFoot = FootY;
        MoveFalling(dt);
        TryCrossLand(surfaces, prevFoot, FootY);
    }

    private void StepFly(double dtMs, List<PerchSurface> surfaces, WorldSnapshot world)
    {
        _flyMs += dtMs;
        double t = Math.Clamp(_flyMs / _flyDuration, 0.0, 1.0);
        double e = FlyEase(t);

        // 越接近着陆，目标的移动越会直接反映到这一帧。拒绝由改点造成的半身以上突跳。
        // 附近飞行以指定高度为终点，不跟随底部地面或恰巧经过的窗口。
        var destination = Nearby != null ? _flyTarget : FindById(surfaces, _flyTarget.SurfaceId);
        if (destination is { } target)
        {
            double dx = target.Width != _flyTarget.Width && CenterInSurface(_flyTargetX, target)
                ? 0 : target.Left - _flyTarget.Left;
            double x = ClampCenter(_flyTargetX + dx, target);
            if (Math.Abs(x - _flyTargetX) * e > _width / 2 ||
                Math.Abs(target.TopY - _flyTarget.TopY) * e > _height / 2)
                destination = null;
            else
            {
                _flyTargetX = x;
                _flyTarget = target;
            }
        }
        if (destination is null)
        {
            // 只改道一次。没有地面或改道后地面也消失时，不追逐临时窗沿或绑定虚构平台。
            if (_flyTarget.Kind == SurfaceKind.WindowTop && FindSafeFloor(surfaces, CenterX) is { } ground)
                StartFly(ground, CenterX);
            else
                ParkHere(world);
            return;
        }

        double cx = Lerp(_flyStartX, _flyTargetX, e);
        // 位移只做平滑插值。轻微起伏交给 MotionFeelEngine，避免看起来在反复跳跃。
        double footY = Lerp(_flyStartFootY, _flyTarget.TopY, e);

        // 错位双屏中，飞到较低屏幕之前就平滑降低高度，离开时等头部移出再上升。
        // 上下排列的屏幕不在同一水平走廊中，不能用下方屏幕的顶边约束上屏。
        double clearance = _height * FootRatio;
        footY = Math.Max(footY, _minY + clearance);
        var areas = world.WorkAreas;
        if (areas.Count > 1)
        {
            foreach (var area in areas)
            {
                if (!ValidArea(area)) continue;
                if (area.Top + clearance <= footY) continue;
                bool fromHere = area.ContainsPoint(_flyStartX, _flyStartFootY);
                bool toHere = area.ContainsPoint(_flyTargetX, _flyTarget.TopY);
                if (fromHere == toHere) continue;
                double outsideX = fromHere ? _flyTargetX : _flyStartX;
                if (outsideX >= area.Left && outsideX <= area.Right) continue;
                double gap = Math.Max(area.Left - cx, cx - area.Right);
                double approach = SmoothStep(Math.Clamp(1.5 - gap / _width, 0, 1));
                footY = Lerp(footY, area.Top + clearance, approach);
            }
        }

        double prevCx = CenterX;
        double prevFoot = FootY;
        _left = cx - _width * 0.5;
        _top = footY - _height * FootRatio;
        _facingRight = _flyTargetX >= _flyStartX;

        // 输出真实瞬时飞行速度（由本帧实际位移反推），驱动飞行倾角与落地 Q 弹。
        double dt = dtMs / 1000.0;
        if (dt > 0.0)
        {
            _vx = (CenterX - prevCx) / dt;
            _vy = (FootY - prevFoot) / dt;
        }

        if (t >= 1.0)
        {
            if (Nearby == null) LandOn(_flyTarget);
            else
            {
                _vx = _vy = 0;
                _parked = true;
                _justLanded = true;
                _landImpactVx = _landImpactVy = 0;
                FoldWingsOrIdle();
            }
        }
    }

    // ---------- 停靠平台同步 ----------

    private void ReleasePerch()
    {
        CancelRoutine();
        if (_parkingMode == ParkingMode.StandInPlace)
        {
            // 解绑后不再按窗沿计算坐姿偏移。把上帧可见位置变为停放点，保留收腿进度。
            _detachedWhileStudying = _phase == PetBehaviorPhase.Activity && (_seatDrop > 0 || _seatProgress == 1);
            _top += _seatDrop;
            _seatDrop = 0;
            _perchedId = null;
            _parked = true;
            _vx = _vy = 0;
            return;
        }
        EnterFall(0, 0);
    }

    private void SyncPerch(List<PerchSurface> surfaces, long id)
    {
        var perch = FindById(surfaces, id);
        if (perch is null)
        {
            ReleasePerch();
            return;
        }
        var s = perch.Value;

        if (s.Kind == SurfaceKind.WindowTop)
        {
            // 采集的是最长可见片段。裁切或缩放后脚下仍有支撑时，保留原来的横坐标。
            double dx = s.Width != _prevPerch.Width && CenterInSurface(CenterX, s)
                ? 0 : s.Left - _prevPerch.Left;
            // 单次采样跳过两个身位，或原支点已被裁掉，按失去窗沿处理。
            // 先判定再移动，否则解绑会把已经越出屏幕的位置当作停放点。
            if (Math.Abs(dx) > 2 * _width || Math.Abs(s.TopY - _prevPerch.TopY) > 2 * _height ||
                !CenterInSurface(CenterX + dx, s))
            {
                ReleasePerch();
                return;
            }
            _left += dx;
            if (_phase == PetBehaviorPhase.Walk)
                _walkTargetX = ClampCenter(_walkTargetX + dx, s);
        }

        // 中心滑出平台且无紧邻接续地面 -> 失足下坠。
        if (!CenterInSurface(CenterX, s))
        {
            int dir = CenterX >= (s.Left + s.Right) * 0.5 ? +1 : -1;
            var cont = FindAdjacentFloor(surfaces, s, dir);
            if (cont is null)
            {
                ReleasePerch();
                return;
            }
            // StepWalk 已把落脚点交给下一屏。中心尚在允许的小缝内时继续走，
            // 不要每帧转回上一屏并钳回原边界，否则一步不足跨过缝隙时永远走不完。
            if (_phase == PetBehaviorPhase.Walk && s.Kind == SurfaceKind.TaskbarFloor &&
                dir == -_walkDir && (dir > 0 ? CenterX <= cont.Value.Left : CenterX >= cont.Value.Right))
                return;
            TransferPerch(cont.Value);
            s = cont.Value;
        }

        // 脚底紧贴平台顶面并钳制水平中心在平台内。
        _top = s.TopY - _height * FootRatio;
        _left = ClampCenter(CenterX, s) - _width * 0.5;
        _prevPerch = s;
        _vx = 0.0;
        _vy = 0.0;
    }

    // ---------- 状态切换 ----------

    private void EnterIdle()
    {
        // 屏幕边界变化可能迫使散步提前结束。只给真正到达终点的步态收势。
        if (_followUp?.Kind == Routine.AfterWalk && WalkRemaining > .5) CancelRoutine();
        _phase = PetBehaviorPhase.Idle;
        _vx = 0.0;
        _vy = 0.0;
        _decisionMs = _followUp?.Kind switch
        {
            Routine.ReturnHome => 2000,
            null => RollIdleInterval(),
            _ => RoutinePauseMs
        };
    }

    private void LeaveSeat()
    {
        _top += _seatDrop;
        _seatDrop = _seatProgress = 0;
    }

    private void EnterFall(double vx, double vy)
    {
        LeaveSeat();
        _justLanded = false;
        _phase = PetBehaviorPhase.Fall;
        _perchedId = null;
        _fallMs = 0.0;
        _vx = Sanitize(vx, 0.0);
        _vy = Sanitize(vy, 0.0);
    }

    private void EnterEmote(PetActionState state, double durationMs)
    {
        _phase = PetBehaviorPhase.Emote;
        if (state == PetActionState.Yawn)
            _yawnCooldownMs = 90000;
        _emoteState = state;
        _emoteMs = durationMs;
        _vx = 0.0;
        _vy = 0.0;
    }

    // 0 是站立，1 是空手坐稳。只有空手的时间段才允许替换原帧。
    internal double? SeatTransition(SpriteTimelinePlayer player)
    {
        if (NeedsSeat || (_parked && _parkingMode == ParkingMode.FreeHover)) return null;
        if (_phase == PetBehaviorPhase.Sit && player.CurrentState == PetActionState.SitDangle)
            return _seatProgress < 1 ? _seatProgress : null;
        if (_phase != PetBehaviorPhase.Activity || player.CurrentState != _activityState) return null;
        if (player.CurrentFrameIndex == 0 && _seatProgress < 1) return player.FrameProgress;
        if (player.OnLastFrame && !RiseAfterActivity) return 1 - player.FrameProgress;
        return null;
    }

    // 已在窗沿坐稳的学习动作保持空手末帧，关窗后也从完整收腿动作的开头起身。
    private bool RiseAfterActivity => (_seatDrop > 0 || _detachedWhileStudying) &&
        _availableAnimations?.Contains(PetActionState.SitDangle) == true;

    // 仅改变渲染位置。脚底锚点仍用于跟随窗沿、起身和保存位置。
    private void UpdateSeatOffset(double dtMs, WorldSnapshot world, List<PerchSurface> surfaces)
    {
        bool sitting = NeedsSeat || _phase == PetBehaviorPhase.Activity ||
            (_phase == PetBehaviorPhase.Sit && _sitMs > SeatTransitionMs);
        _seatProgress = Math.Clamp(_seatProgress + (sitting ? dtMs : -dtMs) / SeatTransitionMs, 0, 1);
        if (_perchedId is long id && FindById(surfaces, id) is { Kind: SurfaceKind.WindowTop } edge)
        {
            // 坐姿裙面至鞋底约占带透明边距窗口高度的 18%，底边空间不足时缩短下移量。
            foreach (var area in world.WorkAreas)
            {
                if (!ValidArea(area) || !area.ContainsPoint(CenterX, edge.TopY)) continue;
                // 平台跨过站姿阈值时，抵消鞋底锚点的变化。至少保证头顶完整可见。
                double depth = _height * SeatDepth;
                double target = depth * SmoothStep(_seatProgress) - (NeedsSeat ? depth : 0);
                double room = Math.Max(0, area.Bottom - _height - _top);
                _seatDrop = Math.Max(area.Top - _top, Math.Min(room, target));
                return;
            }
        }
        _seatDrop = 0;
    }

    // 进入窗沿晃腿（Sit）：播放 SitDangle，持续指定时长后自动回 Idle。
    private void EnterSit(double durationMs)
    {
        _phase = PetBehaviorPhase.Sit;
        _sitMs = durationMs;
        _vx = 0.0;
        _vy = 0.0;
    }

    // 窗沿起身时延续收尾的空手坐姿，等鞋子回到平台后再切换站姿。
    private void FinishActivity()
    {
        if (RiseAfterActivity)
            EnterSit(SeatTransitionMs);
        else
            EnterIdle();
    }

    // 播放完整的阅读或编程动作，由播放完成回调收尾。
    private void EnterActivity(PetActionState state)
    {
        _studyRhythm.BeginStudy();
        _detachedWhileStudying = false;
        _phase = PetBehaviorPhase.Activity;
        _activityState = state;
        _lastActivity = _lastChoice = state;
        _activityMs = 18000;
        _vx = 0.0;
        _vy = 0.0;
    }

    private void FinishSteps()
    {
        if (_stepLength <= 0) EnterIdle();
        else _returnMs = 0;
    }

    private void StartWalk(double targetX)
    {
        _walkTargetX = targetX;
        _walkDir = targetX >= CenterX ? +1 : -1;
        _facingRight = _walkDir >= 0;
        _walkMs = 0.0; // 重置起步加速计时
        _returnMs = null;
        _walkDistance = _stepLength = 0;
        _resumeAtMs = 0;
        _stopRemaining = null;
        _turnMs = _availableAnimations == null ? WalkAccelMs : 300;
        // 只在起步时确定步速。白天摸头后步子轻快，犯困时仍按原本的节奏走。
        double lively = Playfulness;
        _cruiseSpeed = _availableAnimations == null ? WalkSpeed :
            Personality.IsNight ? 104 : Lerp(132, WalkSpeed, lively);
        double distance = Math.Abs(_walkTargetX - CenterX);
        if (RecordedWalkEnabled && _height > 0 && distance > 0)
        {
            // 两个支撑段的鞋底每帧后移中位数均为 4 像素，每步 16 帧。
            double steps = Math.Max(1, Math.Round(distance / (64 * _height / 416)));
            _stepLength = distance / steps;
            _resumeAtMs = WalkTurnMs;
            double stepMs = Personality.IsNight ? 610 : Lerp(495, 390, lively);
            _cruiseSpeed = _stepLength * 1000 / stepMs;
        }
        if (_availableAnimations != null && Personality.IsNight)
        {
            // 从终点的支撑脚反推整数个半步态周期。过短的路段不安排休息。
            double halfStride = _stepLength > 0 ? _stepLength : 460 / SpriteTimelinePlayer.StrideTime(1, _height);
            double margin = _stepLength > 0 ? 0 : TurnBackDistance;
            double stop = margin + Math.Round((distance * .5 - margin) / halfStride) * halfStride;
            if (stop >= 48 && distance - stop >= 48) _stopRemaining = stop;
        }
        _phase = PetBehaviorPhase.Walk;
    }

    private void StartFly(PerchSurface target, double targetX)
    {
        CancelRoutine();
        LeaveSeat();
        _justLanded = false;
        _parked = false;
        targetX = ClampCenter(targetX, target);
        _flyTarget = target;
        _flyTargetX = targetX;
        _flyStartX = CenterX;
        _flyStartFootY = FootY;
        double dx = targetX - _flyStartX, dy = target.TopY - _flyStartFootY;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        _flyDuration = Math.Clamp(dist / FlySpeed * 1000.0, 700.0, 2400.0);
        // 等站姿完成下蹲再移动。空中改道、重新抓起和悬停出发都不等待。
        _flyMs = _currentAnim == PetActionState.Idle && _phase != PetBehaviorPhase.Fly
            ? -FlightPreparationMs : 0;
        _perchedId = null;
        _vx = 0.0;
        _vy = 0.0;
        _facingRight = targetX >= _flyStartX;
        _phase = PetBehaviorPhase.Fly;
    }

    private void TransferPerch(PerchSurface s)
    {
        // 只记实际到达过的不同平台。起飞、拖走或途中取消都不会提前记住目标。
        if (_latestSurfaceId != s.SurfaceId)
        {
            _previousSurfaceId = _latestSurfaceId;
            _latestSurfaceId = s.SurfaceId;
        }
        _perchedId = s.SurfaceId;
        _top = s.TopY - _height * FootRatio;
        _prevPerch = s;
    }

    private void LandOn(PerchSurface s)
    {
        _parked = false;
        // 记录落地冲击速度，供 MakeResult 在落地那一帧输出 JustLanded 与真实冲击速度。
        _landImpactVx = _vx;
        _landImpactVy = _vy;
        _justLanded = true;
        TransferPerch(s);
        _left = ClampCenter(CenterX, s) - _width * 0.5;
        _seatProgress = NeedsSeat ? 1 : 0;
        _seatDrop = 0;
        FoldWingsOrIdle();
    }

    private void FoldWingsOrIdle()
    {
        if (!NeedsSeat && _currentAnim == PetActionState.Fly && _availableAnimations?.Contains(PetActionState.Land) == true)
            // 松手后第一拍只发出请求，下一拍才开始正常推进最长 995ms 的收翅。
            EnterEmote(PetActionState.Land, 1000 + MaxStepMs);
        else
            EnterIdle();
    }

    // ---------- 自主决策辅助 ----------

    private bool TryAutoWalk(List<PerchSurface> surfaces)
    {
        if (Nearby is { } local)
        {
            double left = local.WalkTo(_left, _random);
            if (Math.Abs(left - _left) < 40) return false;
            StartWalk(left + _width / 2);
            return true;
        }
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

    internal bool TryNearbyFlight()
    {
        RecordInteraction();
        return StartNearbyFlight();
    }

    private bool StartNearbyFlight()
    {
        if (Nearby is not { } area || _phase == PetBehaviorPhase.Dragged) return false;
        double x = area.HomeLeft, y = area.HomeTop;
        if (Math.Abs(_top - y) < 1)
        {
            // 从家所在高度出发时换一层，下次再飞就回到家。没有足够高度时不勉强起飞。
            var bounds = area.Bounds;
            double minRise = Math.Min(80, _height * .35);
            bool up = y - bounds.Top >= minRise, down = bounds.Bottom - y >= minRise;
            if (!up && !down) return false;
            y = up && (!down || _random.NextDouble() < .5)
                ? Lerp(bounds.Top, y - minRise, _random.NextDouble())
                : Lerp(y + minRise, bounds.Bottom, _random.NextDouble());
            x = Lerp(bounds.Left, bounds.Right, _random.NextDouble());
        }
        double cx = x + _width / 2;
        // 仅用作飞行终点坐标，永远不注册为真实桌面平台。
        StartFly(new PerchSurface(0, SurfaceKind.WindowTop, cx, cx, y + _height * FootRatio), cx);
        return true;
    }

    private bool TryAutoFly(List<PerchSurface> surfaces)
    {
        if (_roamNearby) return StartNearbyFlight();
        var candidates = new List<PerchSurface>();
        PerchSurface? below = null;
        foreach (var s in surfaces)
        {
            if (s.SurfaceId == _perchedId) continue;
            double dx = (s.Left + s.Right) * .5 - CenterX;
            double dy = s.TopY - FootY;
            if (dx * dx + dy * dy < MinFlyDistance * MinFlyDistance) continue;
            // 正上方的窗沿也可探索。近乎垂直落到本屏地面作为备选。
            if (s.Kind == SurfaceKind.TaskbarFloor && Math.Abs(dx) < MinFlyDistance && CenterInSurface(CenterX, s))
                below = s;
            else
                candidates.Add(s);
        }
        if (candidates.Count == 0 && below is PerchSurface ground)
            candidates.Add(ground);
        if (candidates.Count == 0)
        {
            // 单屏没有合适窗口时也能在桌面两侧之间换个位置。
            if (_parkingMode != ParkingMode.StandInPlace) return false;
            foreach (var floor in surfaces)
            {
                if (floor.Kind != SurfaceKind.TaskbarFloor || !CenterInSurface(CenterX, floor)) continue;
                double x = floor.Left + floor.Width * (CenterX < floor.Left + floor.Width / 2 ? .75 : .25);
                if (Math.Abs(x - CenterX) < MinFlyDistance) continue;
                StartFly(floor, x);
                return true;
            }
            return false;
        }

        // 有新去处时避免两站来回飞。只有旧落点时依然允许出发。
        bool Recent(PerchSurface s) => s.SurfaceId == _latestSurfaceId || s.SurfaceId == _previousSurfaceId;
        if (candidates.Count > 1 && candidates.Exists(s => !Recent(s)))
            candidates.RemoveAll(Recent);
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

    // 启动时尚未收到首个 Step。恢复前先加载角色能力，避免把记住的坐姿当成空白悬停。
    internal void RestoreParking(PetSettings settings, WorldSnapshot world, IReadOnlySet<PetActionState> animations)
    {
        _availableAnimations = animations;
        _parkingMode = settings.Parking;
        _roamNearby = settings.RoamNearby && _parkingMode == ParkingMode.StandInPlace;
        EndDrag(world, settings.WindowPerchEnabled);
        SetFrequency(settings);
    }

    /// <summary>切换停放方式时就地重新判断落点，不打断正在进行的拖拽。</summary>
    public void SetParkingMode(ParkingMode mode, WorldSnapshot world, bool windowPerchEnabled)
        => SetParkingMode(mode, world, windowPerchEnabled, false);

    internal void SetParkingMode(ParkingMode mode, WorldSnapshot world, bool windowPerchEnabled, bool nearby)
    {
        nearby &= mode == ParkingMode.StandInPlace;
        if (_parkingMode == mode && _roamNearby == nearby) return;
        CancelRoutine();
        _roamNearby = nearby;
        Nearby = null;
        _parkingMode = mode;
        if (_phase == PetBehaviorPhase.Dragged) return;

        var previous = _phase;
        bool keepSleep = previous == PetBehaviorPhase.Sleep ||
            (previous == PetBehaviorPhase.Emote && _emoteState == PetActionState.Wake);
        LeaveSeat();
        _vx = _vy = 0;
        EndDrag(world, windowPerchEnabled);
        // 重新判断支撑点时保留入睡和起身的播放进度，醒来后完整起身再回待机。
        if (keepSleep) _phase = previous;
    }

    private static (int Min, int Max) PresetRange(ActivityFrequency frequency) => frequency switch
    {
        ActivityFrequency.Relaxed => (35, 70),
        ActivityFrequency.Energetic => (8, 15),
        ActivityFrequency.VeryEnergetic => (3, 6),
        ActivityFrequency.Custom => (PetSettings.DefaultIdleMin, PetSettings.DefaultIdleMax),
        _ => (18, 35)
    };

    public void SetFrequency(ActivityFrequency frequency) => SetIdleRange(PresetRange(frequency));

    // 面板和快捷菜单使用同一份设置。无效输入不打断当前有效的倒计时。
    public void SetFrequency(PetSettings settings)
    {
        if (settings.Frequency != ActivityFrequency.Custom)
            SetFrequency(settings.Frequency);
        else if (PetSettings.ValidIdleRange(settings.CustomIdleMinSeconds, settings.CustomIdleMaxSeconds))
            SetIdleRange((settings.CustomIdleMinSeconds, settings.CustomIdleMaxSeconds));
    }

    private void SetIdleRange((int Min, int Max) seconds)
    {
        if (_idleSeconds == seconds) return;
        _idleSeconds = seconds;
        if (_phase == PetBehaviorPhase.Idle && _followUp == null)
            _decisionMs = RollIdleInterval();
    }

    private double RollIdleInterval()
        => 1000 * (_idleSeconds.Min + _random.NextDouble() * (_idleSeconds.Max - _idleSeconds.Min));

    // ---------- 几何与平台辅助 ----------

    private bool IsGrounded()
        => _phase is PetBehaviorPhase.Idle or PetBehaviorPhase.Walk or PetBehaviorPhase.Emote
            or PetBehaviorPhase.Sleep or PetBehaviorPhase.Sit or PetBehaviorPhase.Activity;

    private double CenterX => _left + _width * 0.5;
    private double FootY => _top + _height * FootRatio;

    private static bool CenterInSurface(double cx, PerchSurface s)
        => cx >= s.Left && cx <= s.Right;

    private static double ClampCenter(double cx, PerchSurface s)
        => s.Right >= s.Left ? Math.Clamp(cx, s.Left, s.Right) : (s.Left + s.Right) * 0.5;

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private static double SmoothStep(double t) => t * t * (3.0 - 2.0 * t);

    // 飞行位移曲线：前 14% 短促发力加速，中段匀速滑翔，最后 28% 柔和减速到停。
    // 速度连续（起点、终点为 0），巡航速度约为平均速度的 1.27 倍；
    // 旧的全段 smoothstep 中段峰值达平均速度 1.5 倍，起步却慢，不像「展翼后滑翔」。
    private static double FlyEase(double t)
    {
        const double Accel = 0.14, Decel = 0.28;
        const double Cruise = 1.0 / (1.0 - Accel / 2.0 - Decel / 2.0);
        t = Math.Clamp(t, 0.0, 1.0);
        if (t < Accel)
        {
            double u = t / Accel;
            return Cruise * Accel * (u * u * u - u * u * u * u / 2.0);
        }
        if (t <= 1.0 - Decel)
            return Cruise * (Accel / 2.0 + (t - Accel));
        double w = (1.0 - t) / Decel;
        return 1.0 - Cruise * Decel * (w * w * w - w * w * w * w / 2.0);
    }

    private static double Sanitize(double v, double fallback)
        => double.IsNaN(v) || double.IsInfinity(v) ? fallback : v;

    private static double SanitizePositive(double v, double fallback)
        => double.IsNaN(v) || double.IsInfinity(v) || v <= 0.0 ? fallback : v;

    private static bool ValidArea(ScreenRect area) =>
        double.IsFinite(area.Right - area.Left) && double.IsFinite(area.Bottom - area.Top) &&
        area.Right > area.Left && area.Bottom > area.Top;

    private static bool ValidSurface(PerchSurface s) =>
        double.IsFinite(s.Right - s.Left) && s.Right >= s.Left && double.IsFinite(s.TopY);

    private List<PerchSurface> AvailableSurfaces(WorldSnapshot world, bool windowPerchEnabled)
    {
        _seatedEdges.Clear();
        var list = new List<PerchSurface>();
        foreach (var s in world.Surfaces)
        {
            if (!windowPerchEnabled && s.Kind != SurfaceKind.TaskbarFloor)
                continue;
            if (!ValidSurface(s))
                continue;
            // DPI 或角色缩放发生变化时，上一份快照中的窗沿可能已不够高。
            if (s.Kind == SurfaceKind.WindowTop && world.WorkAreas.Count > 0)
            {
                double room = double.PositiveInfinity;
                double bottom = double.PositiveInfinity;
                foreach (var area in world.WorkAreas)
                {
                    if (!ValidArea(area)) continue;
                    if (s.Left >= area.Right || s.Right <= area.Left || s.TopY < area.Top || s.TopY >= area.Bottom)
                        continue;
                    room = Math.Min(room, s.TopY - area.Top);
                    bottom = Math.Min(bottom, area.Bottom);
                }
                if (!double.IsFinite(room)) continue;
                if (room < _height * FootRatio)
                {
                    // 对于只能坐的窗沿，统一把鞋底目标移到窗沿以下。飞入、拖放、跟随、
                    // 互动和起飞共用这个物理锚点，不会先站一帧再下沉或离开时向上弹。
                    double foot = s.TopY + _height * SeatDepth;
                    if (room < RequiredClearance(_height, _availableAnimations) ||
                        foot + _height * (1 - FootRatio) > bottom)
                        continue;
                    _seatedEdges.Add(s.SurfaceId);
                    list.Add(s with { TopY = foot });
                    continue;
                }
            }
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
        // 两屏之间的空隙可能没有正下方的平台。自由落体和滑翔都要在越过底边的当帧接住。
        if (newFoot >= _maxY && FindSafeFloor(surfaces, CenterX) is { } floor)
        {
            LandOn(floor);
            return true;
        }
        return false;
    }

    // 只把实际存在的地面当作改道目标。
    private static PerchSurface? FindSafeFloor(List<PerchSurface> surfaces, double cx)
    {
        var floors = new List<PerchSurface>();
        foreach (var s in surfaces)
            if (s.Kind == SurfaceKind.TaskbarFloor)
                floors.Add(s);

        foreach (var f in floors)
            if (CenterInSurface(cx, f))
                return f;

        return floors.Count == 0 ? null : floors.OrderBy(f => DistToRange(cx, f.Left, f.Right)).First();
    }

    private static double DistToRange(double x, double left, double right)
        => x < left ? left - x : x > right ? x - right : 0.0;

    private void UpdateWorldBounds(WorldSnapshot world, List<PerchSurface> surfaces)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var w in world.WorkAreas)
        {
            if (!ValidArea(w)) continue;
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

    private BehaviorStepResult MakeResult(PetActionState? request, bool restart, bool consumeLanded = true)
    {
        bool allow = _phase == PetBehaviorPhase.Idle && !NeedsSeat;
        double vx = _vx, vy = _vy;
        bool landed = false;
        if (_justLanded && consumeLanded)
        {
            // 落地那一帧：输出真实冲击速度并置 JustLanded，随后立即消费（其余帧恒为 false）。
            landed = true;
            vx = _landImpactVx;
            vy = _landImpactVy;
            _justLanded = false;
        }
        return new BehaviorStepResult(_left, _top + _seatDrop, _phase, request, restart, allow, allow, _perchedId, vx, vy, landed);
    }
}
