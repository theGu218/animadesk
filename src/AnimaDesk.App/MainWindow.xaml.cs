using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AnimaDesk.App.Native;
using AnimaDesk.App.Rendering;
using AnimaDesk.App.Services;
using AnimaDesk.Core.Logic;
using AnimaDesk.Core.Models;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using WpfApp = System.Windows.Application;
using WpfCursors = System.Windows.Input.Cursors;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfPoint = System.Windows.Point;

namespace AnimaDesk.App;

public partial class MainWindow : Window
{
    private const double DragThresholdPx = 5.0;
    private const double GazeIdleTimeoutMs = 2800.0;
    private const double CaptureIntervalMs = 120.0;
    private const double DragSmoothingMs = 55.0;
    // 为旋转 ±14°、漂浮 ±6px 与落地 Q 弹留出透明安全画框，确保龙角/尾巴永不被裁切，同时底部贴地不飘脚。
    private const double FramePadHorizontalDip = 26.0;
    private const double FramePadTopDip = 22.0;

    // 摸头 / 戳身回应改用 60fps 网格小动作（旧 5 帧 Jump / WaitConfirm / 旧挥手不再触发）。
    private static readonly DailyGesture[] HeadPatReactions =
    [
        DailyGesture.Greet,
        DailyGesture.HeadTilt
    ];

    private readonly CharacterManifest _manifest;
    private readonly PetSettings _settings;
    private readonly SettingsStore _settingsStore;
    private readonly SpritesheetSlicer _slicer;
    private readonly SpriteTimelinePlayer _player;
    private readonly SpriteTimelinePlayer _flightEyes;
    private readonly GazeTracker _gazeTracker;
    private readonly IdleBlinkController _blinkController = new();
    private readonly MotionFeelEngine _motionFeel = new();
    private readonly TrayIconService _trayService;
    private bool _renderingHooked;
    private TimeSpan _lastRenderingTime = TimeSpan.MinValue;
    private readonly Stopwatch _stopwatch = new();
    private readonly Random _rng = new();
    private readonly DesktopSurfaceProvider _surfaceProvider = new();
    private AutonomousPetBrain? _brain;
    private WorldSnapshot _lastWorld = new([], []);
    private nint _selfHwnd;
    private double _worldAgeMs;
    private WpfPoint _lastPhysical;
    private bool _dpiChanged;

    private readonly ContextMenu _contextMenu;
    private readonly MenuItem _menuSleep;
    private readonly MenuItem _menuLively;
    private readonly MenuItem _menuQuiet;
    private readonly Dictionary<ActivityFrequency, MenuItem> _frequencies = new();
    private readonly Dictionary<ParkingChoice, MenuItem> _parkingModes = new();
    private readonly MenuItem _menuFly = new() { Header = "展翅飞去别处" };
    private readonly MenuItem _dailyMenu = new() { Header = "日常小动作" };
    private bool HasDragonRig => _manifest.Id == "gpt-dragon" &&
        _manifest is { CellWidth: 384, CellHeight: 416, Columns: >= 3 } &&
        _slicer.AvailableAnimations.Contains(PetActionState.Blink);
    private SettingsWindow? _panel;
    private CompanionBubble? _bubble;
    private bool _saveFailed;
    private readonly MenuItem _menuScaleSmall;
    private readonly MenuItem _menuScaleMedium;
    private readonly MenuItem _menuScaleLarge;

    private SpriteFrameRef? _lastRenderedFrame;
    private PoseRenderer? _poses;
    private PoseRenderer Poses => _poses ??= new PoseRenderer(HasDragonRig && _slicer.Rows > 8
        ? _slicer.GetFrame(new GridCoord(8, 0)) : null);
    private bool _isPointerDown;
    private bool _isDragging;
    private bool _pointerDownOnHead;
    private WpfPoint _dragStartPhysical;
    private WpfPoint _grabOffsetDip;
    private WpfPoint _lastDragCursor;
    private long _lastDragTime;
    private System.Windows.Vector _dragVelocity;
    private int _lastCursorPhysX;
    private int _lastCursorPhysY;
    private double _cursorStillMs;
    private bool _cursorInitialized;
    private bool _cleanedUp;

    public MainWindow(
        CharacterManifest manifest,
        string spritesheetPath,
        PetSettings settings,
        SettingsStore settingsStore)
    {
        InitializeComponent();

        _manifest = manifest;
        _settings = settings;
        _settingsStore = settingsStore;

        _slicer = new SpritesheetSlicer(spritesheetPath, _manifest);
        _motionFeel.FlightIncludesHover = _slicer.AvailableAnimations.Contains(PetActionState.Fly)
            && _manifest.Animations[PetActionState.Fly].BakedMotion;
        _player = new SpriteTimelinePlayer(_manifest);
        _flightEyes = new SpriteTimelinePlayer(_manifest);
        _player.OneShotCompleted += state =>
        {
            if (state != PetActionState.Blink)
                _brain?.NotifyOneShotCompleted();
        };
        // 每格 45ms（vsync 下约每 3 帧迈一格）：8 格扫视约 0.4 秒，像一次快速滑移而不是一格一格跳。
        _gazeTracker = new GazeTracker(
            _manifest.LookDirections,
            _manifest.NeutralFrame.ToCoord(),
            deadzoneRadius: 36.0,
            maxLookDistance: 540.0,
            hysteresisDeg: 8.0,
            minHoldMs: 45.0,
            maxStepPerUpdate: 1,
            topDeadConeHalfDeg: 22.0);

        Title = $"AnimaDesk - {_manifest.Name}";
        ApplyScale(_settings.Scale, anchorBottomCenter: false);

        // 初始化极简右键菜单
        (_contextMenu, _menuSleep, _menuLively, _menuQuiet,
            _menuScaleSmall, _menuScaleMedium, _menuScaleLarge) = BuildContextMenu();

        // 初始化系统托盘（使用小白龙正面头像）
        var trayIcon = _slicer.CreateTrayIcon(_manifest.NeutralFrame.ToCoord());
        _trayService = new TrayIconService($"AnimaDesk - {_manifest.Name}", trayIcon);
        _trayService.ToggleVisibilityRequested += () => Dispatcher.Invoke(ToggleVisibility);
        _trayService.RecallRequested += () => Dispatcher.Invoke(RecallToPrimary);
        _trayService.ToggleSleepRequested += () => Dispatcher.Invoke(ToggleSleep);
        _trayService.ParkingChanged += value => Dispatcher.Invoke(() => SetParkingMode(value));
        _trayService.FrequencyChanged += value => Dispatcher.Invoke(() => SetFrequency(value));
        _trayService.ModeChanged += mode => Dispatcher.Invoke(() => SetCompanionMode(mode));
        _trayService.SettingsRequested += () => Dispatcher.Invoke(OpenSettings);
        _trayService.ClickThroughToggled += enabled => Dispatcher.Invoke(() => SetClickThrough(enabled));
        _trayService.ScaleSelected += scale => Dispatcher.Invoke(() => ChangeScaleAndSave(scale));
        _trayService.OpenChatRequested += () => Dispatcher.Invoke(OpenChatGpt);
        _trayService.ExitRequested += () => Dispatcher.Invoke(RequestExit);

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closing += OnWindowClosing;
        Closed += (_, _) => RequestExit();
        IsVisibleChanged += OnVisibilityChanged;

        RenderFrame(_player.CurrentFrameRef);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _selfHwnd = new WindowInteropHelper(this).Handle;
        Win32WindowHelper.ApplyToolWindowStyle(this);
        Win32WindowHelper.SetClickThrough(this, _settings.ClickThroughEnabled);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_brain is not null)
            return;

