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

    private static void CheckDaily(MainWindow pet, CharacterManifest model, AutonomousPetBrain brain, MenuItem menu)
    {
        var player = Field<SpriteTimelinePlayer>(pet, "_player");
        var render = typeof(MainWindow).GetMethod("RenderFrame", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var sprite = (Image)pet.FindName("SpriteImage");
        var set = model.Animations.Keys.ToHashSet();
        var world = new WorldSnapshot([], []);
        var sheet = new DrawingVisual();
        bool export = Environment.GetCommandLineArgs().Contains("--preview");
        var clips = new System.Collections.Generic.List<BitmapSource>[3];
        var pixels = new uint[384 * 416];
        using (var dc = sheet.RenderOpen())
        {
            int row = 0;
            foreach (var item in menu.Items.OfType<MenuItem>())
            {
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Check(brain.Phase == PetBehaviorPhase.Emote, "日常动作进入表演");
                int index = 0;
                clips[row] = new();
                for (int ms = 0; ms <= 4000; ms += 50)
                {
                    player.Advance(50);
                    var step = brain.Step(50, world, CompanionMode.Quiet, true, false, set);
                    if (step.RequestedAnimation is { } action) player.Play(action, step.RestartAnimation);
                    render.Invoke(pet, [player.CurrentFrameRef]);
                    if (brain.Phase == PetBehaviorPhase.Idle) break;
                    var source = (BitmapSource)sprite.Source;
                    source.CopyPixels(pixels, 384 * 4, 0);
                    Check(pixels[391 * 384 + 174] >= 0xf0000000 && pixels[391 * 384 + 206] >= 0xf0000000, "双脚落地");
                    for (int y = 0; y < 416; y++)
                        Check(pixels[y * 384] == 0 && pixels[y * 384 + 383] == 0, "左右边缘保持透明");
                    for (int x = 0; x < 384; x++)
                        Check(pixels[x] == 0 && pixels[415 * 384 + x] == 0, "上下边缘保持透明");
                    for (int y = 315; y < 360; y++)
                    for (int x = 247; x < 299; x++)
                        Check(pixels[y * 384 + x] >= 0xc0000000, $"裙摆和尾巴断开 {x},{y}，{item.Header} / {ms}");
                    if (export || ms % 500 == 0)
                    {
                        var snapshot = BitmapSource.Create(384, 416, 96, 96, PixelFormats.Pbgra32, null, pixels, 384 * 4);
                        snapshot.Freeze();
                        if (export) clips[row].Add(snapshot);
                        if (ms % 500 == 0 && index < 6)
                            dc.DrawImage(snapshot, new Rect(index++ * 192, row * 208, 192, 208));
                    }
                }
                Check(index == 6 && brain.Phase == PetBehaviorPhase.Idle, "完整播放并回到原地");
                row++;
            }
        }
        var bitmap = new RenderTargetBitmap(1152, 624, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(sheet);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(AppContext.BaseDirectory, "daily.png"));
        encoder.Save(file);
        if (export) ExportDaily(clips);
        Console.WriteLine("日常小动作点播和收尾通过");
    }

    private static void ExportDaily(System.Collections.Generic.List<BitmapSource>[] clips)
    {
        var gif = new GifBitmapEncoder();
        string[] names = ["偷偷瞄尾巴", "舒展小翅膀", "困得点点头"];
        var bg = new SolidColorBrush(Color.FromRgb(247, 247, 255));
        var ink = new SolidColorBrush(Color.FromRgb(85, 73, 115));
        var pixels = new uint[720 * 298];
        var indexed = new byte[pixels.Length];
        var lookup = new System.Collections.Generic.Dictionary<uint, byte>();
        BitmapPalette? palette = null;
        for (int i = 0; i < 82; i++)
        {
            var canvas = new DrawingVisual();
            using (var dc = canvas.RenderOpen())
            {
                dc.DrawRectangle(bg, null, new Rect(0, 0, 720, 298));
                for (int j = 0; j < 3; j++)
                {
                    var clip = clips[j];
                    var label = new FormattedText(names[j], System.Globalization.CultureInfo.GetCultureInfo("zh-CN"),
                        FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 15, ink, 1);
                    dc.DrawImage(clip[Math.Clamp(i - 4, 0, clip.Count - 1)], new Rect(j * 240, 0, 240, 260));
                    dc.DrawText(label, new Point(j * 240 + (240 - label.Width) / 2, 264));
                }
            }
            var frame = new RenderTargetBitmap(720, 298, 96, 96, PixelFormats.Pbgra32);
            frame.Render(canvas);
            // 固定整段调色板，保证静止区域在相邻帧中保持同色。
            palette ??= new BitmapPalette(frame, 255);
            frame.CopyPixels(pixels, 720 * 4, 0);
            for (int p = 0; p < pixels.Length; p++)
            {
                uint rgb = pixels[p];
                if (!lookup.TryGetValue(rgb, out byte selected))
                {
                    int best = int.MaxValue;
                    for (int k = 0; k < palette.Colors.Count; k++)
                    {
                        var c = palette.Colors[k];
                        int r = (byte)(rgb >> 16) - c.R, g = (byte)(rgb >> 8) - c.G, b = (byte)rgb - c.B;
                        int error = r*r + g*g + b*b;
                        if (error < best) (best, selected) = (error, (byte)k);
                    }
                    lookup[rgb] = selected;
                }
                indexed[p] = selected;
            }
            gif.Frames.Add(BitmapFrame.Create(BitmapSource.Create(720, 298, 96, 96, PixelFormats.Indexed8, palette, indexed, 720)));
        }
        using var memory = new MemoryStream();
        gif.Save(memory);
        var bytes = memory.ToArray();
        int offset = 13 + ((bytes[10] & 128) == 0 ? 0 : 3 * (2 << (bytes[10] & 7)));
        using var output = File.Create(Path.Combine(AppContext.BaseDirectory, "daily.gif"));
        output.Write(bytes, 0, offset);
        output.Write(new byte[] { 33, 255, 11 });
        output.Write("NETSCAPE2.0"u8);
        output.Write(new byte[] { 3, 1, 0, 0, 0 });
        // WPF 编码器会把多帧的延时写成零。只遍历 GIF 块边界，原样保留调色板和压缩数据。
        while (offset < bytes.Length && bytes[offset] != 0x3b)
        {
            if (bytes[offset] == 0x21)
            {
                offset += 2;
                while (bytes[offset] != 0) offset += bytes[offset] + 1;
                offset++;
                continue;
            }
            Check(bytes[offset] == 0x2c, "预览帧格式");
            output.Write(new byte[] { 0x21, 0xf9, 4, 0, 5, 0, 0, 0 });
            int start = offset, flags = bytes[offset + 9];
            offset += 10 + ((flags & 128) == 0 ? 0 : 3 * (2 << (flags & 7)));
            offset++;
            while (bytes[offset] != 0) offset += bytes[offset] + 1;
            output.Write(bytes, start, ++offset - start);
        }
        output.WriteByte(0x3b);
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
        var folder = Path.GetFullPath("characters/gpt-dragon");
        var model = CharacterManifest.LoadFromFile(Path.Combine(folder, "character.json"));
        var store = new SettingsStore(Path.Combine(AppContext.BaseDirectory, "check-settings.json"));
        var cfg = new PetSettings { ClickThroughEnabled = true, LastLeft = 365, LastTop = 125 };
        var pet = new MainWindow(model, Path.Combine(folder, model.Spritesheet), cfg, store)
            { Opacity = 0, ShowActivated = false };
        try
        {
            pet.Show();
            Flush();
            var brain = Field<AutonomousPetBrain>(pet, "_brain");
            var dailyMenu = Field<ContextMenu>(pet, "_contextMenu").Items.OfType<MenuItem>()
                .Single(i => i.Header.ToString() == "互动小动作").Items.OfType<MenuItem>()
                .Single(i => i.Header.ToString() == "日常小动作");
            Check(dailyMenu.Items.Count == 3, "三种新动作可点播");
            brain.BeginDrag(400, 400);
            brain.SetParkingMode(ParkingMode.StandInPlace, new WorldSnapshot([], []), true);
            brain.EndDrag(new WorldSnapshot([], []), true);
            var originalMode = cfg.Parking;
            cfg.Parking = ParkingMode.StandInPlace;
            CheckDaily(pet, model, brain, dailyMenu);
            cfg.Parking = originalMode;
            brain.SetParkingMode(originalMode, new WorldSnapshot([], []), true);
            var player = Field<SpriteTimelinePlayer>(pet, "_player");
            const BindingFlags nonPublic = BindingFlags.NonPublic | BindingFlags.Instance;
            void Invoke(string method, params object[] args) => typeof(MainWindow).GetMethod(method, nonPublic)!.Invoke(pet, args);
            foreach (var activity in new[] { PetActionState.ReadBook, PetActionState.Coding })
            {
                Invoke("PlayInteraction", activity);
                Invoke("OnTick", pet, EventArgs.Empty);
                player.Play(activity, restartIfSame: true);
                player.Advance(1030);
                typeof(MainWindow).GetField("_pointerDownOnHead", nonPublic)!.SetValue(pet, true);
                Invoke("EndPointerInteraction", true);
                Check(brain.Phase == PetBehaviorPhase.Activity, "摸头不能中断活动");
                player.Advance(660);
                Invoke("RenderFrame", player.CurrentFrameRef);
                var sprite = (Image)pet.FindName("SpriteImage");
                Check(sprite.Source is WriteableBitmap && player.CurrentState == activity, "使用当前活动姿势回应");
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create((BitmapSource)sprite.Source));
                using var stream = File.Create(Path.Combine(AppContext.BaseDirectory, activity + ".png"));
                encoder.Save(stream);
                player.Advance(1350);
                Invoke("RenderFrame", player.CurrentFrameRef);
                Check(sprite.Source is not WriteableBitmap && player.CurrentState == activity, "摸头后继续播放");
            }
            Console.WriteLine("阅读与编程摸头通过");
            var poses = Field<object>(pet, "_poses");
            var sitting = model.Animations[PetActionState.ReadBook];
            Invoke("RenderFrame", new SpriteFrameRef(null, 0, 0));
            var standing = ((Image)pet.FindName("SpriteImage")).Source;
            Invoke("RenderFrame", sitting.Frames[0].ToFrameRef(sitting.Sheet));
            var seated = ((Image)pet.FindName("SpriteImage")).Source;
            // 以左右眼深色线条的重心检查左右漂移，避免两张脸错位后又突然对齐。
            static double EyeCenter(BitmapSource frame)
            {
                var pixels = new uint[112 * 44];
                new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0)
                    .CopyPixels(new Int32Rect(128, 174, 112, 44), pixels, 112 * 4, 0);
                double total = 0, moment = 0;
                for (int i = 0; i < pixels.Length; i++)
                {
                    double ink = Math.Max(0, 135 - (int)((pixels[i] >> 8) & 255));
                    total += ink;
                    moment += ink * (i % 112);
                }
                return moment / total;
            }
            var transition = new DrawingVisual();
            double previous = EyeCenter((BitmapSource)standing);
            using (var scene = transition.RenderOpen())
            {
                for (int i = 0; i <= 10; i++)
                {
                    var source = (BitmapSource)poses.GetType().GetMethod("Seat", nonPublic)!
                        .Invoke(poses, [standing, seated, i / 10.0])!;
                    if (i == 0 || i == 10) Check(source == (i == 0 ? standing : seated), "坐姿起止帧复用原画");
                    double center = EyeCenter(source);
                    Check(Math.Abs(center - previous) < 2, $"坐姿过渡第 {i} 步眼睛横向跳动 {center - previous:F2} 像素");
                    previous = center;
                    scene.DrawImage(source.Clone(), new Rect((i % 6) * 192, i / 6 * 208, 192, 208));
                }
            }
            var seats = new RenderTargetBitmap(1152, 416, 96, 96, PixelFormats.Pbgra32);
            seats.Render(transition);
            var seatPng = new PngBitmapEncoder();
            seatPng.Frames.Add(BitmapFrame.Create(seats));
            using (var stream = File.Create(Path.Combine(AppContext.BaseDirectory, "seat.png"))) seatPng.Save(stream);
            var sheet = new DrawingVisual();
            var drawTime = System.Diagnostics.Stopwatch.StartNew();
            using (var dc = sheet.RenderOpen())
            {
                int row = 0;
                foreach (int dir in new[] { 1, -1 })
                {
                    for (int i = 0; i < 10; i++)
                    {
                        bool turn = i < 2;
                        int col = turn ? 4 : i - 2;
                        var frame = new SpriteFrameRef(null, turn ? (dir == 1 ? 9 : 10) : (dir == 1 ? 1 : 2), col);
                        Invoke("RenderFrame", frame);
                        var source = ((Image)pet.FindName("SpriteImage")).Source;
                        var result = (BitmapSource)poses.GetType().GetMethod(turn ? "Turn" : "Stride", nonPublic)!
                            .Invoke(poses, turn ? [source, dir, i * .95] : [source, dir, col, .15])!;
                        Check(result.PixelWidth == 384 && result.PixelHeight == 416, "走姿保持原画分辨率");
                        dc.DrawImage(result.Clone(), new Rect(i * 144, row * 156, 144, 156));
                    }
                    row++;
                }
            }
            Console.WriteLine($"两侧转身和迈步共 20 张，含快照耗时 {drawTime.ElapsedMilliseconds} ms");
            var walk = new RenderTargetBitmap(1440, 312, 96, 96, PixelFormats.Pbgra32);
            walk.Render(sheet);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(walk));
            using (var file = File.Create(Path.Combine(AppContext.BaseDirectory, "walk.png"))) png.Save(file);
            pet.Hide();
            var tray = Field<object>(pet, "_trayService");
            var trayMenu = Field<Forms.ContextMenuStrip>(tray, "_menu");
            var handle = new System.Windows.Interop.WindowInteropHelper(pet).Handle;
            var others = Forms.Screen.AllScreens.Where(s => !s.Primary).ToArray();
            var recall = trayMenu.Items.OfType<Forms.ToolStripMenuItem>().Single(i => i.Text == "唤回主屏右下角");
            foreach (var screen in others)
            {
                pet.Show();
                var work = screen.WorkingArea;
                double x = work.Left + (work.Width - brain.Body.Width) / 2;
                double y = work.Top + (work.Height - brain.Body.Height) / 2;
                brain.BeginDrag(x, y);
                Invoke("MoveIfNeeded", x, y);
                Flush();
                Check(Forms.Screen.FromHandle(handle).DeviceName == screen.DeviceName, "实际移动到副屏");
                double scale = VisualTreeHelper.GetDpi(pet).DpiScaleX;
                brain.EndDrag(new WorldSnapshot([], []), false);
                pet.Hide();
                recall.PerformClick();
                Flush();
                Check(pet.IsVisible && Forms.Screen.FromHandle(handle).Primary, "托盘唤回实际主屏");
                var primary = Forms.Screen.FromHandle(handle).WorkingArea;
                var position = pet.PointToScreen(default);
                Check(Math.Abs(position.Y + brain.Body.Height * AutonomousPetBrain.FootRatio - primary.Bottom) < 2 &&
                      Math.Abs(position.X - brain.Body.Left) < 2, "屏幕、行为坐标和脚底一致");
                Check(cfg.ClickThroughEnabled && store.Load().ClickThroughEnabled, "穿透开关保持");
                Console.WriteLine($"独立窗口从副屏 {work.Width}×{work.Height} 缩放 {scale:P0} 唤回主屏 {primary.Width}×{primary.Height} 缩放 {VisualTreeHelper.GetDpi(pet).DpiScaleX:P0}");
                pet.Hide();
            }
            if (others.Length == 0) Console.WriteLine("无副屏，跳过实际跨屏唤回");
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
            Check(Find<CheckBox>("Remember").IsChecked == true && Find<CheckBox>("Bubbles").IsChecked == false,
                "记住点播，气泡默认关闭");
            Click("Bubbles");
            Preview(panel, "general");
            pet.Show();
            Flush();
            var actions = context.Items.OfType<MenuItem>().Single(i => i.Header.ToString() == "互动小动作");
            actions.Items.OfType<MenuItem>().Single(i => i.Header.ToString() == "捧书看书")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Invoke("OnTick", pet, EventArgs.Empty);
            player.Advance(1040);
            typeof(MainWindow).GetField("_pointerDownOnHead", nonPublic)!.SetValue(pet, true);
            Invoke("EndPointerInteraction", true);
            Flush();
            var bubble = app.Windows.OfType<Window>().Single(w => w != panel && w != pet);
            Check(bubble.IsVisible && !bubble.ShowActivated && !bubble.IsHitTestVisible && !bubble.ShowInTaskbar,
                "气泡不抢焦点和鼠标");
            Preview(bubble, "reply");
            Click("Bubbles");
            Check(!bubble.IsVisible, "关闭立即生效");
            pet.Hide();
            int Preference()
            {
                using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(store.FilePath));
                return json.RootElement.GetProperty("StudyBalance").GetInt32();
            }
            Check(Preference() == 1, "只记住手动点播");
            Click("Remember");
            Check(Preference() == 0, "关闭清除学习偏好");
            trayMenu.Items.OfType<Forms.ToolStripMenuItem>().Single(i => i.Text!.StartsWith("鼠标穿透")).PerformClick();
            Check(!cfg.ClickThroughEnabled && Find<CheckBox>("Through").IsChecked == false, "托盘恢复穿透");
            Click("ResetPage");
            Check(cfg.Mode == CompanionMode.Quiet && cfg.GazeFollowEnabled && cfg.Scale == 1, "常规重置隔离");
            panel.Close();
            open.PerformClick();
            Flush();
            Check(app.Windows.OfType<Window>().Count(w => w != panel && w != pet && w.IsVisible) == 1, "关闭后可以重开");
            Console.WriteLine("设置中心独立窗口、菜单同步、输入校验、行为偏好、穿透恢复、分页重置通过");
        }
        finally
        {
            pet.CleanupBeforeExit();
            pet.Close();
        }
    }
}
