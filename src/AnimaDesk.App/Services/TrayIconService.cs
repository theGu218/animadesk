using System.Drawing;
using AnimaDesk.Core.Models;
using Forms = System.Windows.Forms;

namespace AnimaDesk.App.Services;

/// <summary>
/// 右下角系统托盘服务：提供隐藏恢复、睡眠控制、允许乱飞/停窗开关、取消鼠标穿透、模式与缩放切换及退出入口。
/// 退出时彻底释放 NotifyIcon 与 Icon 资源，防止托盘残留死图标。
/// </summary>
internal sealed class TrayIconService : IDisposable
{
    internal static readonly (ParkingMode Mode, string Label)[] ParkingOptions =
    [
        (ParkingMode.FreeHover, "自由悬停"),
        (ParkingMode.StandInPlace, "原地站立")
    ];
    internal static string FlightLabel(ParkingMode mode) => mode == ParkingMode.StandInPlace
        ? "原地站立时允许自主飞行" : "自由悬停时允许自主飞行";

    private readonly Dictionary<ParkingMode, Forms.ToolStripMenuItem> _parkingModes = new();

    internal static readonly (ActivityFrequency Frequency, string Label)[] FrequencyOptions =
    [
        (ActivityFrequency.Relaxed, "佛系（35–70 秒）"),
        (ActivityFrequency.Moderate, "适中（18–35 秒）"),
        (ActivityFrequency.Energetic, "活泼（8–15 秒）"),
        (ActivityFrequency.VeryEnergetic, "非常活泼（3–6 秒）"),
        (ActivityFrequency.Custom, "自定义")
    ];

    internal static string CustomFrequencyLabel(PetSettings settings)
        => settings.CustomIdleMinSeconds == settings.CustomIdleMaxSeconds
            ? $"自定义（{settings.CustomIdleMinSeconds} 秒）"
            : $"自定义（{settings.CustomIdleMinSeconds}–{settings.CustomIdleMaxSeconds} 秒）";

    private readonly Dictionary<ActivityFrequency, Forms.ToolStripMenuItem> _frequencies = new();
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Icon _ownedIcon;
    private bool _disposed;

    private readonly Forms.ToolStripMenuItem _showHideItem;
    private readonly Forms.ToolStripMenuItem _sleepItem;
    private readonly Forms.ToolStripMenuItem _livelyItem;
    private readonly Forms.ToolStripMenuItem _quietItem;
    private readonly Forms.ToolStripMenuItem _perchItem;
    private readonly Forms.ToolStripMenuItem _randomFlightItem;
    private readonly Forms.ToolStripMenuItem _gazeItem;
    private readonly Forms.ToolStripMenuItem _clickThroughItem;
    private readonly Forms.ToolStripMenuItem _scaleSmallItem;
    private readonly Forms.ToolStripMenuItem _scaleMediumItem;
    private readonly Forms.ToolStripMenuItem _scaleLargeItem;

    public event Action? ToggleVisibilityRequested;
    public event Action? RecallRequested;
    public event Action? ToggleSleepRequested;
    public event Action<CompanionMode>? ModeChanged;
    public event Action<ParkingMode>? ParkingChanged;
    public event Action<ActivityFrequency>? FrequencyChanged;
    public event Action<bool>? WindowPerchToggled;
    public event Action<bool>? RandomFlightToggled;
    public event Action<bool>? GazeFollowToggled;
    public event Action<bool>? ClickThroughToggled;
    public event Action<double>? ScaleSelected;
    public event Action? OpenChatRequested;
    public event Action? ExitRequested;