        RestoreOrPlaceInitialPosition();
        CaptureWorld();
        var rect = ReadPhysicalBounds();
        _lastPhysical = new WpfPoint(rect.Left, rect.Top);
        _brain = new AutonomousPetBrain(rect.Left, rect.Top, rect.Width, rect.Height);
        _brain.DailyGesturesEnabled = HasDragonRig;
        _brain.RecordedWalkEnabled = HasDragonRig && _slicer.HasWalkClip &&
            _slicer.AvailableAnimations.Contains(PetActionState.RunLeft) &&
            _slicer.AvailableAnimations.Contains(PetActionState.RunRight);
        _brain.RecordedTurnLeftEnabled = HasDragonRig && _slicer.HasTurnLeftClip;
        // 右向镜像版 turn-right-v1 在出口换向段（玫瑰发饰/尾巴左右换边）有重影（用户 2027-01-01 验收不通过），
        // 先停用：右向回正仍走 walk-v1 自带的 0..31 真实右转序列（0.7 秒）。等拿到真正的右转素材再接。
        _brain.RecordedTurnRightEnabled = false;
        if (HasDragonRig && _motionFeel.FlightIncludesHover &&
            _slicer.AvailableAnimations.Contains(PetActionState.Land))
        {
            // 小翼起飞的前五格下蹲蓄力，鞋底仍接触平台。
            _brain.FlightPreparationMs = _manifest.Animations[PetActionState.Fly].TakeoffFrames?
                .Take(5).Sum(f => f.DurationMs) ?? 0;
        }
        _brain.RestoreParking(_settings, _lastWorld, _slicer.AvailableAnimations);
        _brain.UpdateClock(_settings, DateTime.Now, Environment.TickCount64);
        MoveIfNeeded(_brain.Body.Left, _brain.Body.Top);
        _stopwatch.Restart();
    }

    private void CaptureWorld()
    {
        // 采集时先保留坐姿可能用到的窗沿，行为层按实时缩放和可用动作二次核对。
        double clearance = AutonomousPetBrain.RequiredClearance(ReadPhysicalBounds().Height, _slicer.AvailableAnimations);
        _lastWorld = _surfaceProvider.Capture(_selfHwnd, clearance);
        _worldAgeMs = 0;
        _brain?.UpdateClock(_settings, DateTime.Now, Environment.TickCount64);
    }

    private ScreenRect ReadPhysicalBounds()
    {
        if (Win32WindowHelper.TryGetPhysicalRect(_selfHwnd, out var rect))
            return rect;

        var origin = PointToScreen(default);
        var dpi = VisualTreeHelper.GetDpi(this);
        return new ScreenRect(origin.X, origin.Y, origin.X + Width * dpi.DpiScaleX, origin.Y + Height * dpi.DpiScaleY);
    }

    private void MoveIfNeeded(double left, double top)
    {
        // 与上次实际发送的整数位置比较，让亚像素位移可以逐帧积累。
        if (Math.Abs(left - _lastPhysical.X) <= 0.5 && Math.Abs(top - _lastPhysical.Y) <= 0.5)
            return;
        _lastPhysical = new WpfPoint(Math.Round(left), Math.Round(top));
        Win32WindowHelper.MovePhysical(this, left, top);
    }

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_cleanedUp)
            return;

        if (IsVisible)
        {
            _worldAgeMs = CaptureIntervalMs;
            _stopwatch.Restart();
            HookRendering();
        }
        else
        {
            UnhookRendering();
            _brain?.SuspendAttention();
            _stopwatch.Stop();
            _slicer.TrimIdle(Environment.TickCount64, immediate: true);
            _bubble?.Hide();
            ResetIdleEffects();
            _motionFeel.Reset();
            ApplyMotionTransform(new MotionTransform(0, 0, 1, 1, 0));
            if (SpriteImage.IsMouseCaptured)
                SpriteImage.ReleaseMouseCapture();
        }
        SyncMenus();
    }

    private void RestoreOrPlaceInitialPosition()
    {
        double scale = Win32WindowHelper.SystemScale;
        if (_settings.LastLeft is double left && _settings.LastTop is double top &&
            IsReasonablyVisibleOnVirtualScreen(left * scale, top * scale))
        {
            Win32WindowHelper.MovePhysical(this, left * scale, top * scale);
            return;
        }

        PlaceOnPrimary();
    }

    private void PlaceOnPrimary()
    {
        double scale = Win32WindowHelper.SystemScale;
        var primary = System.Windows.Forms.Screen.PrimaryScreen ?? System.Windows.Forms.Screen.FromHandle(_selfHwnd);
        var workArea = primary.WorkingArea;
        var rect = ReadPhysicalBounds();
        Win32WindowHelper.MovePhysical(this, Math.Max(workArea.Left, workArea.Right - rect.Width - 60 * scale),
            Math.Max(workArea.Top, workArea.Bottom - rect.Height * AutonomousPetBrain.FootRatio));
    }

    private bool IsReasonablyVisibleOnVirtualScreen(double left, double top)
    {
        // 不规则排列的双屏之间可能有空洞，逐屏检查实际工作区。
        var dpi = VisualTreeHelper.GetDpi(this);
        foreach (var screen in System.Windows.Forms.Screen.AllScreens)
        {
            var area = screen.WorkingArea;
            if (left + Width * dpi.DpiScaleX > area.Left + 24 && left < area.Right - 24 &&
                top + Height * dpi.DpiScaleY > area.Top + 24 && top < area.Bottom - 24)
                return true;
        }
        return false;
    }

    // 主渲染、微动与行为循环跟随显示器刷新（vsync），不再用固定 16ms 定时器。
    private void HookRendering()
    {
        if (_renderingHooked) return;
        _renderingHooked = true;
        CompositionTarget.Rendering += OnTick;
    }

    private void UnhookRendering()
    {
        if (!_renderingHooked) return;
        _renderingHooked = false;
        _lastRenderingTime = TimeSpan.MinValue;
        CompositionTarget.Rendering -= OnTick;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_brain is null || !IsVisible)
            return;

        // WPF 同一帧内可能多次触发 CompositionTarget.Rendering，按 RenderingTime 去重避免重复推进。
        if (e is RenderingEventArgs re)
        {
            if (re.RenderingTime == _lastRenderingTime)
                return;
            _lastRenderingTime = re.RenderingTime;
        }

        double deltaMs = _stopwatch.Elapsed.TotalMilliseconds;
        _stopwatch.Restart();
        // 防休眠唤醒后单帧 delta 过大
        if (deltaMs > 250.0)
            deltaMs = 250.0;

        _worldAgeMs += deltaMs;
        bool sampleAttention = _worldAgeMs >= CaptureIntervalMs;
        if (sampleAttention)
        {
            CaptureWorld();
            _slicer.TrimIdle(Environment.TickCount64);
        }
        if (_dpiChanged)
            SyncPhysicalSize();

        // 先结束上一帧的动作，让互动完成回调在本帧就能恢复悬停，避免闪过站立帧。
        if (_brain.ShouldAdvanceTimeline(_player.CurrentState)) _player.Advance(deltaMs);
        _brain.HoldingPose = _player.Patting;
        if (sampleAttention) ObserveAttention();
        var prevPhase = _brain.Phase;
        var step = _brain.Step(
            deltaMs,
            _lastWorld,
            _settings.Mode,
            _settings.WindowPerchEnabled,
            _settings.ActiveFlightPreference,
            _slicer.AvailableAnimations);

        if (step.Phase == PetBehaviorPhase.Walk) UpdateSteps(step, deltaMs);

        if ((prevPhase == PetBehaviorPhase.Sleep) != (step.Phase == PetBehaviorPhase.Sleep))
            SyncMenus();

        MoveIfNeeded(step.Left, step.Top);

        if (step.Phase != PetBehaviorPhase.Walk && step.RequestedAnimation.HasValue)
        {
            // 菜单点播会在本帧开始前进入飞行，以当前画面判断是否仍站立。
            bool departing = (step.Phase == PetBehaviorPhase.Fly ||
                (step.Phase == PetBehaviorPhase.Dragged && _motionFeel.FlightIncludesHover)) &&
                (_player.CurrentState is PetActionState.Idle or PetActionState.Blink) &&
                HasDragonRig && _slicer.AvailableAnimations.Contains(PetActionState.Land);
            _player.Play(step.RequestedAnimation.Value, restartIfSame: step.RestartAnimation);
            if (departing) _player.OpenWings();
            if (step.Phase == PetBehaviorPhase.Activity)
                Speak(_player.CurrentState == PetActionState.ReadBook ? CompanionMoment.Reading : CompanionMoment.Coding);
            else if (step is { Phase: PetBehaviorPhase.Emote, RequestedAnimation: PetActionState.Yawn })
                Speak(CompanionMoment.Yawn);
        }

        // 鼠标立即接管位置，保留小翼的当前姿势。旧图集仍直接进入悬停。
        if (step.Phase == PetBehaviorPhase.Dragged && !_motionFeel.FlightIncludesHover)
            _player.CancelOpening();
        var frameToRender = _player.CurrentFrameRef;

        bool idle = !_player.Patting && !_player.IsPlayingOneShot && _player.CurrentState == PetActionState.Idle;
        bool isLooking = false;
        if (step.AllowGaze && _settings.GazeFollowEnabled && idle)
        {
            isLooking = TryComputeGaze(deltaMs, out var gazeFrame);
            if (isLooking)
                frameToRender = new SpriteFrameRef(null, gazeFrame.Row, gazeFrame.Column);
        }
        else
        {
            _gazeTracker.Reset();
        }

        int beforeLoad = _slicer.LoadAttempts;
        // 站坐交接时脸随颈部下沉，固定位置的眼皮要等坐稳后才能叠加。
        bool flying = _player.CurrentState == PetActionState.Fly;
        bool seated = _player.CurrentState == PetActionState.SitDangle && _brain.SeatTransition(_player) == null;
        bool needsEyeLayer = (flying || _player.CurrentState == PetActionState.Land)
            && !_manifest.Animations[_player.CurrentState].BakedMotion;
        if ((needsEyeLayer || seated) &&
            _slicer.AvailableAnimations.Contains(PetActionState.FlyBlink))
        {
            if (_flightEyes.IsPlayingOneShot) _flightEyes.Advance(deltaMs);
            if (_blinkController.Tick(deltaMs, !_flightEyes.IsPlayingOneShot))
                _flightEyes.Play(PetActionState.FlyBlink);
            FlightEyes.Source = _flightEyes.IsPlayingOneShot ? _slicer.GetOverlayFrame(_flightEyes.CurrentFrameRef) : null;
        }
        else
        {
            if (_flightEyes.IsPlayingOneShot) _flightEyes.Play(PetActionState.Idle);
            FlightEyes.Source = null;
            if (step.AllowBlink && !isLooking && _blinkController.Tick(deltaMs, idle) &&
                _slicer.AvailableAnimations.Contains(PetActionState.Blink))
            {
                _player.Play(PetActionState.Blink);
                frameToRender = _player.CurrentFrameRef;
            }
        }

        // 驱动二阶弹簧生命感微动（呼吸、步行重心、飞行前倾、拖拽钟摆、落地 Q 弹）。
        var motionPhase = flying && step.Phase == PetBehaviorPhase.Idle ? PetBehaviorPhase.Fly : step.Phase;
        var motion = _motionFeel.Update(deltaMs, motionPhase, step.VelocityX, step.VelocityY, step.JustLanded);
        // 开心小跳：腾空位移与挤压拉伸叠加在弹簧微动之上，仍以脚底为锚点。
        var hop = _brain.DailyPose;
        if (hop is { Kind: DailyGesture.HappyHop } jump)
            motion = new MotionTransform(motion.OffsetX, motion.OffsetY, motion.ScaleX * jump.HopScaleX,
                motion.ScaleY * jump.HopScaleY, motion.RotationDeg);
        ApplyMotionTransform(motion, hop?.HopLift ?? 0);

        RenderFrame(frameToRender);
        // 首次同步解码消耗的时间不能让下一次 Tick 越过开头几格。
        if (_slicer.LoadAttempts != beforeLoad) _stopwatch.Restart();
        if (_bubble?.IsVisible == true)
        {
            if (step.Phase is PetBehaviorPhase.Dragged or PetBehaviorPhase.Fly or PetBehaviorPhase.Fall
                or PetBehaviorPhase.Sleep or PetBehaviorPhase.WingCatch)
                _bubble.Hide();
            else
                _bubble.Follow(ReadPhysicalBounds(), _selfHwnd, Opacity, Environment.TickCount64);
        }
    }

    private void ObserveAttention()
    {
        if (_brain is null) return;
        if (_settings.Mode == CompanionMode.Quiet ||
            _brain.Phase == PetBehaviorPhase.Sleep)
        {
            _brain.SuspendAttention();
            return;
        }
        (double X, double Y)? cursor = null;
        if (_settings.GazeFollowEnabled && !_settings.ClickThroughEnabled &&
            Win32WindowHelper.TryGetCursorPhysicalPosition(out int x, out int y))
            cursor = (x, y);
        var cue = _brain.ObserveAttention(_settings, Environment.TickCount64, cursor,
            Win32WindowHelper.InputIdleMs(), _isPointerDown || _contextMenu.IsOpen);
        if (cue == AttentionCue.Welcome) Speak(CompanionMoment.Welcome);
    }

    private void Speak(CompanionMoment moment)
    {
        if (!IsVisible || _brain is null) return;
        long now = Environment.TickCount64;
        if (_brain.Personality.TryLine(_settings, moment, now) is not { } line) return;
        _bubble ??= new CompanionBubble();
        _bubble.Present(line, now);
    }

    private void ApplyMotionTransform(MotionTransform xf, double liftDip = 0)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        MotionScale.ScaleX = xf.ScaleX;
        MotionScale.ScaleY = xf.ScaleY;
        MotionRotate.Angle = xf.RotationDeg;
        MotionTranslate.X = xf.OffsetX / dpi.DpiScaleX;
        MotionTranslate.Y = xf.OffsetY / dpi.DpiScaleY - liftDip * _settings.Scale;
    }

    private bool TryComputeGaze(double deltaMs, out GridCoord gazeFrame)
    {
        gazeFrame = default;
        if (!Win32WindowHelper.TryGetCursorPhysicalPosition(out int curX, out int curY))
            return false;

        if (!_cursorInitialized)
        {
            _lastCursorPhysX = curX;
            _lastCursorPhysY = curY;
            _cursorInitialized = true;
            _cursorStillMs = 0;
        }
        else if (Math.Abs(curX - _lastCursorPhysX) > 2 || Math.Abs(curY - _lastCursorPhysY) > 2)
        {
            _lastCursorPhysX = curX;
            _lastCursorPhysY = curY;
            _cursorStillMs = 0;
        }
        else
        {
            _cursorStillMs += deltaMs;
        }

        // 鼠标长时间完全不动时，自然回到轻松的 Idle 眨眼呼吸，一动鼠标她就抬头看你
        if (_cursorStillMs >= GazeIdleTimeoutMs)
        {
            _gazeTracker.Reset();
            return false;
        }

        // 以实际排版后的图像为准，不受窗口透明缓冲留白影响。
        var eyeCenterDip = new WpfPoint(SpriteImage.ActualWidth * 0.5, SpriteImage.ActualHeight * 0.38);
        var eyeCenterPhys = SpriteImage.PointToScreen(eyeCenterDip);

        double dx = curX - eyeCenterPhys.X;
        double dy = curY - eyeCenterPhys.Y;

        var result = _gazeTracker.Update(dx, dy, deltaMs);
        if (!result.IsLooking)
            return false;

        gazeFrame = result.Frame;
        return true;
    }

    private void UpdateSteps(BehaviorStepResult step, double deltaMs)
    {
        if (_brain == null) return;
        if (step.RequestedAnimation is { } walk)
        {
            _player.Play(walk, restartIfSame: step.RestartAnimation);
            if (HasDragonRig && !_brain.RecordedWalkEnabled)
                _player.AlignLastStep(_brain.WalkRemaining, _brain.Body.Height);
            return;
        }
        if (_brain.RecordedWalkEnabled) return;
        // 只累计脚下走过的距离，不计窗沿平移和跨屏高度差。
        double distance = Math.Abs(step.VelocityX) * Math.Min(deltaMs, 100) / 1000;
        _player.Advance(SpriteTimelinePlayer.StrideTime(distance, _brain.Body.Height));
    }

    private void RenderFrame(SpriteFrameRef frameRef)
    {
        if (HasDragonRig && _brain?.SeatTransition(_player) is double sit &&
            _slicer.AvailableAnimations.Contains(PetActionState.SitDangle))
        {
            _lastRenderedFrame = null;
            SpriteImage.Source = Poses.Seat(_slicer.GetFrame(new GridCoord(0, 0)),
                _slicer.GetFrame(frameRef), sit);
            return;
        }
        if (_brain?.DailyPose is { } pose)
        {
            _lastRenderedFrame = null;
            if (pose.Kind == DailyGesture.BodyStretch && HasDragonRig && _slicer.StretchFrames is { } frames)
            {
                SpriteImage.Source = frames[(int)Math.Round(pose.StretchProgress * (frames.Length - 1))];
                return;
            }
            SpriteImage.Source = Poses.Daily(_slicer.GetFrame(new SpriteFrameRef(null, 0, 0)),
                _slicer.GetFrame(new GridCoord(0, 1)), _slicer.GetFrame(new GridCoord(0, 2)), pose);
            return;
        }
        if (_player.Patting && _manifest.Animations[_player.CurrentState] is { ClosedEyesCell: int cell } anim)
        {
            int columns = anim.Columns ?? _manifest.Columns;
            var eyes = new SpriteFrameRef(anim.Sheet, cell / columns, cell % columns);
            _lastRenderedFrame = null;
            var body = _slicer.GetFrame(frameRef);
            SpriteImage.Source = Poses.Render(body, _slicer.GetOverlayFrame(eyes) ?? body,
                _player.CurrentState, _player.PatElapsedMs);
            return;
        }
        if (_brain?.Phase == PetBehaviorPhase.Walk && _manifest.Id == "gpt-dragon" &&
            _player.CurrentState is PetActionState.RunLeft or PetActionState.RunRight)
        {
            int direction = _player.CurrentState == PetActionState.RunRight ? 1 : -1;
            _lastRenderedFrame = null;
            if (_brain.RecordedWalkEnabled && _brain.RecordedWalkFrame is int index)
            {
                // 停步回正优先走真实转身图集（左 turn-left-v1；右为镜像 turn-right-v1）；缺失或加载失败时回落旧序列。
                if (_brain.RecordedTurnFrame is int turnCell &&
                    (direction < 0 ? _slicer.TurnLeftFrames : _slicer.TurnRightFrames) is { } turnFrames)
                {
                    SpriteImage.Source = turnFrames[turnCell];
                    return;
                }
                if (_slicer.WalkFrames is { } walk)
                {
                    SpriteImage.Source = walk[index];
                    return;
                }
                // 头部正常但像素损坏时，从这一帧起恢复原来的骨骼步态。
                _brain.RecordedWalkEnabled = false;
                _brain.RecordedTurnLeftEnabled = false;
                _brain.RecordedTurnRightEnabled = false;
            }
            if (HasDragonRig && _brain.TurnProgress is double turn && _manifest.LookDirections.FirstOrDefault(
                look => look.AngleDeg == (direction > 0 ? 90 : 270)) is { } gaze)
                SpriteImage.Source = Poses.Turn(_slicer.GetFrame(new GridCoord(0, 0)),
                    _slicer.GetFrame(new GridCoord(gaze.Row, gaze.Column)), _slicer.GetFrame(frameRef),
                    direction, _player.CurrentFrameIndex, _player.FrameProgress, turn);
            else
                SpriteImage.Source = Poses.Stride(_slicer.GetFrame(frameRef), direction,
                    _player.CurrentFrameIndex, _player.FrameProgress);
            return;
        }
        if (HasDragonRig && _player.CurrentState == PetActionState.Blink)
        {
            _lastRenderedFrame = null;
            SpriteImage.Source = Poses.Blink(_slicer.GetFrame(new SpriteFrameRef(null, 0, 0)),
                _slicer.GetFrame(new GridCoord(0, 1)), _slicer.GetFrame(new GridCoord(0, 2)),
                _player.CurrentFrameIndex, _player.FrameProgress);
            return;
        }
        if (_lastRenderedFrame == frameRef)
            return;
        _lastRenderedFrame = frameRef;
        SpriteImage.Source = _slicer.GetFrame(frameRef);
    }

    #region 鼠标交互（摸头与戳身 / 叫醒 / 拖拽悬空 / Ctrl+滚轮缩放 / 右键菜单）

    private void SpriteImage_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_brain is null || _settings.ClickThroughEnabled ||
            !Win32WindowHelper.TryGetCursorPhysicalPosition(out int x, out int y) ||
            !SpriteImage.CaptureMouse())
            return;

        var localPt = e.GetPosition(SpriteImage);
        _pointerDownOnHead = SpriteImage.ActualHeight > 0 && (localPt.Y / SpriteImage.ActualHeight) < 0.48;

        _isPointerDown = true;
        _isDragging = false;
        _dragStartPhysical = new WpfPoint(x, y);
        _grabOffsetDip = PointFromScreen(_dragStartPhysical);
        _lastDragCursor = _dragStartPhysical;
        _lastDragTime = Stopwatch.GetTimestamp();
        _dragVelocity = default;
        e.Handled = true;
    }

    private void SpriteImage_MouseMove(object sender, WpfMouseEventArgs e)
    {
        if (_brain is null || !_isPointerDown || e.LeftButton != MouseButtonState.Pressed ||
            !Win32WindowHelper.TryGetCursorPhysicalPosition(out int x, out int y))
            return;

        double dx = x - _dragStartPhysical.X;
        double dy = y - _dragStartPhysical.Y;

        if (!_isDragging && Math.Sqrt(dx * dx + dy * dy) >= DragThresholdPx)
        {
            _isDragging = true;
            _player.CancelHeadPat();
            ResetIdleEffects();
            var rect = ReadPhysicalBounds();
            _brain.BeginDrag(rect.Left, rect.Top);
            SyncMenus();
            Cursor = WpfCursors.SizeAll;
        }

        if (_isDragging)
            UpdateDragPosition(new WpfPoint(x, y));

        e.Handled = true;
    }

    private void UpdateDragPosition(WpfPoint cursor)
    {
        // 按真实采样间隔平滑物理速度，松手前停顿会自然消除上次甩动的惯性。
        long now = Stopwatch.GetTimestamp();
        double elapsedMs = Math.Max(0.1, Stopwatch.GetElapsedTime(_lastDragTime, now).TotalMilliseconds);
        var velocity = (cursor - _lastDragCursor) * (1000.0 / elapsedMs);
        _dragVelocity += (velocity - _dragVelocity) * (1 - Math.Exp(-elapsedMs / DragSmoothingMs));
        if (elapsedMs >= 120 && cursor == _lastDragCursor)
            _dragVelocity = default; // 停顿后松手，清除上一次快速拖动的惯性。
        _lastDragTime = now;
        _lastDragCursor = cursor;

        // 只缩放窗口内的抓取偏移，跨屏时不把尺寸变化计入甩手速度。
        var dpi = VisualTreeHelper.GetDpi(this);
        double left = cursor.X - _grabOffsetDip.X * dpi.DpiScaleX;
        double top = cursor.Y - _grabOffsetDip.Y * dpi.DpiScaleY;
        _brain!.UpdateDrag(left, top, _dragVelocity.X, _dragVelocity.Y);
        MoveIfNeeded(left, top);
    }

    private void SpriteImage_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPointerDown)
            return;

        EndPointerInteraction(allowClick: true);
        e.Handled = true;
    }

    private void SpriteImage_LostMouseCapture(object sender, WpfMouseEventArgs e)
    {
        if (_isPointerDown)
            EndPointerInteraction(allowClick: false);
    }

    private void EndPointerInteraction(bool allowClick)
    {
        // 释放捕获会同步触发丢失捕获事件，先保存并清空拖拽状态。
        bool wasDragging = _isDragging;
        bool wasHeadPat = _pointerDownOnHead;
        _isPointerDown = false;
        _isDragging = false;
        if (SpriteImage.IsMouseCaptured)
            SpriteImage.ReleaseMouseCapture();
        Cursor = WpfCursors.Arrow;

        if (wasDragging && _brain is not null)
        {
            var cursor = allowClick && Win32WindowHelper.TryGetCursorPhysicalPosition(out int x, out int y)
                ? new WpfPoint(x, y) : _lastDragCursor;
            UpdateDragPosition(cursor);
            CaptureWorld();
            _brain.EndDrag(_lastWorld, _settings.WindowPerchEnabled);
            MoveIfNeeded(_brain.Body.Left, _brain.Body.Top);
            SavePosition();
        }
        else if (allowClick && _brain is not null)
        {
            // 睡着时点一下温柔叫醒，不再强行跳来跳去。
            if (_brain.Phase == PetBehaviorPhase.Sleep)
            {
                _motionFeel.TriggerPatBounce();
                _brain.WakeUp();
                if (_brain.Phase == PetBehaviorPhase.Idle) PlayDailyReaction(DailyGesture.Greet);
                SyncMenus();
                return;
            }

            long now = Environment.TickCount64;
            if (!wasHeadPat)
            {
                // 仅在戳身被实际接受（非委屈冷却 / 非忙碌）时才做 Q 弹反馈，避免拒收动作时仍被压扁弹一下。
                if (_brain.Poke(now))
                {
                    _motionFeel.TriggerPatBounce();
                    _player.CancelHeadPat();
                    ResetIdleEffects();
                }
                return;
            }

            _motionFeel.TriggerPatBounce();
            _brain.Personality.Pat(now);
            if (_brain.Phase is PetBehaviorPhase.Activity or PetBehaviorPhase.Idle)
            {
                Speak(CompanionMoment.Pat);
                // 刚切入或即将合书时也保留学习进度。没有剩余安全姿势时只做轻微回弹。
                if (_player.RequestHeadPat() || _brain.Phase == PetBehaviorPhase.Activity)
                    return;
            }

            if (_brain.Phase == PetBehaviorPhase.Idle || _brain.DailyPose.HasValue)
                PlayDailyReaction(_brain.Personality.Upset > 0 ? DailyGesture.SlowBlink :
                    HeadPatReactions[_rng.Next(HeadPatReactions.Length)]);
        }
    }

    private void SpriteImage_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
            return;

        double step = e.Delta > 0 ? 0.1 : -0.1;
        double target = Math.Round((_settings.Scale + step) * 20.0) / 20.0;
        ChangeScaleAndSave(target);
        e.Handled = true;
    }

    private void SpriteImage_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_settings.ClickThroughEnabled || _isPointerDown)
            return;

        SyncMenus();
        _contextMenu.PlacementTarget = SpriteImage;
        _contextMenu.IsOpen = true;
        e.Handled = true;
    }

    #endregion

    #region 极简右键菜单与状态同步

    private (ContextMenu, MenuItem, MenuItem, MenuItem, MenuItem, MenuItem, MenuItem) BuildContextMenu()
    {
        var menu = new ContextMenu();

        var sleep = new MenuItem { Header = "哄她睡觉" };
        sleep.Click += (_, _) => ToggleSleep();

        var lively = new MenuItem { Header = "活泼自由模式", IsCheckable = true };
        lively.Click += (_, _) => SetCompanionMode(CompanionMode.Lively);

        var quiet = new MenuItem { Header = "安静陪伴模式", IsCheckable = true };
        quiet.Click += (_, _) => SetCompanionMode(CompanionMode.Quiet);

        var scaleRoot = new MenuItem { Header = "调整大小（Ctrl+滚轮）" };
        var sSmall = new MenuItem { Header = "小 (75%)", IsCheckable = true };
        sSmall.Click += (_, _) => ChangeScaleAndSave(0.75);
        var sMid = new MenuItem { Header = "中 (100%)", IsCheckable = true };
        sMid.Click += (_, _) => ChangeScaleAndSave(1.0);
        var sLarge = new MenuItem { Header = "大 (135%)", IsCheckable = true };
        sLarge.Click += (_, _) => ChangeScaleAndSave(1.35);
        scaleRoot.Items.Add(sSmall);
        scaleRoot.Items.Add(sMid);
        scaleRoot.Items.Add(sLarge);

        var actionRoot = new MenuItem { Header = "互动小动作" };
        if (HasDragonRig)
        {
            void AddDaily(string label, DailyGesture kind) => _dailyMenu.Items.Add(MakeDailyItem(label, kind));
            AddDaily("偷偷瞄尾巴", DailyGesture.TailPeek);
            AddDaily("舒展小翅膀", DailyGesture.WingStretch);
            AddDaily("困得点点头", DailyGesture.DrowsyNod);
            AddDaily("慢悠悠地眨眼", DailyGesture.SlowBlink);
            AddDaily("偷偷看你", DailyGesture.ShyGlance);
            AddDaily("轻摆尾尖", DailyGesture.TailSway);
            AddDaily("抖抖一侧翅膀", DailyGesture.WingFlick);
            AddDaily("换一只脚站", DailyGesture.WeightShift);
            AddDaily("理理袖口", DailyGesture.CuffTidy);
            AddDaily("伸个懒腰", DailyGesture.BodyStretch);
            AddDaily("揉揉眼睛", DailyGesture.EyeRub);
            actionRoot.Items.Add(_dailyMenu);
        }
        if (HasDragonRig)
        {
            // 旧 5～7 帧图集（挥手 / 开心跳 / 歪头 / 垂翅委屈）改为 60fps 网格小动作。
            actionRoot.Items.Add(MakeDailyItem("挥手打招呼", DailyGesture.Greet));
            actionRoot.Items.Add(MakeDailyItem("开心跳一下", DailyGesture.HappyHop));
            actionRoot.Items.Add(MakeDailyItem("歪头看你", DailyGesture.HeadTilt));
        }
        // 托腮思考：用原画首帧图生视频的 think-v3（104 帧×30ms，人物与原画一致）；左右张望仍走原画网格小动作。
        actionRoot.Items.Add(MakeActionItem("托腮思考", PetActionState.Think));
        if (HasDragonRig) actionRoot.Items.Add(MakeDailyItem("左右张望", DailyGesture.Review));
        else actionRoot.Items.Add(MakeActionItem("转身张望", PetActionState.Review));
        if (HasDragonRig) actionRoot.Items.Add(MakeDailyItem("垂翅委屈", DailyGesture.Droop));
        else actionRoot.Items.Add(MakeActionItem("垂翅委屈", PetActionState.Sad));
        void AddOptionalAction(string label, PetActionState state)
        {
            if (!_slicer.AvailableAnimations.Contains(state)) return;
            var item = MakeActionItem(label, state);
            actionRoot.Items.Add(item);
            // 有些损坏只有首次解码才能发现，重新打开菜单时同步可用性。
            menu.Opened += (_, _) => item.Visibility =
                _slicer.AvailableAnimations.Contains(state) ? Visibility.Visible : Visibility.Collapsed;
        }
        AddOptionalAction("困了，打个哈欠", PetActionState.Yawn);
        AddOptionalAction("坐着晃腿", PetActionState.SitDangle);
        AddOptionalAction("捧书看书", PetActionState.ReadBook);
        AddOptionalAction("认真写代码", PetActionState.Coding);
        _menuFly.Click += (_, _) => FlyElsewhere();
        actionRoot.Items.Add(_menuFly);
        actionRoot.Items.Add(new Separator());
        if (HasDragonRig) actionRoot.Items.Add(MakeDailyItem("预演：新消息提醒动作", DailyGesture.Notice));
        else actionRoot.Items.Add(MakeActionItem("预演：新消息提醒动作", PetActionState.Notify));

        var settings = new MenuItem { Header = "设置中心" };
        settings.Click += (_, _) => OpenSettings();

        var hide = new MenuItem { Header = "隐藏到托盘" };
        hide.Click += (_, _) => ToggleVisibility();

        var exit = new MenuItem { Header = "退出 AnimaDesk" };
        exit.Click += (_, _) => RequestExit();

        menu.Items.Add(actionRoot);
        menu.Items.Add(sleep);
        menu.Items.Add(new Separator());
        var modeMenu = new MenuItem { Header = "陪伴模式" };
        modeMenu.Items.Add(lively);
        modeMenu.Items.Add(quiet);
        menu.Items.Add(modeMenu);
        var parkingMenu = new MenuItem { Header = "停放模式" };
        foreach (var (mode, label) in TrayIconService.ParkingOptions)
        {
            var item = new MenuItem { Header = label, IsCheckable = true };
            item.Click += (_, _) => SetParkingMode(mode);
            _parkingModes.Add(mode, item);
            parkingMenu.Items.Add(item);
        }
        menu.Items.Add(parkingMenu);

        var frequencyMenu = new MenuItem { Header = "活跃频率" };
        foreach (var (frequency, label) in TrayIconService.FrequencyOptions)
        {
            var item = new MenuItem { Header = label, IsCheckable = true };
            item.Click += (_, _) => SetFrequency(frequency);
            _frequencies.Add(frequency, item);
            frequencyMenu.Items.Add(item);
        }
        menu.Items.Add(frequencyMenu);
        menu.Items.Add(scaleRoot);
        menu.Items.Add(new Separator());
        menu.Items.Add(settings);
        menu.Items.Add(hide);
        menu.Items.Add(exit);

        return (menu, sleep, lively, quiet, sSmall, sMid, sLarge);
    }

    private void ResetIdleEffects()
    {
        _blinkController.Reset();
        _gazeTracker.Reset();
        _cursorInitialized = false;
    }

    private void PlayInteraction(PetActionState state)
    {
        ResetIdleEffects();
        _brain?.NotifyOneShotStarted(state);
        if (_brain?.Phase is PetBehaviorPhase.Emote or PetBehaviorPhase.Activity && _player.CurrentState == state)
            _player.Play(state, restartIfSame: true);
    }

    private void ToggleSleep()
    {
        if (_brain is null || _isDragging)
            return;

        // 隐藏后桌面快照停止刷新，托盘叫醒从实际点击时刻计时。
        _brain.UpdateClock(_settings, DateTime.Now, Environment.TickCount64);
        ResetIdleEffects();
        if (_brain.Phase == PetBehaviorPhase.Sleep)
        {
            _brain.WakeUp();
            _motionFeel.TriggerPatBounce();
            if (_brain.Phase == PetBehaviorPhase.Idle) PlayDailyReaction(DailyGesture.Greet);
        }
        else
        {
            _brain.EnterSleep();
        }
        SyncMenus();
    }

    private void FlyElsewhere()
    {
        if (_brain is null || _isDragging)
            return;

        if (_brain.Phase == PetBehaviorPhase.Sleep)
            _brain.WakeUp();

        if (_settings.Choice == ParkingChoice.Nearby)
        {
            if (_brain.TryNearbyFlight()) ResetIdleEffects();
            SyncMenus();
            return;
        }
        CaptureWorld();
        var body = _brain.Body;
        var screen = System.Windows.Forms.Screen.FromHandle(_selfHwnd).WorkingArea;
        PerchSurface? otherFloor = null;
        PerchSurface? localFloor = null;
        foreach (var surface in _lastWorld.Surfaces)
        {
            if (surface.Kind == SurfaceKind.WindowTop)
            {
                if (!_settings.WindowPerchEnabled || surface.SurfaceId == body.PerchedSurfaceId)
                    continue;
                ResetIdleEffects();
                _brain.ForceFlyTo(surface, (surface.Left + surface.Right) / 2);
                SyncMenus();
                return;
            }

            if (surface.Left == screen.Left && surface.TopY == screen.Bottom)
                localFloor = surface;
            else
                otherFloor ??= surface;
        }

        if ((otherFloor ?? localFloor) is PerchSurface floor)
        {
            double center = (floor.Left + floor.Right) / 2;
            if (otherFloor is null)
                center += body.CenterX < center ? floor.Width / 4 : -floor.Width / 4;
            ResetIdleEffects();
            _brain.ForceFlyTo(floor, center);
            SyncMenus();
        }
    }

    private MenuItem MakeDailyItem(string header, DailyGesture kind)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => PlayDailyReaction(kind);
        return item;
    }

    // 菜单点播与摸头/戳身/叫醒共用的网格小动作入口；当前不可播（悬停、只够坐、读书中）时安静忽略。
    private void PlayDailyReaction(DailyGesture kind)
    {
        if (_brain?.PlayDaily(kind) != true) return;
        _player.CancelHeadPat();
        ResetIdleEffects();
    }

    private MenuItem MakeActionItem(string header, PetActionState state)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) =>
        {
            if (_brain?.Phase == PetBehaviorPhase.Sleep)
            {
                _brain.WakeUp();
                SyncMenus();
            }
            // 动作点播不在点击瞬间触发 Q 弹压扁：scaleY 0.93/scaleX 1.03 的挤压回弹叠在
            // 图生视频版托腮的切入上，看起来正是「先缩一下再放大」的放大缩小感（动作 002）。
            // 点击桌宠本体、摸头、叫醒仍保留 Q 弹反馈（见 SpriteImage 左键与 ToggleSleep）。
            PlayInteraction(state);
            if (_brain?.Phase == PetBehaviorPhase.Activity && state is PetActionState.ReadBook or PetActionState.Coding)
            {
                int before = _settings.StudyBalance;
                _settings.RememberSelection(state);
                if (_settings.StudyBalance != before) SaveSettingsSafe();
            }
        };
        return item;
    }

    private void SyncMenus()
    {
        bool sleeping = _brain?.Phase == PetBehaviorPhase.Sleep;
        _menuSleep.Header = sleeping ? "叫醒她" : "哄她睡觉";
        _dailyMenu.IsEnabled = _brain?.CanPlayDaily == true;
        _dailyMenu.ToolTip = _dailyMenu.IsEnabled ? null : "等她站稳后就可以点播。";
        ToolTipService.SetShowOnDisabled(_dailyMenu, true);
        _menuLively.IsChecked = _settings.Mode == CompanionMode.Lively;
        _menuQuiet.IsChecked = _settings.Mode == CompanionMode.Quiet;
        foreach (var (frequency, item) in _frequencies)
            item.IsChecked = frequency == _settings.Frequency;
        _frequencies[ActivityFrequency.Custom].Header = TrayIconService.CustomFrequencyLabel(_settings);
        foreach (var (mode, item) in _parkingModes)
            item.IsChecked = mode == _settings.Choice;
        _panel?.Sync(_saveFailed);
        _menuScaleSmall.IsChecked = Math.Abs(_settings.Scale - 0.75) < 0.05;
        _menuScaleMedium.IsChecked = Math.Abs(_settings.Scale - 1.0) < 0.05;
        _menuScaleLarge.IsChecked = Math.Abs(_settings.Scale - 1.35) < 0.05;

        _trayService.SyncState(_settings, IsVisible, sleeping);
    }

    private void OpenSettings()
    {
        if (_cleanedUp) return;
        if (_panel is not null)
        {
            if (_panel.WindowState == WindowState.Minimized) _panel.WindowState = WindowState.Normal;
            if (_panel.ShowActivated) _panel.Activate();
            return;
        }

        // 独立于桌宠的可见性和鼠标穿透状态。两种入口直接复用现有快捷设置逻辑。
        var panel = new SettingsWindow(_settings, _slicer.GetFrame(_manifest.NeutralFrame.ToCoord()), _manifest.Name);
        _panel = panel;
        panel.Closed += (_, _) => _panel = null;
        panel.Lively.Click += (_, _) => SetCompanionMode(CompanionMode.Lively);
        panel.Quiet.Click += (_, _) => SetCompanionMode(CompanionMode.Quiet);
        panel.Hover.Click += (_, _) => SetParkingMode(ParkingChoice.Hover);
        panel.Stand.Click += (_, _) => SetParkingMode(ParkingChoice.Stand);
        panel.Nearby.Click += (_, _) => SetParkingMode(ParkingChoice.Nearby);
        panel.Perch.Click += (_, _) => SetWindowPerch(panel.Perch.IsChecked == true);
        panel.Flight.Click += (_, _) => SetRandomFlight(panel.Flight.IsChecked == true);
        void SetAttention(AttentionFrequency value)
        {
            if (_settings.Attention == value) return;
            _settings.Attention = value;
            _brain?.SuspendAttention();
            SaveSettingsSafe();
            SyncMenus();
        }
        panel.AttentionRare.Click += (_, _) => SetAttention(AttentionFrequency.Occasional);
        panel.AttentionNormal.Click += (_, _) => SetAttention(AttentionFrequency.Moderate);
        panel.AttentionOften.Click += (_, _) => SetAttention(AttentionFrequency.Frequent);
        panel.NightSleep.Click += (_, _) =>
        {
            _settings.NightSleepEnabled = panel.NightSleep.IsChecked == true;
            _brain?.UpdateClock(_settings, DateTime.Now, Environment.TickCount64);
            SaveSettingsSafe();
            SyncMenus();
        };
        panel.Gaze.Click += (_, _) => SetGazeFollow(panel.Gaze.IsChecked == true);
        panel.Through.Click += (_, _) => SetClickThrough(panel.Through.IsChecked == true);
        panel.Bubbles.Click += (_, _) =>
        {
            _settings.BubblesEnabled = panel.Bubbles.IsChecked == true;
            if (!_settings.BubblesEnabled) _bubble?.Hide();
            SaveSettingsSafe();
            SyncMenus();
        };
        panel.Remember.Click += (_, _) =>
        {
            _settings.RememberStudy = panel.Remember.IsChecked == true;
            _settings.Normalize();
            SaveSettingsSafe();
            SyncMenus();
        };
        panel.ScaleChanged += ChangeScaleAndSave;
        panel.FrequencyChanged += SetFrequency;
        panel.ResetPage.Click += (_, _) => ResetSettingsPage(panel.GeneralTab.IsChecked == true);
        panel.Sync(_saveFailed);
        panel.Show();
    }

    private void ResetSettingsPage(bool general)
    {
        var defaults = new PetSettings();
        if (general)
        {
            _settings.GazeFollowEnabled = defaults.GazeFollowEnabled;
            _settings.BubblesEnabled = defaults.BubblesEnabled;
            _settings.RememberStudy = defaults.RememberStudy;
            _bubble?.Hide();
            _settings.ClickThroughEnabled = defaults.ClickThroughEnabled;
            Win32WindowHelper.SetClickThrough(this, _settings.ClickThroughEnabled);
            if (_settings.Scale != defaults.Scale)
            {
                ChangeScaleAndSave(defaults.Scale);
                return;
            }
        }
        else
        {
            _settings.Frequency = defaults.Frequency;
            _settings.CustomIdleMinSeconds = defaults.CustomIdleMinSeconds;
            _settings.CustomIdleMaxSeconds = defaults.CustomIdleMaxSeconds;
            _brain?.SetFrequency(_settings);
            _settings.Mode = defaults.Mode;
            _settings.AllowRandomFlight = defaults.AllowRandomFlight;
            _settings.AllowStandingFlight = defaults.AllowStandingFlight;
            _settings.AllowNearbyFlight = defaults.AllowNearbyFlight;
            _settings.NightSleepEnabled = defaults.NightSleepEnabled;
            _settings.Attention = defaults.Attention;
            _brain?.SuspendAttention();
            _brain?.UpdateClock(_settings, DateTime.Now, Environment.TickCount64);
            _settings.WindowPerchEnabled = defaults.WindowPerchEnabled;
            if (_settings.Choice != defaults.Choice)
            {
                SetParkingMode(defaults.Choice);
                return;
            }
        }
        SaveSettingsSafe();
        SyncMenus();
    }

    private void SetParkingMode(ParkingChoice mode)
    {
        if (mode != _settings.Choice && _brain is not null)
        {
            ResetIdleEffects();
            CaptureWorld();
            _settings.Choice = mode;
            _brain.SetParkingMode(_settings.Parking, _lastWorld, _settings.WindowPerchEnabled, _settings.RoamNearby);
            MoveIfNeeded(_brain.Body.Left, _brain.Body.Top);
            SavePosition();
        }
        SyncMenus();
    }

    private void SetFrequency(ActivityFrequency value)
    {
        _settings.Frequency = value;
        _brain?.SetFrequency(_settings);
        SaveSettingsSafe();
        SyncMenus();
    }

    private void SetCompanionMode(CompanionMode mode)
    {
        _settings.Mode = mode;
        if (mode == CompanionMode.Quiet) _brain?.SuspendAttention();
        SaveSettingsSafe();
        SyncMenus();
    }

    private void SetWindowPerch(bool enabled)
    {
        _settings.WindowPerchEnabled = enabled;
        SaveSettingsSafe();
        SyncMenus();
    }

    private void SetRandomFlight(bool enabled)
    {
        _settings.ActiveFlightPreference = enabled;
        SaveSettingsSafe();
        SyncMenus();
    }

    private void SetGazeFollow(bool enabled)
    {
        _settings.GazeFollowEnabled = enabled;
        if (!enabled)
            _gazeTracker.Reset();
        SaveSettingsSafe();
        SyncMenus();
    }

    private void SetClickThrough(bool enabled)
    {
        _settings.ClickThroughEnabled = enabled;
        Win32WindowHelper.SetClickThrough(this, enabled);
        SaveSettingsSafe();
        SyncMenus();
    }

    private void ChangeScaleAndSave(double newScale)
    {
        double clamped = Math.Clamp(newScale, PetSettings.MinScale, PetSettings.MaxScale);
        if (Math.Abs(clamped - _settings.Scale) < 0.001)
        {
            SyncMenus();
            return;
        }

        _settings.Scale = clamped;
        ApplyScale(clamped, anchorBottomCenter: true);
        SavePosition();
        SyncMenus();
    }

    private void ApplyScale(double scale, bool anchorBottomCenter)
    {
        double spriteW = _manifest.DisplayWidth * scale;
        double spriteH = _manifest.DisplayHeight * scale;
        SpriteImage.Width = spriteW;
        SpriteImage.Height = spriteH;

        // 窗口四周加轻巧透明安全边（底部为 0 保证脚底贴合），防止微动倾斜与 Q 弹被窗边裁切。
        Width = spriteW + FramePadHorizontalDip * 2.0 * scale;
        Height = spriteH + FramePadTopDip * scale;

        if (anchorBottomCenter && _brain is not null)
            SyncPhysicalSize();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _dpiChanged = true;
    }

    private void SyncPhysicalSize()
    {
        _dpiChanged = false;
        var rect = ReadPhysicalBounds();
        _lastPhysical = new WpfPoint(rect.Left, rect.Top);
        var body = _brain!.Body;
        bool sleeping = _brain.Phase == PetBehaviorPhase.Sleep;
        _brain.SyncBodyGeometry(body.CenterX - rect.Width / 2, body.FootY - rect.Height * AutonomousPetBrain.FootRatio,
            rect.Width, rect.Height, _lastWorld, _settings.WindowPerchEnabled);
        if (sleeping && _brain.Phase != PetBehaviorPhase.Sleep)
            SyncMenus();
        if (_isDragging)
            UpdateDragPosition(_lastDragCursor);
        else
            MoveIfNeeded(_brain.Body.Left, _brain.Body.Top);
    }

    private void RecallToPrimary()
    {
        if (_cleanedUp || _brain is null || _isDragging) return;
        if (!IsVisible) ToggleVisibility();

        ResetIdleEffects();
        _motionFeel.Reset();
        ApplyMotionTransform(new MotionTransform(0, 0, 1, 1, 0));
        PlaceOnPrimary();
        // 跨屏时使用移动后的实际尺寸，避免沿用副屏缩放或吸回旧窗沿。
        if (_dpiChanged) PlaceOnPrimary();
        CaptureWorld();
        var rect = ReadPhysicalBounds();
        _lastPhysical = new WpfPoint(rect.Left, rect.Top);
        _brain.RecallTo(rect, _lastWorld);
        MoveIfNeeded(_brain.Body.Left, _brain.Body.Top);
        SavePosition();
        SyncMenus();
    }

    private void ToggleVisibility()
    {
        if (IsVisible)
        {
            SavePosition();
            Hide();
        }
        else
        {
            _brain?.UpdateClock(_settings, DateTime.Now, Environment.TickCount64);
            Show();
            Topmost = true;
        }
    }

    private void OpenChatGpt()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _settings.ChatUrl,
                UseShellExecute = true
            });
        }
        catch
        {
            // 浏览器拉起失败时静默忽略，不导致桌宠崩溃
        }
    }

    private void SavePosition()
    {
        if (_brain?.Nearby is { } area)
        {
            double scale = Win32WindowHelper.SystemScale;
            _settings.LastLeft = area.HomeLeft / scale;
            _settings.LastTop = area.HomeTop / scale;
        }
        else if (IsLoaded && PresentationSource.FromVisual(this) is not null)
        {
            var position = PointToScreen(new WpfPoint());
            double scale = Win32WindowHelper.SystemScale;
            _settings.LastLeft = position.X / scale;
            // 坐下时窗口临时下移，仍保存站立时的落脚位置。
            _settings.LastTop = (_brain?.Body.PerchedSurfaceId is not null ? _brain.Body.Top : position.Y) / scale;
        }
        SaveSettingsSafe();
    }

    private void SaveSettingsSafe()
    {
        try
        {
            _settingsStore.Save(_settings);
            _saveFailed = false;
        }
        catch
        {
            _saveFailed = true;
        }
    }

    private void RequestExit()
    {
        CleanupBeforeExit();
        if (WpfApp.Current is not null)
            WpfApp.Current.Shutdown();
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_cleanedUp)
            return;

        // 防止 Alt+F4 销毁唯一窗口后托盘无法再次恢复：改为隐藏到托盘
        e.Cancel = true;
        SavePosition();
        Hide();
    }

    public void CleanupBeforeExit()
    {
        if (_cleanedUp)
            return;
        _cleanedUp = true;

        try
        {
            UnhookRendering();
            _contextMenu.IsOpen = false;
            if (SpriteImage.IsMouseCaptured)
                SpriteImage.ReleaseMouseCapture();
            SavePosition();
        }
        finally
        {
            _bubble?.Close();
            _panel?.Close();
            _trayService.Dispose();
        }
    }

    #endregion
}
