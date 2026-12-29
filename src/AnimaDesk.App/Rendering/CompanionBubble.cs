using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AnimaDesk.App.Native;
using AnimaDesk.Core.Models;
using Media = System.Windows.Media;
using Screen = System.Windows.Forms.Screen;

namespace AnimaDesk.App.Rendering;

// 和桌宠分窗，避免为了显示文字而扩大桌宠的命中区和落脚高度。
internal sealed class CompanionBubble : Window
{
    private readonly TextBlock _text = new()
    {
        FontFamily = new Media.FontFamily("Microsoft YaHei UI"),
        FontSize = 13,
        Foreground = new SolidColorBrush(Media.Color.FromRgb(76, 62, 106))
    };
    private long _started;
    private double _lastX, _lastY;

    internal CompanionBubble()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        AllowsTransparency = true;
        Background = Media.Brushes.Transparent;
        Topmost = true;
        ShowActivated = ShowInTaskbar = Focusable = IsHitTestVisible = false;
        Content = new Border
        {
            Background = new SolidColorBrush(Media.Color.FromArgb(248, 253, 252, 255)),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Media.Color.FromRgb(211, 202, 232)),
            Padding = new Thickness(14, 8, 14, 8),
            Child = _text
        };
        SourceInitialized += (_, _) =>
        {
            Win32WindowHelper.ApplyToolWindowStyle(this);
            Win32WindowHelper.SetClickThrough(this, true);
        };
    }

    internal void Present(string line, long now)
    {
        _text.Text = line;
        _started = now;
        _lastX = _lastY = double.NaN;
        Opacity = 0;
        Show();
        UpdateLayout();
    }

    internal void Follow(ScreenRect pet, nint petHandle, double opacity, long now)
    {
        if (!IsVisible) return;
        long elapsed = now - _started;
        if (elapsed >= 3600)
        {
            Hide();
            return;
        }

        var area = Screen.FromHandle(petHandle).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        double width = ActualWidth * dpi.DpiScaleX, height = ActualHeight * dpi.DpiScaleY;
        double x = pet.CenterX - width / 2;
        double y = pet.Top - height;
        if (y < area.Top)
        {
            // 高窗沿上优先排到身旁，避免挡住脸。
            x = pet.Right + width <= area.Right ? pet.Right : pet.Left - width;
            y = pet.Top + pet.Height * .18;
        }
        x = Math.Round(Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - width)));
        y = Math.Round(Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - height)));
        if (x != _lastX || y != _lastY)
        {
            Win32WindowHelper.MovePhysical(this, x, y);
            (_lastX, _lastY) = (x, y);
        }
        Opacity = opacity * Math.Clamp(Math.Min(elapsed / 180d, (3600 - elapsed) / 320d), 0, 1);
    }
}
