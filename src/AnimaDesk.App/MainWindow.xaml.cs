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

    private static readonly PetActionState[] ClickReactions =
    [
        PetActionState.Wave,
        PetActionState.Jump,
        PetActionState.WaitConfirm
    ];

    private readonly CharacterManifest _manifest;
    private readonly PetSettings _settings;
    private readonly SettingsStore _settingsStore;
    private readonly SpritesheetSlicer _slicer;
    private readonly SpriteTimelinePlayer _player;
    private readonly GazeTracker _gazeTracker;
    private readonly IdleBlinkController _blinkController = new();
    private readonly TrayIconService _trayService;
    private readonly DispatcherTimer _tickTimer;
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
    private readonly MenuItem _menuLively;
    private readonly MenuItem _menuQuiet;
    private readonly MenuItem _menuPerch;
    private readonly MenuItem _menuGaze;
    private readonly MenuItem _menuClickThrough;
    private readonly MenuItem _menuScaleSmall;
    private readonly MenuItem _menuScaleMedium;
    private readonly MenuItem _menuScaleLarge;

    private GridCoord? _lastRenderedCoord;
    private bool _isPointerDown;
    private bool _isDragging;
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
        _player = new SpriteTimelinePlayer(_manifest);
        _player.OneShotCompleted += state =>
        {
            if (state != PetActionState.Blink)
                _brain?.NotifyOneShotCompleted();
        };
        _gazeTracker = new GazeTracker(
            _manifest.LookDirections,
            _manifest.NeutralFrame.ToCoord(),
            deadzoneRadius: 36.0,
            maxLookDistance: 540.0,
            hysteresisDeg: 8.0,
            minHoldMs: 130.0,
            maxStepPerUpdate: 1,
            topDeadConeHalfDeg: 22.0);

        Title = $"AnimaDesk - {_manifest.Name}";
        ApplyScale(_settings.Scale, anchorBottomCenter: false);

        // 初始化极简右键菜单
        (_contextMenu, _menuLively, _menuQuiet, _menuPerch, _menuGaze, _menuClickThrough,
            _menuScaleSmall, _menuScaleMedium, _menuScaleLarge) = BuildContextMenu();

        // 初始化系统托盘（使用小白龙正面头像）
        var trayIcon = _slicer.CreateTrayIcon(_manifest.NeutralFrame.ToCoord());
        _trayService = new TrayIconService($"AnimaDesk - {_manifest.Name}", trayIcon);
        _trayService.ToggleVisibilityRequested += () => Dispatcher.Invoke(ToggleVisibility);
        _trayService.ModeChanged += mode => Dispatcher.Invoke(() => SetCompanionMode(mode));
        _trayService.WindowPerchToggled += enabled => Dispatcher.Invoke(() => SetWindowPerch(enabled));
        _trayService.GazeFollowToggled += enabled => Dispatcher.Invoke(() => SetGazeFollow(enabled));
        _trayService.ClickThroughToggled += enabled => Dispatcher.Invoke(() => SetClickThrough(enabled));
        _trayService.ScaleSelected += scale => Dispatcher.Invoke(() => ChangeScaleAndSave(scale));
        _trayService.OpenChatRequested += () => Dispatcher.Invoke(OpenChatGpt);
        _trayService.ExitRequested += () => Dispatcher.Invoke(RequestExit);

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closing += OnWindowClosing;
        Closed += (_, _) => RequestExit();
        IsVisibleChanged += OnVisibilityChanged;

        // 60Hz 主渲染与视线追踪循环
        _tickTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _tickTimer.Tick += OnTick;

        RenderCoord(_player.CurrentFrame);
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
        _brain.SyncBodyGeometry(rect.Left, rect.Top, rect.Width, rect.Height, _lastWorld, _settings.WindowPerchEnabled);
        // 初始尚未绑定平台，复用轻放判定吸附近处的落脚点，记忆位置在半空时自然下落。
        _brain.EndDrag(_lastWorld, _settings.WindowPerchEnabled);
        MoveIfNeeded(_brain.Body.Left, _brain.Body.Top);
        _stopwatch.Restart();
    }

    private void CaptureWorld()
    {
        _lastWorld = _surfaceProvider.Capture(_selfHwnd);
        _worldAgeMs = 0;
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
            _tickTimer.Start();
        }
        else
        {
            _tickTimer.Stop();
            _stopwatch.Stop();
            ResetIdleEffects();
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

        // 首次启动或原显示器已断开时，回到主屏右下角。
        var primary = System.Windows.Forms.Screen.PrimaryScreen ?? System.Windows.Forms.Screen.FromHandle(_selfHwnd);
        var workArea = primary.WorkingArea;
        var rect = ReadPhysicalBounds();
        Win32WindowHelper.MovePhysical(this, workArea.Right - rect.Width - 80 * scale,
            workArea.Bottom - rect.Height * AutonomousPetBrain.FootRatio);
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

    private void OnTick(object? sender, EventArgs e)
    {
        if (_brain is null || !IsVisible)
            return;

        double deltaMs = _stopwatch.Elapsed.TotalMilliseconds;
        _stopwatch.Restart();
        // 防休眠唤醒后单帧 delta 过大
        if (deltaMs > 250.0)
            deltaMs = 250.0;

        _worldAgeMs += deltaMs;
        if (_worldAgeMs >= CaptureIntervalMs)
            CaptureWorld();
        if (_dpiChanged)
            SyncPhysicalSize();

        var step = _brain.Step(deltaMs, _lastWorld, _settings.Mode, _settings.WindowPerchEnabled);
        MoveIfNeeded(step.Left, step.Top);
        if (step.RequestedAnimation.HasValue)
            _player.Play(step.RequestedAnimation.Value, restartIfSame: step.RestartAnimation);
        else if (step.Phase == PetBehaviorPhase.Fall && _player.CurrentState == PetActionState.DragHover)
            _player.Play(PetActionState.Idle);
        else if (_player.CurrentState != PetActionState.DragHover &&
                 step.Phase is PetBehaviorPhase.WingCatch or PetBehaviorPhase.Dragged or PetBehaviorPhase.Fly)
        {
            // 短暂收翅下落后，接住、重新抓起和主动飞行都可能复用上次的扑翅指令。
            _player.Play(PetActionState.DragHover);
        }

        var frameToRender = _player.Advance(deltaMs);
        bool idle = !_player.IsPlayingOneShot && _player.CurrentState == PetActionState.Idle;
        bool isLooking = false;
        if (step.AllowGaze && _settings.GazeFollowEnabled && idle)
        {
            isLooking = TryComputeGaze(deltaMs, out var gazeFrame);
            if (isLooking)
                frameToRender = gazeFrame;
        }
        else
        {
            _gazeTracker.Reset();
        }

        // 眨眼动画期间也要推进连眨间隔，注视时不抢占视线帧。
        if (step.AllowBlink && !isLooking && _blinkController.Tick(deltaMs, idle) &&
            _manifest.Animations.ContainsKey(PetActionState.Blink))
        {
            _player.Play(PetActionState.Blink);
            frameToRender = _player.CurrentFrame;
        }

        RenderCoord(frameToRender);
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

        // 以实际排版后的图像为准，包含居中、底部对齐和像素取整产生的偏移。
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

    private void RenderCoord(GridCoord coord)
    {
        if (_lastRenderedCoord == coord)
            return;
        _lastRenderedCoord = coord;
        SpriteImage.Source = _slicer.GetFrame(coord);
    }

    #region 鼠标交互（点击回应 / 拖拽悬空 / Ctrl+滚轮缩放 / 右键菜单）

    private void SpriteImage_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_brain is null || _settings.ClickThroughEnabled ||
            !Win32WindowHelper.TryGetCursorPhysicalPosition(out int x, out int y) ||
            !SpriteImage.CaptureMouse())
            return;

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
            ResetIdleEffects();
            var rect = ReadPhysicalBounds();
            _brain.BeginDrag(rect.Left, rect.Top);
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
        else if (allowClick)
        {
            // 轻点互动：随机播一个可爱动作（挥手 / 开心跳 / 歪头看你）
            var reaction = ClickReactions[_rng.Next(ClickReactions.Length)];
            PlayInteraction(reaction);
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

    private (ContextMenu, MenuItem, MenuItem, MenuItem, MenuItem, MenuItem, MenuItem, MenuItem, MenuItem) BuildContextMenu()
    {
        var menu = new ContextMenu();

        var lively = new MenuItem { Header = "活泼自由模式", IsCheckable = true };
        lively.Click += (_, _) => SetCompanionMode(CompanionMode.Lively);

        var quiet = new MenuItem { Header = "安静陪伴模式", IsCheckable = true };
        quiet.Click += (_, _) => SetCompanionMode(CompanionMode.Quiet);

        var perch = new MenuItem { Header = "允许停在窗口上沿", IsCheckable = true };
        perch.Click += (_, _) => SetWindowPerch(perch.IsChecked);

        var gaze = new MenuItem { Header = "眼神跟随鼠标", IsCheckable = true };
        gaze.Click += (_, _) => SetGazeFollow(gaze.IsChecked);

        var clickThrough = new MenuItem { Header = "鼠标穿透（从托盘恢复）", IsCheckable = true };
        clickThrough.Click += (_, _) => SetClickThrough(clickThrough.IsChecked);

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
        actionRoot.Items.Add(MakeActionItem("挥手打招呼", PetActionState.Wave));
        actionRoot.Items.Add(MakeActionItem("开心跳一下", PetActionState.Jump));
        actionRoot.Items.Add(MakeActionItem("歪头看你", PetActionState.WaitConfirm));
        actionRoot.Items.Add(MakeActionItem("托腮思考", PetActionState.Think));
        actionRoot.Items.Add(MakeActionItem("背手检查", PetActionState.Review));
        actionRoot.Items.Add(MakeActionItem("垂翅委屈", PetActionState.Sad));
        var fly = new MenuItem { Header = "扑翅飞去别处" };
        fly.Click += (_, _) => FlyElsewhere();
        actionRoot.Items.Add(fly);
        actionRoot.Items.Add(new Separator());
        actionRoot.Items.Add(MakeActionItem("预演：新消息提醒动作", PetActionState.Notify));

        var openChat = new MenuItem { Header = "打开 ChatGPT" };
        openChat.Click += (_, _) => OpenChatGpt();

        var hide = new MenuItem { Header = "隐藏到托盘" };
        hide.Click += (_, _) => ToggleVisibility();

        var exit = new MenuItem { Header = "退出 AnimaDesk" };
        exit.Click += (_, _) => RequestExit();

        menu.Items.Add(lively);
        menu.Items.Add(quiet);
        menu.Items.Add(new Separator());
        menu.Items.Add(perch);
        menu.Items.Add(gaze);
        menu.Items.Add(clickThrough);
        menu.Items.Add(scaleRoot);
        menu.Items.Add(actionRoot);
        menu.Items.Add(new Separator());
        menu.Items.Add(openChat);
        menu.Items.Add(hide);
        menu.Items.Add(exit);

        return (menu, lively, quiet, perch, gaze, clickThrough, sSmall, sMid, sLarge);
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
        // 新动作由下一帧统一切换，连续点播相同动作时才需主动重播。
        if (_brain?.Phase == PetBehaviorPhase.Emote && _player.CurrentState == state)
            _player.Play(state, restartIfSame: true);
    }

    private void FlyElsewhere()
    {
        if (_brain is null || _isDragging)
            return;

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
                return;
            }

            if (surface.Left == screen.Left && surface.TopY == screen.Bottom)
                localFloor = surface;
            else
                otherFloor ??= surface;
        }

        // 单屏且没有可用窗口时，飞到本屏另一侧，仍可预览飞行。
        if ((otherFloor ?? localFloor) is PerchSurface floor)
        {
            double center = (floor.Left + floor.Right) / 2;
            if (otherFloor is null)
                center += body.CenterX < center ? floor.Width / 4 : -floor.Width / 4;
            ResetIdleEffects();
            _brain.ForceFlyTo(floor, center);
        }
    }

    private MenuItem MakeActionItem(string header, PetActionState state)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => PlayInteraction(state);
        return item;
    }

    private void SyncMenus()
    {
        _menuLively.IsChecked = _settings.Mode == CompanionMode.Lively;
        _menuQuiet.IsChecked = _settings.Mode == CompanionMode.Quiet;
        _menuPerch.IsChecked = _settings.WindowPerchEnabled;
        _menuGaze.IsChecked = _settings.GazeFollowEnabled;
        _menuClickThrough.IsChecked = _settings.ClickThroughEnabled;

        _menuScaleSmall.IsChecked = Math.Abs(_settings.Scale - 0.75) < 0.05;
        _menuScaleMedium.IsChecked = Math.Abs(_settings.Scale - 1.0) < 0.05;
        _menuScaleLarge.IsChecked = Math.Abs(_settings.Scale - 1.35) < 0.05;

        _trayService.SyncState(_settings, IsVisible);
    }

    private void SetCompanionMode(CompanionMode mode)
    {
        _settings.Mode = mode;
        SaveSettingsSafe();
        SyncMenus();
    }

    private void SetWindowPerch(bool enabled)
    {
        _settings.WindowPerchEnabled = enabled;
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
        // 保留小数逻辑尺寸，由布局系统按当前屏幕的物理像素取整。
        Width = _manifest.DisplayWidth * scale;
        Height = _manifest.DisplayHeight * scale;

        if (anchorBottomCenter && _brain is not null)
            SyncPhysicalSize();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        // 等系统应用跨屏后的新窗口尺寸，再按真实像素重新对齐。
        _dpiChanged = true;
    }

    private void SyncPhysicalSize()
    {
        _dpiChanged = false;
        var rect = ReadPhysicalBounds();
        _lastPhysical = new WpfPoint(rect.Left, rect.Top);
        var body = _brain!.Body;
        _brain.SyncBodyGeometry(body.CenterX - rect.Width / 2, body.FootY - rect.Height * AutonomousPetBrain.FootRatio,
            rect.Width, rect.Height, _lastWorld, _settings.WindowPerchEnabled);
        if (body.PerchedSurfaceId.HasValue && !_brain.Body.PerchedSurfaceId.HasValue)
            _brain.EndDrag(_lastWorld, _settings.WindowPerchEnabled);
        if (_isDragging)
            UpdateDragPosition(_lastDragCursor);
        else
            MoveIfNeeded(_brain.Body.Left, _brain.Body.Top);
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
        if (IsLoaded && PresentationSource.FromVisual(this) is not null)
        {
            var position = PointToScreen(new WpfPoint());
            double scale = Win32WindowHelper.SystemScale;
            _settings.LastLeft = position.X / scale;
            _settings.LastTop = position.Y / scale;
        }
        SaveSettingsSafe();
    }

    private void SaveSettingsSafe()
    {
        try
        {
            _settingsStore.Save(_settings);
        }
        catch
        {
            // 写盘失败不影响前台交互运行
        }
    }

    private void RequestExit()
    {
        if (_cleanedUp)
            return;

        CleanupBeforeExit();
        WpfApp.Current?.Shutdown();
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_cleanedUp)
            return;

        // 防止 Alt+F4 销毁唯一窗口后托盘无法再次恢复：改为隐藏到托盘
        e.Cancel = true;
        if (IsVisible)
            ToggleVisibility();
    }

    public void CleanupBeforeExit()
    {
        if (_cleanedUp)
            return;
        _cleanedUp = true;

        _tickTimer.Stop();
        _tickTimer.Tick -= OnTick;
        _stopwatch.Stop();
        try
        {
            _contextMenu.IsOpen = false;
            if (SpriteImage.IsMouseCaptured)
                SpriteImage.ReleaseMouseCapture();
            SavePosition();
        }
        finally
        {
            _trayService.Dispose();
        }
    }

    #endregion
}
