using System.Windows;
using System.Windows.Media;
using AnimaDesk.App.Services;
using AnimaDesk.Core.Models;
using RadioButton = System.Windows.Controls.RadioButton;

namespace AnimaDesk.App;

internal partial class SettingsWindow : Window
{
    private bool _syncing;
    private readonly PetSettings _settings;
    private readonly Dictionary<ActivityFrequency, RadioButton> _frequencies;
    internal event Action<ActivityFrequency>? FrequencyChanged;
    internal event Action<double>? ScaleChanged;

    internal SettingsWindow(PetSettings settings, ImageSource portrait, string name)
    {
        InitializeComponent();
        _settings = settings;
        Portrait.Source = portrait;
        PetName.Text = name;
        _frequencies = new()
        {
            [ActivityFrequency.Relaxed] = Relaxed,
            [ActivityFrequency.Moderate] = Moderate,
            [ActivityFrequency.Energetic] = Energetic,
            [ActivityFrequency.VeryEnergetic] = VeryEnergetic,
            [ActivityFrequency.Custom] = Custom
        };
        foreach (var (value, button) in _frequencies)
            button.Click += (_, _) => FrequencyChanged?.Invoke(value);
        BehaviorTab.Click += (_, _) => SwitchPage();
        GeneralTab.Click += (_, _) => SwitchPage();
        MinSeconds.TextChanged += (_, _) => EditRange();
        MaxSeconds.TextChanged += (_, _) => EditRange();
        SizeSlider.ValueChanged += (_, e) =>
        {
            if (!_syncing) ScaleChanged?.Invoke(e.NewValue / 100);
        };
        SwitchPage();
    }

    private void SwitchPage()
    {
        bool general = GeneralTab.IsChecked == true;
        PageTitle.Text = general ? "常规" : "行为偏好";
        Behavior.Visibility = general ? Visibility.Collapsed : Visibility.Visible;
        General.Visibility = general ? Visibility.Visible : Visibility.Collapsed;
        Scroll.ScrollToTop();
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        var mode = _settings.Mode == CompanionMode.Lively ? "活泼自由" : "安静陪伴";
        var parking = TrayIconService.ParkingOptions.Single(p => p.Mode == _settings.Choice).Label;
        Summary.Text = GeneralTab.IsChecked == true ? "调整桌宠的大小和鼠标互动方式。" :
            $"{mode}   ·   {parking}   ·   {_frequencies[_settings.Frequency].Content}";
    }

    private void EditRange()
    {
        if (_syncing || _settings.Frequency != ActivityFrequency.Custom) return;
        if (!int.TryParse(MinSeconds.Text, out int min) || !int.TryParse(MaxSeconds.Text, out int max) ||
            !PetSettings.ValidIdleRange(min, max))
        {
            RangeError.Text = "请输入 2～120 的整数，最短不能超过最长。仍使用上次有效值。";
            RangeError.Visibility = Visibility.Visible;
            return;
        }
        RangeError.Visibility = Visibility.Collapsed;
        _settings.CustomIdleMinSeconds = min;
        _settings.CustomIdleMaxSeconds = max;
        FrequencyChanged?.Invoke(ActivityFrequency.Custom);
    }

    internal void Sync(bool saveFailed)
    {
        _syncing = true;
        try
        {
            var s = _settings;
            bool lively = s.Mode == CompanionMode.Lively;
            bool standing = s.Parking == ParkingMode.StandInPlace;
            bool nearby = s.Choice == ParkingChoice.Nearby;
            bool custom = s.Frequency == ActivityFrequency.Custom;
            (lively ? Lively : Quiet).IsChecked = true;
            (nearby ? Nearby : standing ? Stand : Hover).IsChecked = true;
            _frequencies[s.Frequency].IsChecked = true;
            // 保留正在输入的无效草稿，其他控制项同步时不重置光标。
            if (!custom || RangeBox.Visibility != Visibility.Visible)
            {
                MinSeconds.Text = s.CustomIdleMinSeconds.ToString();
                MaxSeconds.Text = s.CustomIdleMaxSeconds.ToString();
                RangeError.Visibility = Visibility.Collapsed;
            }
            RangeBox.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            Duration.Text = TrayIconService.IntervalLabel(s);
            WaitHint.Text = custom ? "等待 2～120 秒，两个值相同即为固定间隔。从动作结束时计时。" :
                "每次动作结束后再等待这段时间。读书、写代码和睡觉不会被打断。";
            Perch.IsChecked = !nearby && s.WindowPerchEnabled;
            Perch.IsEnabled = !nearby;
            Perch.Content = nearby ? "允许停在窗口上沿（附近活动时暂停）" : "允许停在窗口上沿";
            Flight.Content = TrayIconService.FlightLabel(s.Choice);
            Flight.IsChecked = s.ActiveFlightPreference;
            NightSleep.IsChecked = s.NightSleepEnabled;
            (s.Attention switch
            {
                AttentionFrequency.Occasional => AttentionRare,
                AttentionFrequency.Frequent => AttentionOften,
                _ => AttentionNormal
            }).IsChecked = true;
            AttentionOptions.IsEnabled = lively;
            var (min, max) = s.AttentionMinutes;
            AttentionHint.Text = lively
                ? $"每 {min}～{max} 分钟有一次主动关注的机会。忙碌时会跳过，摸头不受影响。"
                : "安静陪伴时暂停主动关注，切回活泼自由后重新计时。";
            Flight.IsEnabled = lively;
            FlightHint.Text = !lively ? "安静陪伴时不会主动走动或起飞。切回活泼自由后，沿用这里的选择。" :
                nearby ? "她会在约四分之一屏内散步，走累了就回到放下的位置。重新拖放可更换常驻点。" :
                standing ? (s.AllowStandingFlight ? "放下后站稳，有时会飞去别处，不会自己散步。" : "放在哪儿就站在哪儿，仍可手动让她飞走。") :
                s.AllowRandomFlight ? "她会沿平台散步。在空中悬停一轮后，也可能飞去别处。" :
                "她会沿平台散步。放在空中时会留在原处振翅。";
            SizeSlider.Value = s.Scale * 100;
            Percent.Text = $"{s.Scale:P0}";
            Gaze.IsChecked = s.GazeFollowEnabled;
            Through.IsChecked = s.ClickThroughEnabled;
            Bubbles.IsChecked = s.BubblesEnabled;
            Remember.IsChecked = s.RememberStudy;
            UpdateSummary();
            SaveHint.Text = saveFailed ? "本次修改只在当前生效，未能写入设置文件。" : "修改后自动保存";
            SaveHint.Foreground = saveFailed ? System.Windows.Media.Brushes.Firebrick : Summary.Foreground;
        }
        finally { _syncing = false; }
    }
}
