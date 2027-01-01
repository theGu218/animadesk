using System;
using System.Collections.Generic;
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
using AnimaDesk.App.Rendering;
using AnimaDesk.Core.Logic;
using AnimaDesk.Core.Models;
using Forms = System.Windows.Forms;

internal static partial class Program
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
        var names = new string[3];
        var pixels = new uint[384 * 416];
        using (var dc = sheet.RenderOpen())
        {
            int row = 0;
            foreach (var item in menu.Items.OfType<MenuItem>())
            {
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Check(brain.Phase == PetBehaviorPhase.Emote, "日常动作进入表演");
                int index = 0;
                clips[row % 3] = new();
                names[row % 3] = item.Header.ToString()!;
                bool stretch = names[row % 3] == "伸个懒腰";
                int leftTail = 0;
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
                    if (stretch)
                    {
                        // 新动作里尾巴从右边绕到左边，检查裙摆宽度和尾尖实际位移。
                        for (int y = 315; y < 360; y++)
                            Check(Enumerable.Range(0, 384).Count(x => pixels[y * 384 + x] >= 0xc0000000) >= 85,
                                $"伸懒腰衣摆破损 {y} / {ms}");
                        if (ms is >= 1400 and <= 2300)
                            for (int y = 200; y < 350; y++)
                            for (int x = 0; x < 46; x++)
                                if (pixels[y * 384 + x] >= 0xc0000000) leftTail++;
                    }
                    else
                    {
                        for (int y = 315; y < 360; y++)
                        for (int x = 247; x < 299; x++)
                            Check(pixels[y * 384 + x] >= 0xc0000000, $"裙摆和尾巴断开 {x},{y}，{item.Header} / {ms}");
                    }
                    if (export || ms % 250 == 0)
                    {
                        var snapshot = BitmapSource.Create(384, 416, 96, 96, PixelFormats.Pbgra32, null, pixels, 384 * 4);
                        snapshot.Freeze();
                        if (export) clips[row % 3].Add(snapshot);
                        if (ms % 250 == 0 && index < 6)
                            dc.DrawImage(snapshot, new Rect(index++ * 192, row * 208, 192, 208));
                    }
                }
                if (stretch) Check(leftTail > 1000, "抬手后应看到视频中的尾尖绕到左边");
                Check(index >= 5 && brain.Phase == PetBehaviorPhase.Idle, "完整播放并回到原地");
                if (export && (row % 3 == 2 || row == menu.Items.Count - 1))
                {
                    for (int pad = row % 3 + 1; pad < 3; pad++)
                    {
                        clips[pad] = new() { clips[row % 3][^1] };
                        names[pad] = "收势";
                    }
                    ExportPreview(clips, names, clips.Max(c => c.Count) + 9,
                        row < 3 ? "daily.gif" : $"daily-{row/3 + 1}.gif");
                }
                row++;
            }
        }
        var bitmap = new RenderTargetBitmap(1152, 208 * menu.Items.Count, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(sheet);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(AppContext.BaseDirectory, "daily.png"));
        encoder.Save(file);
        Console.WriteLine("日常小动作点播和收尾通过");
    }

    private static void ExportPreview(System.Collections.Generic.List<BitmapSource>[] clips,
        string[] names, int frameCount, string filename, double[]? walkOffsets = null, byte delayCs = 5)
    {
        var gif = new GifBitmapEncoder();
        var bg = new SolidColorBrush(Color.FromRgb(247, 247, 255));
        var ink = new SolidColorBrush(Color.FromRgb(85, 73, 115));
        var pixels = new uint[720 * 298];
        var indexed = new byte[pixels.Length];
        var lookup = new System.Collections.Generic.Dictionary<uint, byte>();
        BitmapPalette? palette = null;
        for (int i = 0; i < frameCount; i++)
        {
            var canvas = new DrawingVisual();
            using (var dc = canvas.RenderOpen())
            {
                dc.DrawRectangle(bg, null, new Rect(0, 0, 720, 298));
                for (int j = 0; j < clips.Length; j++)
                {
                    var clip = clips[j];
                    var label = new FormattedText(names[j], System.Globalization.CultureInfo.GetCultureInfo("zh-CN"),
                        FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 15, ink, 1);
                    int index = Math.Clamp(i - 4, 0, clip.Count - 1);
                    if (walkOffsets != null && j == 1)
                    {
                        dc.DrawImage(clip[index], new Rect(240 + walkOffsets[index], 0, 240, 260));
                        dc.DrawText(label, new Point(480 - label.Width / 2, 264));
                        continue;
                    }
                    dc.DrawImage(clip[index], new Rect(j * 240, 0, 240, 260));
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
        using var output = File.Create(Path.Combine(AppContext.BaseDirectory, filename));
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
            output.Write(new byte[] { 0x21, 0xf9, 4, 0, delayCs, 0, 0, 0 });
            int start = offset, flags = bytes[offset + 9];
            offset += 10 + ((flags & 128) == 0 ? 0 : 3 * (2 << (flags & 7)));
            offset++;
            while (bytes[offset] != 0) offset += bytes[offset] + 1;
            output.Write(bytes, start, ++offset - start);
        }
        output.WriteByte(0x3b);
    }

    private static void CheckSeat(MainWindow pet, CharacterManifest model, object poses)
    {
        const BindingFlags nonPublic = BindingFlags.NonPublic | BindingFlags.Instance;
        var render = typeof(MainWindow).GetMethod("RenderFrame", nonPublic)!;
        var sprite = (Image)pet.FindName("SpriteImage");
        BitmapSource Render(SpriteFrameRef frame)
        {
            render.Invoke(pet, [frame]);
            return (BitmapSource)sprite.Source;
        }
        var sitting = model.Animations[PetActionState.ReadBook];
        var standing = Render(new SpriteFrameRef(null, 0, 0));
        var seated = Render(sitting.Frames[0].ToFrameRef(sitting.Sheet));
        var seatMethod = poses.GetType().GetMethod("Seat", nonPublic)!;
        BitmapSource SampleSeat(BitmapSource target, double t) =>
            (BitmapSource)seatMethod.Invoke(poses, [standing, target, t])!;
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
        // 大片半透明区域意味着两套不重合的裙边或鞋底在互相叠化。
        static int GhostPixels(BitmapSource frame)
        {
            var pixels = new uint[384 * 132];
            new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0)
                .CopyPixels(new Int32Rect(0, 280, 384, 132), pixels, 384 * 4, 0);
            return pixels.Count(p => (p >> 24) is > 40 and < 215);
        }
        var transition = new DrawingVisual();
        var detail = new DrawingVisual();
        using (var lower = detail.RenderOpen())
        using (var scene = transition.RenderOpen())
        {
            double[] moments = [0, .45, .55, .56, .65, 1];
            for (int slot = 0; slot < moments.Length; slot++)
            {
                var crop = new CroppedBitmap(SampleSeat(seated, moments[slot]).Clone(), new Int32Rect(0, 224, 384, 192));
                lower.DrawImage(crop, new Rect(slot % 3 * 384, slot / 3 * 192, 384, 192));
            }
            for (int i = 0; i <= 10; i++)
            {
                var source = SampleSeat(seated, i / 10.0);
                if (i == 0 || i == 10) Check(source == (i == 0 ? standing : seated), "坐姿起止帧复用原画");
                scene.DrawImage(source.Clone(), new Rect((i % 6) * 192, i / 6 * 208, 192, 208));
            }
        }
        var details = new RenderTargetBitmap(1152, 384, 96, 96, PixelFormats.Pbgra32);
        details.Render(detail);
        var detailPng = new PngBitmapEncoder();
        detailPng.Frames.Add(BitmapFrame.Create(details));
        using (var stream = File.Create(Path.Combine(AppContext.BaseDirectory, "seat-detail.png"))) detailPng.Save(stream);
        foreach (var state in new[] { PetActionState.ReadBook, PetActionState.Coding, PetActionState.SitDangle })
        {
            var animation = model.Animations[state];
            var target = Render(animation.Frames[0].ToFrameRef(animation.Sheet));
            int limit = Math.Max(GhostPixels(standing), GhostPixels(target));
            var previous = ReadLayer(SampleSeat(target, .35));
            int jumps = 0, knee = 0;
            for (int n = 36; n <= 78; n++)
            {
                var current = ReadLayer(SampleSeat(target, n / 100.0));
                Check(current.Skip(280 * Width).Count(p => p >> 24 is > 40 and < 215) < 1350,
                    $"站坐 {n}% 裙边半透明面积过大");
                int edges = 0, cloth = 0;
                for (int i = 280 * Width; i < 406 * Width; i++)
                {
                    if (Math.Abs((int)(current[i] >> 24) - (int)(previous[i] >> 24)) > 160) edges++;
                    if (i % Width is >= 145 and <= 224 && i / Width is >= 316 and <= 365 &&
                        Math.Abs((int)(current[i] & 255) - (int)(previous[i] & 255)) > 42) cloth++;
                }
                jumps = Math.Max(jumps, edges);
                knee = Math.Max(knee, cloth);
                previous = current;
            }
            Console.WriteLine($"{state} 站坐每百分之一进度，外沿跳变峰值 {jumps}，膝部 {knee}");
            Check(jumps < 1100 && knee < 120, "坐下时不应整圈换裙摆或瞬间盖住膝盖");
            var end = Render(animation.Frames[^1].ToFrameRef(animation.Sheet));
            for (int n = 10; n >= 0; n--)
            {
                var image = SampleSeat(end, n / 10.0);
                Check(GhostPixels(image) <= Math.Max(GhostPixels(end), limit) * 2,
                    $"{state} 起身时衣摆重影");
                if (n == 0) Check(image == standing, "起身后复用原画");
            }
            int peak = 0;
            double last = EyeCenter(standing);
            for (int n = 0; n <= 40; n++)
            {
                var frame = SampleSeat(target, n / 40.0);
                double eye = EyeCenter(frame);
                Check(Math.Abs(eye - last) < 2, $"{state} 眼睛在第 {n} 步跳动 {eye - last:F2}");
                last = eye;
                peak = Math.Max(peak, GhostPixels(frame));
            }
            Console.WriteLine($"{state} 裙边与鞋底半透明像素，端点上限 {limit}，过渡峰值 {peak}");
            Check(peak <= limit * 2, $"{state} 裙边或脚部出现大面积双影");
        }
        var seats = new RenderTargetBitmap(1152, 416, 96, 96, PixelFormats.Pbgra32);
        seats.Render(transition);
        var seatPng = new PngBitmapEncoder();
        seatPng.Frames.Add(BitmapFrame.Create(seats));
        using (var stream = File.Create(Path.Combine(AppContext.BaseDirectory, "seat.png"))) seatPng.Save(stream);
        if (Environment.GetCommandLineArgs().Contains("--preview"))
        {
            var clips = new System.Collections.Generic.List<BitmapSource>[3];
            for (int column = 0; column < 3; column++)
            {
                int factor = 1 << column;
                int down = sitting.Frames[0].DurationMs * factor;
                int up = sitting.Frames[^1].DurationMs * factor;
                clips[column] = new();
                for (int ms = 0; ms <= down + up + 500; ms += 50)
                {
                    double t = Math.Clamp(Math.Min(ms / (double)down,
                        (down + 500 + up - ms) / (double)up), 0, 1);
                    clips[column].Add(SampleSeat(seated, t).Clone());
                }
                clips[column].Add(standing);
            }
            ExportPreview(clips, ["原速", "二倍慢放", "四倍慢放"], clips[2].Count + 9, "seat.gif");
        }
    }

    // 在相同路程上实际推进大脑、时间轴和窗口渲染。镜头跟随角色，保留两侧收步的真实相位。
    private static void CheckWalkPlayback(MainWindow pet, CharacterManifest model)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var startWalk = typeof(AutonomousPetBrain).GetMethod("StartWalk", flags)!;
        var move = typeof(MainWindow).GetMethod("MoveIfNeeded", flags)!;
        var origin = pet.PointToScreen(default);
        var area = Forms.Screen.PrimaryScreen!.WorkingArea;
        double worst = 0;
        var brainField = typeof(MainWindow).GetField("_brain", flags)!;
        var saved = brainField.GetValue(pet);
        var player = Field<SpriteTimelinePlayer>(pet, "_player");
        var render = typeof(MainWindow).GetMethod("RenderFrame", flags)!;
        var update = typeof(MainWindow).GetMethod("UpdateSteps", flags)!;
        var sprite = (Image)pet.FindName("SpriteImage");
        var floor = new PerchSurface(-1, SurfaceKind.TaskbarFloor, 0, 1920, 1040);
        var world = new WorldSnapshot([new ScreenRect(0, 0, 1920, 1040)], [floor]);
        var available = model.Animations.Keys.ToHashSet();
        var clips = new System.Collections.Generic.List<BitmapSource>[3];
        var offsets = new System.Collections.Generic.List<double>[2];
        try
        {
            for (int c = 0; c < 3; c++)
            {
                double height = c == 2 ? 345 : 230;
                int direction = c == 0 ? -1 : 1;
                int interval = c == 2 ? 25 : 50;
                var brain = new AutonomousPetBrain(800, 500, height * 384 / 416, height, new Random(115));
                var recorded = typeof(AutonomousPetBrain).GetProperty("RecordedWalkEnabled", flags)!;
                Check(recorded.GetValue(saved) is true, "日用窗口必须启用双向行走图集");
                recorded.SetValue(brain, true);
                // 与日用窗口一致：双向收步回正启用真实转身图集（左 turn-left-v1、右为镜像 turn-right-v1）。
                typeof(AutonomousPetBrain).GetProperty("RecordedTurnLeftEnabled", flags)!.SetValue(brain, true);
                typeof(AutonomousPetBrain).GetProperty("RecordedTurnRightEnabled", flags)!.SetValue(brain, true);
                var turnFrame = typeof(AutonomousPetBrain).GetProperty("RecordedTurnFrame", flags)!;
                brainField.SetValue(pet, brain);
                brain.ForceFlyTo(floor, 960);
                for (int i = 0; i < 500 && brain.Phase != PetBehaviorPhase.Idle; i++)
                    brain.Step(16, world, CompanionMode.Quiet, true);
                Check(brain.Body.PerchedSurfaceId == floor.SurfaceId, "散步前站稳");
                player.Play(PetActionState.Idle, true);
                render.Invoke(pet, [player.CurrentFrameRef]);
                clips[c] = new() { ((BitmapSource)sprite.Source).Clone() };
                if (c < 2) offsets[c] = new() { direction < 0 ? 10 + 185 * 260 / height : 10 };
                brain.Step(1, world, CompanionMode.Quiet, true, false, available);
                var personality = typeof(AutonomousPetBrain).GetProperty("Personality", flags)!.GetValue(brain)!;
                personality.GetType().GetMethod("Update", flags)!.Invoke(personality, [new PetSettings(), c == 2 ? 1 : 12, 1000L]);
                if (c == 1) personality.GetType().GetMethod("Pat", flags)!.Invoke(personality, [1000L]);
                startWalk.Invoke(brain, [960.0 + 185 * direction]);
                bool turned = false, moved = false, returned = false;
                var used = new System.Collections.Generic.HashSet<int>();
                var turnSeen = new System.Collections.Generic.HashSet<int>();
                for (int ms = 5; ms <= 7000; ms += 5)
                {
                    var step = brain.Step(5, world, CompanionMode.Lively, true, false, available);
                    if (step.Phase == PetBehaviorPhase.Walk)
                    {
                        update.Invoke(pet, [step, 5.0]);
                        render.Invoke(pet, [player.CurrentFrameRef]);
                        Check(sprite.Source is CroppedBitmap, "新步态应直接播放透明帧");
                        var rect = ((CroppedBitmap)sprite.Source).SourceRect;
                        int cell = rect.Y / 416 * 16 + rect.X / 384;
                        if (turnFrame.GetValue(brain) is int turnCell)
                        {
                            // 双向收步回正走真实转身图集（左 turn-left-v1、右 turn-right-v1，0..127 格）。
                            Check(cell == turnCell, "回正应播放真实转身图集对应格");
                            turnSeen.Add(cell);
                            returned |= moved;
                            double expectedX = 960 + 185 * direction;
                            Check(Math.Abs(expectedX - step.Left - brain.Body.Width / 2) < .01,
                                "真实转身收步时窗口位置稳定");
                        }
                        else
                        {
                            int frame = cell - (direction < 0 ? 64 : 0);
                            Check(frame is >= 0 and < 64, "必须使用对应方向的图格");
                            if (frame >= 32)
                            {
                                moved = true;
                                used.Add(frame);
                            }
                            else
                            {
                                turned |= !moved;
                                returned |= moved;
                                double expectedX = 960 + (moved ? 185 * direction : 0);
                                Check(Math.Abs(expectedX - step.Left - brain.Body.Width / 2) < .01,
                                    "原地转身和收步时窗口位置稳定");
                            }
                        }
                    }
                    else if (step.RequestedAnimation is { } action) player.Play(action, step.RestartAnimation);
                    if (ms % interval == 0 || step.Phase == PetBehaviorPhase.Idle)
                    {
                        double screenX = area.Left + area.Width * .5 + step.Left - 960;
                        double screenY = area.Top + area.Height * .5 - height * .5;
                        move.Invoke(pet, [screenX, screenY]);
                        var actual = pet.PointToScreen(default);
                        worst = Math.Max(worst, Math.Max(Math.Abs(actual.X - screenX), Math.Abs(actual.Y - screenY)));
                        render.Invoke(pet, [player.CurrentFrameRef]);
                        clips[c].Add(((BitmapSource)sprite.Source).Clone());
                        if (c < 2)
                            offsets[c].Add(offsets[c][0] + (step.Left + brain.Body.Width / 2 - 960) * 260 / height);
                    }
                    if (step.Phase == PetBehaviorPhase.Idle) break;
                }
                Check(turnSeen.Count == 128 && turnSeen.Contains(0) && turnSeen.Contains(127),
                    $"{(direction < 0 ? "左" : "右")}向收步应走完真实转身全部 128 格（实测 {turnSeen.Count} 格）");
                Check(turned && moved && returned && used.Count == 32 &&
                    brain.Phase == PetBehaviorPhase.Idle && player.CurrentState == PetActionState.Idle &&
                    clips[c].Count > 20, "散步应在原画站姿自然结束");
                if (c == 2)
                {
                    brain.ForceFlyTo(floor, 500);
                    typeof(MainWindow).GetMethod("OnTick", flags)!.Invoke(pet, [pet, EventArgs.Empty]);
                    var fly = model.Animations[PetActionState.Fly];
                    Check(player.CurrentState == PetActionState.Fly &&
                        player.CurrentFrameRef == new SpriteFrameRef(fly.Sheet, 0, 0), "站姿点播飞行要从蓄力起飞开始");
                    var motion = Field<MotionFeelEngine>(pet, "_motionFeel");
                    motion.Reset();
                    for (int i = 0; i < 100; i++)
                        Check(Math.Abs(motion.Update(16, PetBehaviorPhase.Fly, 0, 0, false).OffsetY) < .001,
                            "悬停不应叠加第二次正弦起伏");
                    var eyes = Field<SpriteTimelinePlayer>(pet, "_flightEyes");
                    eyes.Play(PetActionState.FlyBlink, true);
                    typeof(MainWindow).GetMethod("OnTick", flags)!.Invoke(pet, [pet, EventArgs.Empty]);
                    Check(((Image)pet.FindName("FlightEyes")).Source == null, "飞行时使用图集自带的眼睛");
                    brain.BeginDrag(400, 400);
                    typeof(MainWindow).GetMethod("OnTick", flags)!.Invoke(pet, [pet, EventArgs.Empty]);
                    Check(player.CurrentState == PetActionState.Fly && player.CurrentFrameRef.Sheet == fly.Sheet &&
                        !fly.Frames.Any(f => f.ToFrameRef(fly.Sheet) == player.CurrentFrameRef),
                        "鼠标接管时继续展翼");
                    player.Play(PetActionState.Fly, true);
                    foreach (var hover in fly.Frames)
                    {
                        render.Invoke(pet, [player.CurrentFrameRef]);
                        Check(sprite.Source is CroppedBitmap cell &&
                            cell.SourceRect == new Int32Rect(hover.Column * 384, hover.Row * 416, 384, 416),
                            "悬停必须命中新图集的实际格子，不能回退中性帧");
                        player.Advance(hover.DurationMs);
                    }
                    Check(player.CurrentFrameIndex == 0, "整圈悬停后回到循环入口");
                    player.Play(PetActionState.Idle);
                    var pickup = new AutonomousPetBrain(400, 400, 192, 208, new Random(116));
                    brainField.SetValue(pet, pickup);
                    pickup.BeginDrag(400, 400);
                    typeof(MainWindow).GetMethod("OnTick", flags)!.Invoke(pet, [pet, EventArgs.Empty]);
                    Check(player.CurrentFrameRef == new SpriteFrameRef(fly.Sheet, 0, 0),
                        "从站姿托起时应先展开翅膀");
                    player.Play(PetActionState.Idle);
                }
            }
        }
        finally
        {
            move.Invoke(pet, [origin.X, origin.Y]);
            brainField.SetValue(pet, saved);
        }
        Console.WriteLine($"独立透明窗口三种步态，实际屏幕坐标最大误差 {worst:F2}px，缩放 {VisualTreeHelper.GetDpi(pet).DpiScaleX:P0}");
        Check(worst <= 1.5, "透明窗口应跟随步态移动");
        var sample = new DrawingVisual();
        using (var dc = sample.RenderOpen())
        {
            for (int row = 0; row < 3; row++)
            for (int i = 0; i < 12; i++)
            {
                var clip = clips[row];
                int index = i < 6 ? i : clip.Count - 12 + i;
                dc.DrawImage(clip[index], new Rect(i * 144, row * 156, 144, 156));
            }
        }
        var sheet = new RenderTargetBitmap(1728, 468, 96, 96, PixelFormats.Pbgra32);
        sheet.Render(sample);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(sheet));
        using (var file = File.Create(Path.Combine(AppContext.BaseDirectory, "walk-ends.png"))) png.Save(file);
        if (Environment.GetCommandLineArgs().Contains("--preview"))
            ExportPreview(clips, ["优雅慢走", "普通步态", "慵懒 · 二倍慢放"], clips[2].Count + 9, "walk.gif");
        if (Environment.GetCommandLineArgs().Contains("--motions"))
        {
            var stretch = Field<SpritesheetSlicer>(pet, "_slicer").StretchFrames
                ?? throw new InvalidOperationException("未载入伸懒腰图集");
            var frames = clips[1].Concat(clips[0]).ToList();
            var still = Enumerable.Range(0, frames.Count).Select(i =>
                stretch[(int)Math.Round(Math.Clamp((i - 17) * 50 / 3650.0, 0, 1) * 99)]).ToList();
            ExportPreview([still, frames], ["伸个懒腰", "向右走 · 停步 · 向左走"],
                frames.Count + 8, "motions.gif", offsets[1].Concat(offsets[0]).ToArray());
        }
    }

    // 固定镜头单独检查翼角和接触时的弹簧响应，不模拟桌面的飞行路线。
    private static void ExportFlight(MainWindow pet)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var player = Field<SpriteTimelinePlayer>(pet, "_player");
        var launch = typeof(SpriteTimelinePlayer).GetMethod("OpenWings", flags)!;
        var render = typeof(MainWindow).GetMethod("RenderFrame", flags)!;
        var sprite = (Image)pet.FindName("SpriteImage");
        var clips = new System.Collections.Generic.List<BitmapSource>[3];
        for (int c = 0; c < 3; c++)
        {
            int landingMs = c switch { 0 => 2350, 1 => 2970, _ => 800 };
            var feel = Field<MotionFeelEngine>(pet, "_motionFeel");
            feel.Reset();
            clips[c] = new();
            player.Play(PetActionState.Idle, true);
            for (int ms = 0; ms <= 4100; ms += 10)
            {
                player.Advance(10);
                if (ms == 50)
                {
                    player.Play(PetActionState.Fly);
                    launch.Invoke(player, null);
                }
                if (c == 1 && ms == 1650) player.Play(PetActionState.Land);
                if (c == 1 && ms == 2060) player.Play(PetActionState.Fly);
                if (ms == landingMs) player.Play(PetActionState.Land);
                var phase = player.CurrentState switch
                {
                    PetActionState.Fly => c == 1 ? PetBehaviorPhase.Dragged : PetBehaviorPhase.Fly,
                    PetActionState.Land => PetBehaviorPhase.Emote,
                    _ => PetBehaviorPhase.Idle
                };
                var motion = feel.Update(10, phase, 0, 0, ms == landingMs);
                if (ms % 50 != 0) continue;
                render.Invoke(pet, [player.CurrentFrameRef]);
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    dc.PushTransform(new TranslateTransform(0, motion.OffsetY * 416 / 230));
                    dc.PushTransform(new ScaleTransform(motion.ScaleX, motion.ScaleY, 192, 401));
                    dc.DrawImage(sprite.Source, new Rect(0, 0, 384, 416));
                    dc.Pop();
                    dc.Pop();
                }
                var frame = new RenderTargetBitmap(384, 416, 96, 96, PixelFormats.Pbgra32);
                frame.Render(visual);
                clips[c].Add(frame);
            }
            Check(player.CurrentState == PetActionState.Idle, "收翅后应回到站姿");
        }
        ExportPreview(clips, ["自主起飞", "落地再托起", "短途飞行"], clips[0].Count + 8, "flight.gif");
    }

    // 单独离屏检查睡眠，不创建主窗口、托盘或设置存储。
    private static void CheckSleep(string folder, CharacterManifest model)
    {
        var main = Path.Combine(folder, model.Spritesheet);
        if (!File.Exists(main))
        {
            Console.WriteLine($"[跳过] --sleep 缺少主图集 {main}，未渲染或导出预览。");
            return;
        }

        // 与主窗使用同一个切片器。按实际加载结果检查，避免把中性帧回退误判成渲染成功。
        var slicer = new SpritesheetSlicer(main, model);
        var available = slicer.AvailableAnimations;
        var required = new[] { PetActionState.CurlUp, PetActionState.Sleep, PetActionState.Wake };
        var missing = required.Where(s => !available.Contains(s)).ToArray();
        foreach (var state in missing)
        {
            var anim = model.Animations[state];
            Check(!File.Exists(Path.Combine(folder, anim.Sheet!)), $"图集存在但切片失败 {anim.Sheet}");
            Check(slicer.GetFrame(anim.Frames[0].ToFrameRef(anim.Sheet)) == slicer.GetFrame(model.NeutralFrame.ToFrameRef(null)),
                $"缺少 {state} 时应回退到中性帧");
        }
        if (missing.Length > 0)
        {
            Console.WriteLine($"[跳过] --sleep 缺少 {string.Join(", ", missing)}，已验证中性帧回退，未导出预览。");
            return;
        }

        var pixels = new uint[model.CellWidth * model.CellHeight];
        void ReadPixels(BitmapSource bitmap, uint[] buffer) =>
            new FormatConvertedBitmap(bitmap, PixelFormats.Pbgra32, null, 0)
                .CopyPixels(buffer, model.CellWidth * 4, 0);
        uint[] Pose(PetActionState state, Index index)
        {
            var anim = model.Animations[state];
            var buffer = new uint[pixels.Length];
            ReadPixels(slicer.GetFrame(anim.Frames[index].ToFrameRef(anim.Sheet)), buffer);
            Check(slicer.AvailableAnimations.Contains(state), $"睡眠动作 {state} 解码失败");
            return buffer;
        }
        Check(Pose(PetActionState.CurlUp, 0).SequenceEqual(Pose(PetActionState.Idle, 0)), "蜷尾首格应与站姿一致");
        var sleeping = Pose(PetActionState.Sleep, 0);
        Check(Pose(PetActionState.CurlUp, ^1).SequenceEqual(sleeping), "蜷尾末格应与熟睡首格一致");
        Check(Pose(PetActionState.Wake, 0).SequenceEqual(sleeping), "完整叫醒应从熟睡姿势开始");

        const byte delayCs = 2; // 20ms 取样，保留倒放每一格。
        var world = new WorldSnapshot([], []);
        var clips = new List<BitmapSource>[3];
        var checkedFrames = new HashSet<SpriteFrameRef>();
        for (int c = 0; c < clips.Length; c++)
        {
            clips[c] = new();
            var brain = new AutonomousPetBrain(100, 100, 192, 208, new Random(42));
            brain.SetParkingMode(ParkingMode.StandInPlace, world, true);
            var player = new SpriteTimelinePlayer(model);
            var completed = new List<PetActionState>();
            player.OneShotCompleted += state => { completed.Add(state); brain.NotifyOneShotCompleted(); };
            void Step(int dt)
            {
                var step = brain.Step(dt, world, CompanionMode.Quiet, true, false, slicer.AvailableAnimations);
                if (step.RequestedAnimation is { } action) player.Play(action, step.RestartAnimation);
            }
            Step(1);
            brain.EnterSleep();
            Step(1);
            // 以蜷尾首格为零时刻。第一栏保留哈欠收尾，第三栏从熟睡开始展示。
            int yawnMs = available.Contains(PetActionState.Yawn) ? 2500 : 0;
            int start = c switch { 0 => -Math.Min(500, yawnMs), 2 => 3840, _ => 0 };
            int? wakeAt = c switch { 1 => 1940, 2 => 4840, _ => null }; // 第 48 格已显示 20ms 再叫醒。
            for (int ms = -yawnMs; ms < start + 5400; ms += 10)
            {
                if (ms == 0) Check(player.CurrentState == PetActionState.CurlUp, "进入蜷尾");
                if (ms == 3840 && c != 1) Check(player.CurrentState == PetActionState.Sleep, "蜷尾接熟睡");
                if (ms == wakeAt)
                {
                    var pose = player.CurrentFrameRef;
                    brain.WakeUp();
                    Step(1);
                    Check(player.CurrentState == PetActionState.Wake, "响应叫醒");
                    Check(c == 1 ? player.CurrentFrameRef == pose : player.CurrentFrameIndex == 0,
                        "中途叫醒保持原姿，熟睡叫醒从头播放");
                }
                var frame = player.CurrentFrameRef;
                var bitmap = slicer.GetFrame(frame);
                Check(slicer.AvailableAnimations.SetEquals(available), "睡眠检查时不允许用中性帧代替解码失败的动作");
                if (checkedFrames.Add(frame))
                {
                    ReadPixels(bitmap, pixels);
                    Check(pixels.Any(p => p >= 0x01000000), $"睡眠动画空帧 {frame}");
                }
                if (ms >= start && ms % (delayCs * 10) == 0) clips[c].Add(bitmap);
                player.Advance(10);
                Step(10);
            }
            if (c == 0) Check(player.CurrentState == PetActionState.Sleep, "持续熟睡");
            else Check(completed.Count >= 1 && completed[^1] == PetActionState.Wake &&
                player.CurrentState == PetActionState.Idle, "倒放蜷尾起身后直接恢复待机");
        }
        ExportPreview(clips, ["蜷尾入睡", "蜷尾中叫醒", "熟睡后叫醒"], clips[0].Count + 8, "sleep.gif", delayCs: delayCs);
        Console.WriteLine($"睡眠离屏检查通过，已验证 {checkedFrames.Count} 格，预览位于 {Path.Combine(AppContext.BaseDirectory, "sleep.gif")}");
    }

    // 在项目根运行。只操作独立实例和测试输出目录，不读取用户偏好。
    [STAThread]
    private static void Main()
    {
        var model = CharacterManifest.LoadFromFile("characters/gpt-dragon/character.json");
        // 独立工作树只带清单时，可从本机角色目录只读取图。输出仍写到检查程序目录。
        var folder = Path.GetFullPath(Environment.GetEnvironmentVariable("ANIMADESK_CHECK_ASSETS") ?? "characters/gpt-dragon");
        if (Environment.GetCommandLineArgs().Contains("--cache"))
        {
            try { CheckSheetCache(folder, model); }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                Environment.ExitCode = 1;
            }
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--sleep"))
        {
            CheckSleep(folder, model);
            return;
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var invisible = new Style(typeof(Window));
        invisible.Setters.Add(new Setter(UIElement.OpacityProperty, 0d));
        invisible.Setters.Add(new Setter(Window.ShowActivatedProperty, false));
        invisible.Setters.Add(new Setter(Window.ShowInTaskbarProperty, false));
        var store = new SettingsStore(Path.Combine(AppContext.BaseDirectory, "check-settings.json"));
        var cfg = new PetSettings { ClickThroughEnabled = true, LastLeft = 365, LastTop = 125 };
        var pet = new MainWindow(model, Path.Combine(folder, model.Spritesheet), cfg, store)
            { Opacity = 0, ShowActivated = false };
        try
        {
            var slicer = Field<SpritesheetSlicer>(pet, "_slicer");
            ReportMemory("主窗构造后", slicer.CachedSheetCount);
            Check(slicer.LoadAttempts == 0, "主窗构造时不应解码行走或其他外挂图集");
            pet.Show();
            Flush();
            var brain = Field<AutonomousPetBrain>(pet, "_brain");
            Check(AnimaDesk.App.Native.Win32WindowHelper.InputIdleMs() is >= 0, "会话空闲时长可读取");
            Console.WriteLine("关注：本机会话空闲时长读取通过");
            var dailyMenu = Field<ContextMenu>(pet, "_contextMenu").Items.OfType<MenuItem>()
                .Single(i => i.Header.ToString() == "互动小动作").Items.OfType<MenuItem>()
                .Single(i => i.Header.ToString() == "日常小动作");
            var actionItems = Field<ContextMenu>(pet, "_contextMenu").Items.OfType<MenuItem>()
                .Single(i => i.Header.ToString() == "互动小动作").Items.OfType<MenuItem>().ToList();
            Check(dailyMenu.Items.Count >= 11, "日常小动作均可点播（歪头已移到主菜单）");
            Check(actionItems.Any(i => i.Header.ToString() == "开心跳一下") &&
                actionItems.Any(i => i.Header.ToString() == "歪头看你"), "开心跳一下与歪头看你保留在互动小动作菜单");
            brain.BeginDrag(400, 400);
            brain.SetParkingMode(ParkingMode.StandInPlace, new WorldSnapshot([], []), true);
            brain.EndDrag(new WorldSnapshot([], []), true);
            var originalMode = cfg.Parking;
            cfg.Parking = ParkingMode.StandInPlace;
            CheckDaily(pet, model, brain, dailyMenu);
            uint[] PlayChinPose(string label, PetActionState expected)
            {
                var item = actionItems.SingleOrDefault(i => i.Header.ToString() == label);
                Check(item != null, $"互动小动作菜单缺少{label}");
                item!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Invoke("OnTick", pet, EventArgs.Empty);
                var timeline = Field<SpriteTimelinePlayer>(pet, "_player");
                Check(timeline.CurrentState == expected, $"{label}点播动作错误");
                var anim = model.Animations[expected];
                var mid = slicer.GetFrame(anim.Frames[52].ToFrameRef(anim.Sheet));
                Check(slicer.AvailableAnimations.Contains(expected), $"{label}解码失败");
                var buffer = new uint[model.CellWidth * model.CellHeight];
                new FormatConvertedBitmap(mid, PixelFormats.Pbgra32, null, 0).CopyPixels(buffer, model.CellWidth * 4, 0);
                return buffer;
            }
            var daydream = PlayChinPose("托腮发呆", PetActionState.Daydream);
            var think = PlayChinPose("认真思考", PetActionState.Think);
            Check(!daydream.SequenceEqual(think), "两个菜单项不能播放相同姿势");
            Console.WriteLine("托腮发呆与认真思考独立点播，图集画面不同");
            Invoke("PlayInteraction", PetActionState.SitDangle);
            Invoke("OnTick", pet, EventArgs.Empty);
            var extraEyes = Field<SpriteTimelinePlayer>(pet, "_flightEyes");
            extraEyes.Play(PetActionState.FlyBlink);
            extraEyes.Advance(60);
            Invoke("OnTick", pet, EventArgs.Empty);
            Check(brain.Phase == PetBehaviorPhase.Sit &&
                ((Image)pet.FindName("SpriteImage")).Source is WriteableBitmap, "晃腿开始时正在屈膝");
            Check(((Image)pet.FindName("FlightEyes")).Source == null, "头部下沉时固定眨眼层不能盖在眉毛上");
            var emptyWorld = new WorldSnapshot([], []);
            var available = model.Animations.Keys.ToHashSet();
            for (int i = 0; i < 4; i++)
                brain.Step(100, emptyWorld, CompanionMode.Quiet, true, false, available);
            extraEyes.Play(PetActionState.FlyBlink, true);
            Invoke("OnTick", pet, EventArgs.Empty);
            Check(((Image)pet.FindName("FlightEyes")).Source != null, "坐稳后应恢复眨眼");
            brain.BeginDrag(400, 400);
            brain.EndDrag(new WorldSnapshot([], []), true);
            cfg.Parking = originalMode;
            brain.SetParkingMode(originalMode, new WorldSnapshot([], []), true);
            var player = Field<SpriteTimelinePlayer>(pet, "_player");
            const BindingFlags nonPublic = BindingFlags.NonPublic | BindingFlags.Instance;
            void Invoke(string method, params object[] args) => typeof(MainWindow).GetMethod(method, nonPublic)!.Invoke(pet, args);
            // 在隔离窗口走实际点击入口，用当前呈现的动作核对重复点击和安抚。
            var poseProperty = typeof(AutonomousPetBrain).GetProperty("DailyPose", nonPublic)!;
            string? ClickPet(bool head = false, bool allow = true)
            {
                typeof(MainWindow).GetField("_pointerDownOnHead", nonPublic)!.SetValue(pet, head);
                Invoke("EndPointerInteraction", allow);
                for (int i = 0; i < 6; i++)
                    brain.Step(50, emptyWorld, CompanionMode.Quiet, false, false, available);
                var pose = poseProperty.GetValue(brain);
                return pose?.GetType().GetProperty("Kind")!.GetValue(pose)?.ToString();
            }
            brain.SetParkingMode(ParkingMode.StandInPlace, emptyWorld, false);
            for (int i = 0; i < 12; i++)
                brain.Step(100, emptyWorld, CompanionMode.Quiet, false, false, available);
            ClickPet(allow: false);
            for (int i = 0; i < 3; i++)
                Check(ClickPet() is "HeadTilt" or "WingFlick", "前三次歪头或抖翼，取消点击不能算作戳身");
            Check(ClickPet() == "Droop", "第 4 次戳身应垂翅");
            Check(ClickPet(head: true) == "SlowBlink", "摸头安抚后温和回应");
            brain.SetParkingMode(originalMode, emptyWorld, true);
            Console.WriteLine("情绪：隔离窗口取消点击、连续戳身和摸头安抚通过");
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
            CheckSeat(pet, model, poses);
            var sheet = new DrawingVisual();
            Invoke("RenderFrame", new SpriteFrameRef(null, 0, 0));
            var front = (BitmapSource)((Image)pet.FindName("SpriteImage")).Source;
            CheckLayers(poses, front);
            var firstPose = new uint[384 * 416];
            var startTurn = new uint[firstPose.Length];
            new FormatConvertedBitmap(front, PixelFormats.Pbgra32, null, 0).CopyPixels(firstPose, 384 * 4, 0);
            var fold = model.Animations[PetActionState.Land];
            foreach (var edge in new[] { new SpriteFrameRef(model.Animations[PetActionState.Fly].Sheet, 0, 0),
                fold.Frames[^1].ToFrameRef(fold.Sheet) })
            {
                Invoke("RenderFrame", edge);
                var endpoint = (BitmapSource)((Image)pet.FindName("SpriteImage")).Source;
                new FormatConvertedBitmap(endpoint, PixelFormats.Pbgra32, null, 0).CopyPixels(startTurn, 384 * 4, 0);
                Check(startTurn.SequenceEqual(firstPose), "起飞和落地端点必须与原画站姿一致");
            }
            var turns = poses.GetType().GetMethod("Turn", nonPublic)!;
            var strides = poses.GetType().GetMethod("Stride", nonPublic)!;
            BitmapSource Cell(int row, int column)
            {
                Invoke("RenderFrame", new SpriteFrameRef(null, row, column));
                return (BitmapSource)((Image)pet.FindName("SpriteImage")).Source;
            }
            if (TryGesturePreview(poses, front, Cell(0, 1), Cell(0, 2))) return;
            CheckWingMotion(poses, front, Cell(0, 1), Cell(0, 2));
            CheckTailMotion(poses, front, Cell(0, 1), Cell(0, 2));
            CheckExpression(poses, front, Cell(0, 1), Cell(0, 2));
            CheckDetails(poses, front, Cell(0, 1), Cell(0, 2));
            var drawTime = System.Diagnostics.Stopwatch.StartNew();
            using (var dc = sheet.RenderOpen())
            {
                int row = 0;
                foreach (int dir in new[] { 1, -1 })
                {
                    var glance = Cell(dir == 1 ? 9 : 10, 4);
                    var steps = Enumerable.Range(0, 8).Select(col => Cell(dir == 1 ? 1 : 2, col)).ToArray();
                    BitmapSource Turn(int col, double phase, double t) =>
                        (BitmapSource)turns.Invoke(poses, [front, glance, steps[col], dir, col, phase, t])!;
                    foreach (var col in new[] { 2, 6 })
                    {
                        int peak = 0;
                        int veil = 0;
                        var previous = ReadLayer(Turn(col, .5, 0));
                        for (int sample = 1; sample <= 80; sample++)
                        {
                            var current = ReadLayer(Turn(col, .5, sample / 80.0));
                            int jumps = 0;
                            for (int p = 0; p < current.Length; p++)
                                if (Math.Abs((int)(current[p] >> 24) - (int)(previous[p] >> 24)) > 150) jumps++;
                            peak = Math.Max(peak, jumps);
                            int overlap = current.Count(p => p >> 24 is >= 44 and <= 211);
                            veil = Math.Max(veil, overlap);
                            previous = current;
                        }
                        Console.WriteLine($"转身轮廓峰值 {dir}/{col} 为 {peak} 像素，半透明峰值 {veil}");
                        Check(veil < 5400, "头发、裙摆和双鞋不能整片重影");
                        Check(peak < 3800, "不能整张切换侧身轮廓");
                    }
                    for (int i = 0; i <= 10; i++)
                    {
                        var result = Turn(1, .35, i / 10.0);
                        Check(result.PixelWidth == 384 && result.PixelHeight == 416, "走姿保持原画分辨率");
                        if (i == 0)
                        {
                            new FormatConvertedBitmap(result, PixelFormats.Pbgra32, null, 0).CopyPixels(startTurn, 384 * 4, 0);
                            Check(startTurn.SequenceEqual(firstPose), "转身零进度应与站姿完全一致，不能直接切成侧脸");
                        }
                        dc.DrawImage(result.Clone(), new Rect(i * 144, row * 156, 144, 156));
                    }
                    for (int col = 0; col < 8; col++)
                    {
                        var result = (BitmapSource)strides.Invoke(poses, [steps[col], dir, col, .35])!;
                        var saved = result.Clone();
                        var end = Turn(col, .35, 1);
                        new FormatConvertedBitmap(saved, PixelFormats.Pbgra32, null, 0).CopyPixels(startTurn, 384 * 4, 0);
                        var endPixels = new uint[firstPose.Length];
                        new FormatConvertedBitmap(end, PixelFormats.Pbgra32, null, 0).CopyPixels(endPixels, 384 * 4, 0);
                        Check(startTurn.SequenceEqual(endPixels), $"转身末端与步态不一致 {dir}/{col}");
                        dc.DrawImage(saved, new Rect(col * 144, (row + 2) * 156, 144, 156));
                    }
                    row++;
                }
            }
            Console.WriteLine($"双向转身、迈步和连续轮廓采样，含快照和端点检查耗时 {drawTime.ElapsedMilliseconds} ms");
            var walk = new RenderTargetBitmap(1584, 624, 96, 96, PixelFormats.Pbgra32);
            walk.Render(sheet);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(walk));
            using (var file = File.Create(Path.Combine(AppContext.BaseDirectory, "walk.png"))) png.Save(file);
            var flight = new DrawingVisual();
            using (var canvas = flight.RenderOpen())
            {
                var hover = model.Animations[PetActionState.Fly];
                for (int i = 0; i < 21; i++)
                {
                    var frame = i < 18 ? fold.Frames[i * (fold.Frames.Count - 1) / 17].ToFrameRef(fold.Sheet)
                        : i < 20 ? hover.Frames[(i - 18) * 4].ToFrameRef(hover.Sheet) : new SpriteFrameRef(null, 0, 0);
                    Invoke("RenderFrame", frame);
                    canvas.DrawImage(((Image)pet.FindName("SpriteImage")).Source.Clone(),
                        new Rect(i % 7 * 160, i / 7 * 174, 160, 174));
                }
            }
            var landing = new RenderTargetBitmap(1120, 522, 96, 96, PixelFormats.Pbgra32);
            landing.Render(flight);
            var landingPng = new PngBitmapEncoder();
            landingPng.Frames.Add(BitmapFrame.Create(landing));
            using (var file = File.Create(Path.Combine(AppContext.BaseDirectory, "landing.png"))) landingPng.Save(file);
            CheckWalkPlayback(pet, model);
            if (Environment.GetCommandLineArgs().Any(arg => arg is "--preview" or "--flight")) ExportFlight(pet);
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
            Check(panel.FindName("AttentionNormal") is RadioButton { IsChecked: true }, "主动关注默认适中");
            string? AttentionSaved()
            {
                using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(store.FilePath));
                return json.RootElement.GetProperty("Attention").GetString();
            }
            Click("AttentionRare");
            Check(AttentionSaved() == "Occasional", "偶尔应即时保存");
            var originalFrequency = store.Load().Frequency;
            Click("AttentionOften");
            Check(AttentionSaved() == "Frequent" && store.Load().Frequency == originalFrequency, "关注与活动独立");
            Check(panel.FindName("NightSleep") is CheckBox { IsChecked: true }, "行为偏好缺少默认开启的夜间作息");
            bool NightSleepSaved()
            {
                using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(store.FilePath));
                return json.RootElement.GetProperty("NightSleepEnabled").GetBoolean();
            }
            Click("NightSleep");
            Check(!NightSleepSaved(), "关闭夜间作息应即时保存");
            panel.Close();
            open.PerformClick();
            Flush();
            panel = app.Windows.OfType<Window>().Single(w => w != pet);
            Check(!Find<CheckBox>("NightSleep").IsChecked.GetValueOrDefault(), "重开保留夜间偏好");
            Check(Find<RadioButton>("AttentionOften").IsChecked == true, "重开保留主动关注");
            var parking = context.Items.OfType<MenuItem>().Single(i => i.Header.ToString() == "停放模式");
            var near = parking.Items.OfType<MenuItem>().SingleOrDefault(i => i.Header.ToString() == "附近活动");
            Check(near != null, "附近活动缺少右键入口");
            near!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var trayParking = trayMenu.Items.OfType<Forms.ToolStripMenuItem>().Single(i => i.Text == "停放模式");
            var trayNear = trayParking.DropDownItems.OfType<Forms.ToolStripMenuItem>().Single(i => i.Text == "附近活动");
            Check(Find<RadioButton>("Nearby").IsChecked == true && trayNear.Checked && near.IsChecked,
                "附近活动三处入口同步");
            Check(store.Load().ActiveFlightPreference && !cfg.AllowStandingFlight, "附近活动默认可飞，不改变原地偏好");
            var home = brain.Body;
            var savedHome = store.Load();
            Invoke("FlyElsewhere");
            var localWorld = Field<WorldSnapshot>(pet, "_lastWorld");
            for (int i = 0; i < 80; i++)
            {
                var step = brain.Step(50, localWorld, CompanionMode.Quiet, true, false, slicer.AvailableAnimations);
                Invoke("MoveIfNeeded", step.Left, step.Top);
            }
            Check(Math.Abs(brain.Body.Top - home.Top) > 20, "附近活动手动换高度");
            Invoke("SavePosition");
            var savedAway = store.Load();
            Check(savedAway.LastLeft == savedHome.LastLeft && savedAway.LastTop == savedHome.LastTop,
                "外出时保存不能覆盖常驻点");
            Check(Find<CheckBox>("Perch").IsChecked == false && !Find<CheckBox>("Perch").IsEnabled &&
                store.Load().WindowPerchEnabled, "附近活动临时停用窗沿，不覆盖原开关");
            Preview(panel, "nearby");
            Click("Flight");
            Check(!store.Load().ActiveFlightPreference && cfg.AllowRandomFlight, "附近活动的飞行单独保存");
            Click("Hover");
            Check(!trayNear.Checked && !near.IsChecked && store.Load().ActiveFlightPreference, "切回自由悬停");
            trayNear.PerformClick();
            Check(near.IsChecked && Find<CheckBox>("Flight").IsChecked == false, "托盘切回附近活动保留禁飞偏好");
            Click("Stand");
            Click("Nearby");
            Check(trayNear.Checked && near.IsChecked && !store.Load().ActiveFlightPreference, "面板切回附近活动");
            Click("ResetPage");
            Click("Nearby");
            Check(NightSleepSaved() && Find<CheckBox>("NightSleep").IsChecked == true, "恢复行为默认值也恢复夜间作息");
            Check(AttentionSaved() == "Moderate" && Find<RadioButton>("AttentionNormal").IsChecked == true, "重置主动关注");
            Console.WriteLine("三档主动关注、独立保存、重开与重置通过");
            Console.WriteLine("夜间作息开关、重开面板和恢复默认通过");
            Check(store.Load().ActiveFlightPreference && Find<CheckBox>("Flight").IsChecked == true, "重置恢复附近飞行");
            Console.WriteLine("附近活动三入口、独立飞行偏好、暂停停靠、外出保存和重新启动回家通过");
            Click("Hover");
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
            Check(!Find<RadioButton>("AttentionOften").IsEnabled, "安静陪伴暂停主动关注");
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
            // 仅在隔离窗口中推进实际图集，验证最容易重复学习的低净空窗沿。
            var edgeWorld = new WorldSnapshot([new ScreenRect(0, 0, 1200, 960)],
                [new PerchSurface(17, SurfaceKind.WindowTop, 150, 850, 180)]);
            brain.BeginDrag(404, 17);
            brain.SyncBodyGeometry(404, 17, 192, 208, edgeWorld, true);
            brain.SetParkingMode(ParkingMode.StandInPlace, edgeWorld, true);
            brain.EndDrag(edgeWorld, true);
            brain.SetFrequency(ActivityFrequency.VeryEnergetic);
            void TickSeat()
            {
                player.Advance(50);
                var step = brain.Step(50, edgeWorld, CompanionMode.Lively, true, false, available);
                if (step.RequestedAnimation is { } action) player.Play(action, step.RestartAnimation);
                Invoke("RenderFrame", player.CurrentFrameRef);
                Check(step.PerchedSurfaceId == 17 && ((Image)pet.FindName("SpriteImage")).Source is BitmapSource,
                    "休息时应保留窗沿和可见角色");
            }
            TickSeat();
            Invoke("PlayInteraction", PetActionState.ReadBook);
            for (int i = 0; i < 310; i++) TickSeat();
            for (int i = 0; i < 380; i++)
            {
                TickSeat();
                Check(player.CurrentState == PetActionState.SitDangle, "读完书应保留空手坐姿");
            }
            Invoke("PlayInteraction", PetActionState.Coding);
            TickSeat();
            Check(player.CurrentState == PetActionState.Coding, "休息时仍可点播编程");
            Console.WriteLine("低净空窗沿阅读、空手坐姿休息、点播编程通过");
            // 隐藏时 OnTick 暂停。模拟睡了半小时，再用托盘叫醒，保护时间要从点击算起。
            var clock = typeof(AutonomousPetBrain).GetMethod("UpdateClock", nonPublic)!;
            var night = new DateTime(2027, 1, 1, 3, 0, 0);
            long now = Environment.TickCount64;
            clock.Invoke(brain, [cfg, night, now - 1_920_000]);
            brain.BeginDrag(500, 350);
            brain.EndDrag(edgeWorld, false);
            void RunNight()
            {
                for (int i = 0; i < 900; i++)
                {
                    player.Advance(50);
                    var step = brain.Step(50, edgeWorld, CompanionMode.Quiet, false, false, available);
                    if (step.RequestedAnimation is { } action) player.Play(action, step.RestartAnimation);
                }
            }
            clock.Invoke(brain, [cfg, night.AddMinutes(2), now - 1_800_000]);
            RunNight();
            Check(!pet.IsVisible && player.CurrentState == PetActionState.Sleep, "隔离窗口进入夜间睡眠");
            Invoke("SyncMenus");
            trayMenu.Items.OfType<Forms.ToolStripMenuItem>().Single(i => i.Text == "叫醒她").PerformClick();
            clock.Invoke(brain, [cfg, night.AddMinutes(32), now + 1000]);
            RunNight();
            Check(brain.Phase != PetBehaviorPhase.Sleep, "隐藏很久后从托盘叫醒仍应继续陪伴");
            Console.WriteLine("夜间自动入睡和隐藏后托盘叫醒通过");
            // 关闭主窗会结束整个 WPF 应用，重新打开常驻点的检查放在最后。
            var reopened = new MainWindow(model, Path.Combine(folder, model.Spritesheet), savedAway, store)
                { Opacity = 0, ShowActivated = false };
            try
            {
                reopened.Show();
                Flush();
                var restored = Field<AutonomousPetBrain>(reopened, "_brain").Body;
                Check(Math.Abs(restored.Left - home.Left) < 2 && Math.Abs(restored.Top - home.Top) < 2,
                    "重启回到原常驻点");
            }
            finally
            {
                reopened.CleanupBeforeExit();
                reopened.Close();
            }
            Console.WriteLine("设置中心独立窗口、菜单同步、输入校验、行为偏好、穿透恢复、分页重置通过");
        }
        finally
        {
            pet.CleanupBeforeExit();
            pet.Close();
        }
    }
}
