using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AnimaDesk.App;
using AnimaDesk.Core.Logic;
using AnimaDesk.Core.Models;
using Forms = System.Windows.Forms;

internal static class Program
{
    private static T Field<T>(object obj, string name) =>
        (T)obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(obj)!;

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void Flush() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void Preview(Window panel, string file)
    {
        Flush();
        var root = (FrameworkElement)panel.Content;
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(AppContext.BaseDirectory, file + ".png"));
        encoder.Save(stream);
    }

    // 在项目根运行。只操作独立实例和测试输出目录，不读取用户偏好。
    [STAThread]
    private static void Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var invisible = new Style(typeof(Window));
        invisible.Setters.Add(new Setter(UIElement.OpacityProperty, 0d));
        invisible.Setters.Add(new Setter(Window.ShowActivatedProperty, false));
        invisible.Setters.Add(new Setter(Window.ShowInTaskbarProperty, false));
        var dir = Path.GetFullPath("characters/gpt-dragon");
        var model = CharacterManifest.LoadFromFile(Path.Combine(dir, "character.json"));
        var store = new SettingsStore(Path.Combine(AppContext.BaseDirectory, "check-settings.json"));
        var cfg = new PetSettings { ClickThroughEnabled = true, LastLeft = 365, LastTop = 125 };
        var pet = new MainWindow(model, Path.Combine(dir, model.Spritesheet), cfg, store)
            { Opacity = 0, ShowActivated = false };
        try
        {
            pet.Show();
            Flush();
            pet.Hide();
            var tray = Field<object>(pet, "_trayService");
            var trayMenu = Field<Forms.ContextMenuStrip>(tray, "_menu");
            var context = Field<ContextMenu>(pet, "_contextMenu");
            var entry = context.Items.OfType<MenuItem>().SingleOrDefault(i => i.Header.ToString() == "设置中心");
            Check(entry != null && context.Items.OfType<MenuItem>().Count() <= 9, "检查右键精简和设置入口");
            var open = trayMenu.Items.OfType<Forms.ToolStripMenuItem>().Single(i => i.Text == "设置中心");
            app.Resources.Add(typeof(MainWindow).Assembly.GetType("AnimaDesk.App.SettingsWindow")!, invisible);
            open.PerformClick();
            Flush();
            var panel = app.Windows.OfType<Window>().Single(w => w != pet);
            Check(panel.IsVisible && !pet.IsVisible && panel.Opacity == 0, "隐藏、穿透时仍可独立打开");
            entry!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(app.Windows.Count == 2, "重复打开复用同一窗口");
            T Find<T>(string id) => (T)panel.FindName(id);
            void Click(string id)
            {
                var control = Find<ButtonBase>(id);
                Check(control.IsEnabled, id + " 未启用");
                if (control is ToggleButton toggle) toggle.IsChecked = toggle.IsChecked != true;
                control.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            Preview(panel, "behavior");
            Click("Custom");
            var min = Find<TextBox>("MinSeconds");
            var max = Find<TextBox>("MaxSeconds");
            min.Text = "20";
            Check(store.Load().CustomIdleMinSeconds == 3 && Find<TextBlock>("RangeError").IsVisible, "无效输入不落盘");
            max.Text = "20";
            Check(store.Load().CustomIdleMinSeconds == 20 && store.Load().CustomIdleMaxSeconds == 20, "固定值写盘");
            Click("Stand");
            Click("Flight");
            Check(cfg.AllowStandingFlight && cfg.AllowRandomFlight, "设置站立飞行");
            Click("Flight");
            Click("Perch");
            Check(!store.Load().WindowPerchEnabled, "窗沿开关写盘");
            Click("Quiet");
            Check(cfg.AllowRandomFlight && !cfg.AllowStandingFlight && !Find<CheckBox>("Flight").IsEnabled, "安静时保留两套偏好");
            Preview(panel, "custom");
            var frequency = context.Items.OfType<MenuItem>().Single(i => i.Header.ToString() == "活跃频率");
            frequency.Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(Find<RadioButton>("Relaxed").IsChecked == true && !min.IsVisible, "右键切档同步");
            Click("ResetPage");
            Check(cfg.WindowPerchEnabled && cfg.ClickThroughEnabled && cfg.Parking == ParkingMode.FreeHover && cfg.Frequency == ActivityFrequency.Moderate, "行为重置隔离");
            Click("Quiet");
            Click("GeneralTab");
            Find<Slider>("SizeSlider").Value = 135;
            Check(Math.Abs(store.Load().Scale - 1.35) < .001, "大小即时应用");
            Click("Gaze");
            Check(!store.Load().GazeFollowEnabled, "眼神保存");
            Preview(panel, "general");
            trayMenu.Items.OfType<Forms.ToolStripMenuItem>().Single(i => i.Text!.StartsWith("鼠标穿透")).PerformClick();
            Check(!cfg.ClickThroughEnabled && Find<CheckBox>("Through").IsChecked == false, "托盘恢复穿透");
            Click("ResetPage");
            Check(cfg.Mode == CompanionMode.Quiet && cfg.GazeFollowEnabled && cfg.Scale == 1, "常规重置隔离");
            panel.Close();
            open.PerformClick();
            Flush();
            Check(app.Windows.Count == 2 && app.Windows.OfType<Window>().Any(w => w != panel && w != pet), "关闭后可以重开");
            Console.WriteLine("设置中心独立窗口、菜单同步、输入校验、行为偏好、穿透恢复、分页重置通过");
        }
        finally
        {
            pet.CleanupBeforeExit();
            pet.Close();
        }
    }
}