    public TrayIconService(string tooltip, Icon ownedIcon)
    {
        _ownedIcon = ownedIcon;
        _menu = new Forms.ContextMenuStrip();

        _showHideItem = new Forms.ToolStripMenuItem("隐藏桌宠", null, (_, _) => ToggleVisibilityRequested?.Invoke());
        _sleepItem = new Forms.ToolStripMenuItem("哄她睡觉", null, (_, _) => ToggleSleepRequested?.Invoke());

        _livelyItem = new Forms.ToolStripMenuItem("活泼自由模式", null, (_, _) => ModeChanged?.Invoke(CompanionMode.Lively));
        _quietItem = new Forms.ToolStripMenuItem("安静陪伴模式", null, (_, _) => ModeChanged?.Invoke(CompanionMode.Quiet));

        var parkingMenu = new Forms.ToolStripMenuItem("停放模式");
        foreach (var (mode, label) in ParkingOptions)
        {
            var item = new Forms.ToolStripMenuItem(label, null, (_, _) => ParkingChanged?.Invoke(mode));
            _parkingModes.Add(mode, item);
            parkingMenu.DropDownItems.Add(item);
        }

        var frequencyMenu = new Forms.ToolStripMenuItem("活跃频率");
        foreach (var (frequency, label) in FrequencyOptions)
        {
            var item = new Forms.ToolStripMenuItem(label, null, (_, _) => FrequencyChanged?.Invoke(frequency));
            _frequencies.Add(frequency, item);
            frequencyMenu.DropDownItems.Add(item);
        }

        _perchItem = new Forms.ToolStripMenuItem("允许停在窗口上沿") { CheckOnClick = true };
        _perchItem.Click += (_, _) => WindowPerchToggled?.Invoke(_perchItem.Checked);

        _randomFlightItem = new Forms.ToolStripMenuItem(FlightLabel(ParkingMode.FreeHover)) { CheckOnClick = true };
        _randomFlightItem.Click += (_, _) => RandomFlightToggled?.Invoke(_randomFlightItem.Checked);

        _gazeItem = new Forms.ToolStripMenuItem("眼神跟随鼠标") { CheckOnClick = true };
        _gazeItem.Click += (_, _) => GazeFollowToggled?.Invoke(_gazeItem.Checked);

        _clickThroughItem = new Forms.ToolStripMenuItem("鼠标穿透（防误触）") { CheckOnClick = true };
        _clickThroughItem.Click += (_, _) => ClickThroughToggled?.Invoke(_clickThroughItem.Checked);

        var scaleMenu = new Forms.ToolStripMenuItem("调整大小");
        _scaleSmallItem = new Forms.ToolStripMenuItem("小 (75%)", null, (_, _) => ScaleSelected?.Invoke(0.75));
        _scaleMediumItem = new Forms.ToolStripMenuItem("中 (100%)", null, (_, _) => ScaleSelected?.Invoke(1.0));
        _scaleLargeItem = new Forms.ToolStripMenuItem("大 (135%)", null, (_, _) => ScaleSelected?.Invoke(1.35));
        scaleMenu.DropDownItems.AddRange([_scaleSmallItem, _scaleMediumItem, _scaleLargeItem]);

        var openChatItem = new Forms.ToolStripMenuItem("打开 ChatGPT", null, (_, _) => OpenChatRequested?.Invoke());
        var exitItem = new Forms.ToolStripMenuItem("退出 AnimaDesk", null, (_, _) => ExitRequested?.Invoke());

        _menu.Items.AddRange([
            _showHideItem,
            new Forms.ToolStripMenuItem("唤回主屏右下角", null, (_, _) => RecallRequested?.Invoke()),
            _sleepItem,
            new Forms.ToolStripSeparator(),
            _livelyItem,
            _quietItem,
            parkingMenu,
            frequencyMenu,
            new Forms.ToolStripSeparator(),
            _perchItem,
            _randomFlightItem,
            _gazeItem,
            _clickThroughItem,
            scaleMenu,
            new Forms.ToolStripSeparator(),
            openChatItem,
            new Forms.ToolStripSeparator(),
            exitItem
        ]);

        _notifyIcon = new Forms.NotifyIcon();
        try
        {
            _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
            _notifyIcon.Icon = _ownedIcon;
            _notifyIcon.ContextMenuStrip = _menu;
            _notifyIcon.MouseDoubleClick += (_, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left)
                    ToggleVisibilityRequested?.Invoke();
            };
            _notifyIcon.Visible = true;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// 同步托盘菜单勾选状态与可见/睡眠文字。
    /// </summary>
    public void SyncState(PetSettings settings, bool isPetVisible, bool isSleeping)
    {
        if (_disposed)
            return;

        _showHideItem.Text = isPetVisible ? "隐藏桌宠" : "显示桌宠";
        _sleepItem.Text = isSleeping ? "叫醒她" : "哄她睡觉";
        _livelyItem.Checked = settings.Mode == CompanionMode.Lively;
        _quietItem.Checked = settings.Mode == CompanionMode.Quiet;
        foreach (var (frequency, item) in _frequencies)
            item.Checked = frequency == settings.Frequency;
        _frequencies[ActivityFrequency.Custom].Text = CustomFrequencyLabel(settings);
        foreach (var (mode, item) in _parkingModes)
            item.Checked = mode == settings.Parking;
        _perchItem.Checked = settings.WindowPerchEnabled;
        _randomFlightItem.Text = FlightLabel(settings.Parking);
        _randomFlightItem.Checked = settings.ActiveFlightPreference;
        _gazeItem.Checked = settings.GazeFollowEnabled;
        _clickThroughItem.Checked = settings.ClickThroughEnabled;

        _scaleSmallItem.Checked = Math.Abs(settings.Scale - 0.75) < 0.05;
        _scaleMediumItem.Checked = Math.Abs(settings.Scale - 1.0) < 0.05;
        _scaleLargeItem.Checked = Math.Abs(settings.Scale - 1.35) < 0.05;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        try
        {
            _notifyIcon.Dispose();
        }
        finally
        {
            _menu.Dispose();
            _ownedIcon.Dispose();
        }
    }
}
