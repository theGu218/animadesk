using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
    private const double GazeMaxDistancePx = 1800.0;
    private const double GazeIdleTimeoutMs = 4500.0;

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
    private readonly TrayIconService _trayService;
    private readonly DispatcherTimer _tickTimer;
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private readonly Random _rng = new();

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
    private WpfPoint _dragStartScreenDip;
    private double _dragStartWindowLeft;
    private double _dragStartWindowTop;
    private int _lastCursorPhysX;
    private int _lastCursorPhysY;
    private double _cursorStillMs;
    private bool _cursorInitialized;
    private bool _isExiting;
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
        _gazeTracker = new GazeTracker(
            _manifest.LookDirections,
            _manifest.NeutralFrame.ToCoord(),
            deadzoneRadius: 30.0,
            maxLookDistance: GazeMaxDistancePx,
            hysteresisDeg: 6.0,
            minHoldMs: 45.0);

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
        _trayService.GazeFollowToggled += enabled => Dispatcher.Invoke(() => SetGazeFollow(enabled));
        _trayService.ClickThroughToggled += enabled => Dispatcher.Invoke(() => SetClickThrough(enabled));
        _trayService.ScaleSelected += scale => Dispatcher.Invoke(() => ChangeScaleAndSave(scale));
        _trayService.OpenChatRequested += () => Dispatcher.Invoke(OpenChatGpt);
        _trayService.ExitRequested += () => Dispatcher.Invoke(RequestExit);

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closing += OnWindowClosing;

        // 60Hz 主渲染与视线追踪循环
        _tickTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _tickTimer.Tick += OnTick;

        RenderCoord(_player.CurrentFrame);
        SyncMenus();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        Win32WindowHelper.ApplyToolWindowStyle(this);
        Win32WindowHelper.SetClickThrough(this, _settings.ClickThroughEnabled);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RestoreOrPlaceInitialPosition();
        _stopwatch.Restart();
        _tickTimer.Start();
    }

    private void RestoreOrPlaceInitialPosition()
    {
        var workArea = SystemParameters.WorkArea;
        if (_settings.LastLeft.HasValue && _settings.LastTop.HasValue &&
            IsReasonablyVisibleOnVirtualScreen(_settings.LastLeft.Value, _settings.LastTop.Value))
        {
            Left = _settings.LastLeft.Value;
            Top = _settings.LastTop.Value;
        }
        else
        {
            // 首次启动默认放在主屏右下角舒适位置
            Left = workArea.Right - Width - 80;
            Top = workArea.Bottom - Height - 16;
        }
    }

    private bool IsReasonablyVisibleOnVirtualScreen(double left, double top)
    {
        double vLeft = SystemParameters.VirtualScreenLeft;
        double vTop = SystemParameters.VirtualScreenTop;
        double vRight = vLeft + SystemParameters.VirtualScreenWidth;
        double vBottom = vTop + SystemParameters.VirtualScreenHeight;

        return left + Width > vLeft + 24 &&
               left < vRight - 24 &&
               top + Height > vTop + 24 &&
               top < vBottom - 24;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        double deltaMs = _stopwatch.Elapsed.TotalMilliseconds;
        _stopwatch.Restart();
        // 防休眠唤醒后单帧 delta 过大
        if (deltaMs > 250.0)
            deltaMs = 250.0;

        var animFrame = _player.Advance(deltaMs);
        var frameToRender = animFrame;

        // 仅在普通待机状态、未拖动且开启眼神跟随时，尝试 16 方向实时看鼠标
        bool canGaze = _settings.GazeFollowEnabled &&
                       !_isDragging &&
                       _player.CurrentState == PetActionState.Idle &&
                       !_player.IsPlayingOneShot &&
                       IsVisible;

        if (canGaze && TryComputeGaze(deltaMs, out var gazeFrame))
        {
            frameToRender = gazeFrame;
        }
        else if (!canGaze)
        {
            _gazeTracker.Reset();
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

        // 用 PointToScreen 获取小白龙眼部中心在统一物理屏幕坐标系下的精准位置（100% 兼容双屏与 150% DPI）
        var eyeCenterDip = new WpfPoint(Width * 0.5, Height * 0.38);
        var eyeCenterPhys = PointToScreen(eyeCenterDip);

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
        if (_settings.ClickThroughEnabled)
            return;

        _isPointerDown = true;
        _isDragging = false;
        _dragStartScreenDip = GetCurrentCursorDip();
        _dragStartWindowLeft = Left;
        _dragStartWindowTop = Top;
        SpriteImage.CaptureMouse();
        e.Handled = true;
    }

    private void SpriteImage_MouseMove(object sender, WpfMouseEventArgs e)
    {
        if (!_isPointerDown || e.LeftButton != MouseButtonState.Pressed)
            return;

        var nowDip = GetCurrentCursorDip();
        double dx = nowDip.X - _dragStartScreenDip.X;
        double dy = nowDip.Y - _dragStartScreenDip.Y;

        if (!_isDragging && Math.Sqrt(dx * dx + dy * dy) >= DragThresholdPx)
        {
            _isDragging = true;
            _gazeTracker.Reset();
            _player.Play(PetActionState.DragHover, restartIfSame: true);
            Cursor = WpfCursors.SizeAll;
        }

        if (_isDragging)
        {
            Left = _dragStartWindowLeft + dx;
            Top = _dragStartWindowTop + dy;
        }

        e.Handled = true;
    }

    private void SpriteImage_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPointerDown)
            return;

        _isPointerDown = false;
        if (SpriteImage.IsMouseCaptured)
            SpriteImage.ReleaseMouseCapture();
        Cursor = WpfCursors.Arrow;

        if (_isDragging)
        {
            _isDragging = false;
            _player.Play(PetActionState.Idle, restartIfSame: true);
            SavePosition();
        }
        else
        {
            // 轻点互动：随机播一个可爱动作（挥手 / 开心跳 / 歪头看你）
            var reaction = ClickReactions[_rng.Next(ClickReactions.Length)];
            _gazeTracker.Reset();
            _player.Play(reaction, restartIfSame: true);
        }

        e.Handled = true;
    }

    private void SpriteImage_LostMouseCapture(object sender, WpfMouseEventArgs e)
    {
        if (!_isPointerDown && !_isDragging)
            return;

        bool wasDragging = _isDragging;
        _isPointerDown = false;
        _isDragging = false;
        Cursor = WpfCursors.Arrow;

        if (wasDragging)
        {
            _player.Play(PetActionState.Idle, restartIfSame: true);
            SavePosition();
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
        if (_settings.ClickThroughEnabled)
            return;

        SyncMenus();
        _contextMenu.PlacementTarget = SpriteImage;
        _contextMenu.IsOpen = true;
        e.Handled = true;
    }

    private WpfPoint GetCurrentCursorDip()
    {
        if (!Win32WindowHelper.TryGetCursorPhysicalPosition(out int px, out int py))
            return new WpfPoint(Left, Top);

        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
        {
            var m = source.CompositionTarget.TransformFromDevice;
            return m.Transform(new WpfPoint(px, py));
        }

        return new WpfPoint(px, py);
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

        var perch = new MenuItem { Header = "允许停在窗口上沿（第2块启用）", IsCheckable = true };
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

    private MenuItem MakeActionItem(string header, PetActionState state)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) =>
        {
            _gazeTracker.Reset();
            _player.Play(state, restartIfSame: true);
        };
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
            return;

        _settings.Scale = clamped;
        ApplyScale(clamped, anchorBottomCenter: true);
        SavePosition();
        SyncMenus();
    }

    private void ApplyScale(double scale, bool anchorBottomCenter)
    {
        double oldWidth = Width;
        double oldHeight = Height;

        double newWidth = Math.Round(_manifest.CellWidth * scale);
        double newHeight = Math.Round(_manifest.CellHeight * scale);

        if (anchorBottomCenter && !double.IsNaN(oldWidth) && !double.IsNaN(oldHeight))
        {
            double bottomCenterX = Left + oldWidth / 2.0;
            double bottomY = Top + oldHeight;
            Width = newWidth;
            Height = newHeight;
            Left = bottomCenterX - newWidth / 2.0;
            Top = bottomY - newHeight;
        }
        else
        {
            Width = newWidth;
            Height = newHeight;
        }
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
            _stopwatch.Restart();
        }
        SyncMenus();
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
        if (!double.IsNaN(Left) && !double.IsNaN(Top))
        {
            _settings.LastLeft = Left;
            _settings.LastTop = Top;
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
        _isExiting = true;
        CleanupBeforeExit();
        WpfApp.Current.Shutdown();
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isExiting)
            return;

        // 防止 Alt+F4 销毁唯一窗口后托盘无法再次恢复：改为隐藏到托盘
        e.Cancel = true;
        SavePosition();
        Hide();
        SyncMenus();
    }

    public void CleanupBeforeExit()
    {
        if (_cleanedUp)
            return;
        _cleanedUp = true;

        _tickTimer.Stop();
        SavePosition();
        _trayService.Dispose();
    }

    #endregion
}
