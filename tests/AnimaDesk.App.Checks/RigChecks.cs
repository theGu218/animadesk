using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static partial class Program
{
    private const int Width = 384, Height = 416;

    private static uint[] ReadLayer(BitmapSource image)
    {
        var data = new uint[Width * Height];
        new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0).CopyPixels(data, Width * 4, 0);
        return data;
    }

    private static BitmapSource LayerImage(uint[] pixels) =>
        BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Pbgra32, null, pixels, Width * 4);

    private delegate BitmapSource GestureFrame(double seconds, double weight = 1);

    private static GestureFrame Gesture(object poses, BitmapSource front, BitmapSource half, BitmapSource closed, string kind)
    {
        var daily = poses.GetType().GetMethod("Daily", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var poseType = daily.GetParameters()[3].ParameterType;
        var gesture = Enum.Parse(poseType.GetProperty("Kind")!.PropertyType, kind);
        return (seconds, weight) =>
        {
            var pose = Activator.CreateInstance(poseType, gesture, seconds, weight);
            return (BitmapSource)daily.Invoke(poses, [front, half, closed, pose])!;
        };
    }

    private static void CheckDetails(object poses, BitmapSource front, BitmapSource half, BitmapSource closed)
    {
        var source = ReadLayer(front);
        var dress = Field<uint[]>(poses, "_dress");
        var sleeve = Field<uint[]>(poses, "_leftSleeve");
        int stripes = 0;
        for (int y = 260; y < 306; y++)
        {
            int streak = 0;
            for (int x = 108; x < 164; x++)
            {
                int i = y * Width + x;
                if (sleeve[i] == 0) { streak = 0; continue; }
                int l = (int)(dress[i - 1] & 255), c = (int)(dress[i] & 255), r = (int)(dress[i + 1] & 255);
                streak = Math.Abs(l + r - 2 * c) <= 1 ? streak + 1 : 0;
                if (streak >= 22) { stripes++; break; }
            }
        }
        Check(stripes < 6, $"袖子后方出现 {stripes} 行横向拉丝");
        foreach (var (name, end, peak) in new[] {
            ("SlowBlink", 1.6, .62), ("HeadTilt", 2.35, 1), ("ShyGlance", 2.1, .72),
            ("TailSway", 2.4, .62), ("WingFlick", 1.45, .33),
            ("WeightShift", 2.95, 1), ("CuffTidy", 3.25, 1.3),
            ("BodyStretch", 3.65, 1.6), ("EyeRub", 3.25, 1.4), ("HappyHop", 1.25, .30),
            ("Greet", 2.25, .8), ("Droop", 2.95, 1), ("Notice", 2.05, 1),
            ("Think", 3.4, 1.2), ("Review", 4.7, 1.0) })
        {
            var render = Gesture(poses, front, half, closed, name);
            foreach (var frame in new[] { render(0).Clone(), render(end).Clone(), render(peak, 0).Clone() })
                Check(source.SequenceEqual(ReadLayer(frame)), $"{name} 关节复位");
            var pose = ReadLayer(render(peak));
            var changes = Enumerable.Range(0, pose.Length).Where(i => pose[i] != source[i]).ToArray();
            Check(changes.Length > 250, $"{name} 应出现可见动作");
            if (name == "WingFlick") Check(changes.All(i => i % Width < 145), "单翼不能误带右翼");
            if (name == "TailSway") Check(changes.All(i => i / Width > 270), "尾巴轻摆时身体静止");
            if (name == "EyeRub")
            {
                int hand = Enumerable.Range(197, 25).Sum(y => Enumerable.Range(140, 31)
                    .Count(x => pose[y * Width + x] != source[y * Width + x]));
                Check(hand > 500, "手举到眼下");
            }
            if (name == "HeadTilt")
            {
                var follow = ReadLayer(render(1.93));
                int Area(int x, int y, int w, int h) => Enumerable.Range(y, h).Sum(row =>
                    Enumerable.Range(row * Width + x, w).Count(i => follow[i] != source[i]));
                Check(Area(150, 45, 62, 30) > 20 && Area(70, 205, 55, 73) > 20, "呆毛和侧发继续跟随");
                Check(Area(138, 180, 94, 25) == 0, "回弹不拉动眼睛");
            }
            if (name == "Think")
            {
                // 右手收到下巴正下方托住，左手横到身前腰间，两臂交叠在胸前。变化集中在下巴和胸口一带。
                var hold = ReadLayer(render(1.2));
                int Area(int x, int y, int w, int h) => Enumerable.Range(y, h).Sum(row =>
                    Enumerable.Range(row * Width + x, w).Count(i => hold[i] != source[i]));
                Check(Area(168, 192, 68, 56) > 300, "右手应托到下巴下方");
                Check(Area(140, 248, 84, 62) > 300, "左臂应横到身前托住");
            }
            if (name == "Review")
            {
                // 先看画面左侧、再转到右侧：两次停留时眼睛墨迹重心应分居原画两侧。
                static double EyeInk(uint[] frame)
                {
                    double total = 0, moment = 0;
                    for (int y = 176; y < 212; y++)
                    for (int x = 128; x < 240; x++)
                    {
                        double ink = Math.Max(0, 135 - (int)((frame[y * Width + x] >> 8) & 255));
                        total += ink;
                        moment += ink * x;
                    }
                    return moment / total;
                }
                double restEye = EyeInk(source), leftEye = EyeInk(ReadLayer(render(1.0))),
                    rightEye = EyeInk(ReadLayer(render(2.45)));
                Check(leftEye < restEye - 1.5 && rightEye > restEye + 1.5,
                    $"左右张望时眼睛重心应分居两侧 {restEye:F1}/{leftEye:F1}/{rightEye:F1}");
            }
        }
    }

    private static void CheckExpression(object poses, BitmapSource front, BitmapSource half, BitmapSource closed)
    {
        var render = Gesture(poses, front, half, closed, "TailPeek");
        var rest = ReadLayer(front);
        var early = ReadLayer(render(.22));
        var changed = Enumerable.Range(0, Width * 235).Where(i => early[i] != rest[i]).ToArray();
        Check(changed.Length > 100 && changed.All(i => i % Width is >= 128 and <= 239 && i / Width is >= 170 and <= 211),
            "眼神应早于转头且不带动头发");
        // 在脸部局部坐标检查两次闭眼，避免把转头的位移计入眼皮。
        var texture = Field<uint[]>(poses, "_texture");
        var lashes = new System.Collections.Generic.List<int>();
        for (int ms = 2080; ms <= 2680; ms += 10)
        {
            render(ms / 1000.0);
            lashes.Add(Enumerable.Range(176, 29).MinBy(y => texture[y * Width + 158] & 255));
        }
        int peaks = lashes.Zip(lashes.Skip(1)).Count(pair => pair.First < 196 && pair.Second >= 196);
        Check(peaks == 2 && lashes.Distinct().Count() >= 12, "连眨两次，睫毛连续移动");
        Console.WriteLine($"连眨 {peaks} 次，睫毛高度共 {lashes.Distinct().Count()} 档");
        var blink = poses.GetType().GetMethod("Blink", BindingFlags.Instance | BindingFlags.NonPublic)!;
        uint[] Idle(int index, double phase) =>
            ReadLayer((BitmapSource)blink.Invoke(poses, [front, half, closed, index, phase])!);
        Check(Idle(0, 0).SequenceEqual(rest) && Idle(2, 1).SequenceEqual(rest), "待机眨眼还原站姿");
        Check(Idle(0, 1).SequenceEqual(Idle(1, 0)) && Idle(1, 1).SequenceEqual(Idle(2, 0)), "眼皮跨格连续");
        Check(Idle(1, .4)[200 * Width + 158] == ReadLayer(closed)[200 * Width + 158], "闭合使用原画");
        if (!Environment.GetCommandLineArgs().Contains("--preview")) return;
        System.Collections.Generic.List<BitmapSource>[] clips = [new(), new(), new()];
        for (int i = 0; i <= 59; i++)
        {
            var full = render(i * .05).Clone();
            clips[0].Add(full);
            var face = new Int32Rect(119, 98, 144, 156);
            clips[1].Add(new CroppedBitmap(full, face));
            clips[2].Add(new CroppedBitmap(render(2.08 + i * .01).Clone(), face));
        }
        ExportPreview(clips, ["视线先行", "转头 · 原速", "连眨 · 五倍慢放"], 68, "rig-eyes.gif");
    }

    private static void CheckTailMotion(object poses, BitmapSource front, BitmapSource half, BitmapSource closed)
    {
        var render = Gesture(poses, front, half, closed, "TailPeek");
        var rest = ReadLayer(front);
        Check(ReadLayer(render(0)).SequenceEqual(rest), "瞄尾巴前还原原画");
        Check(ReadLayer(render(.75, 0)).SequenceEqual(rest), "动作取消后不残留尾巴变形");
        Check(ReadLayer(render(2.95)).SequenceEqual(rest), "尾巴收势后还原原画");
        // 鞋底以右、裙摆以下的第一处不透明轮廓是收在裙边的尾尖。
        static int TipX(uint[] frame)
        {
            for (int x = 228; x < 340; x++)
            for (int y = 374; y < 400; y++)
                if (frame[y * Width + x] >= 0x80000000) return x;
            throw new InvalidOperationException("尾尖丢失");
        }
        var early = ReadLayer(render(.12));
        var grid = Field<(double X, double Y)[,]>(poses, "_joints");
        Check(grid[328/8, 320/8].X < -.5, "尾尖静止时外侧已经起势");
        double min = 1, max = 1;
        for (int frame = 1; frame <= 59; frame++)
        {
            render(frame * .05);
            for (int y = 288/8; y < 392/8; y++)
            for (int x = 232/8; x < 336/8; x++)
            for (int v = 0; v <= 1; v++)
            for (int u = 0; u <= 1; u++)
            {
                var a = grid[y+v,x]; var b = grid[y+v,x+1];
                var c = grid[y,x+u]; var d = grid[y+1,x+u];
                double area = ((8+b.X-a.X)*(8+d.Y-c.Y)-(b.Y-a.Y)*(d.X-c.X))/64;
                min = Math.Min(min, area);
                max = Math.Max(max, area);
            }
        }
        Console.WriteLine($"尾部网格面积比 {min:F2}～{max:F2}");
        Check(min > .3 && max < 2.1, "鳞片不应反折或过度拉伸");
        var open = ReadLayer(render(.7));
        for (int y = 360; y <= 371; y++)
        for (int x = 254; x <= 276; x++)
            Check(open[y * Width + x] >= 0xc0000000, $"尾尖与裙边出现白缝 {x},{y}");
        int start = TipX(rest), travel = TipX(open) - start;
        Console.WriteLine($"尾尖起点 {start}，打开时移动 {travel} 像素");
        Check(Math.Abs(TipX(early) - start) <= 1, "起势时尾尖应稍晚于尾根");
        Check(travel >= 12, "尾尖应从裙边松开，不能只拉长外轮廓");
        var after = ReadLayer(render(2.82));
        var changed = Enumerable.Range(0, rest.Length).Where(i => after[i] != rest[i]).ToArray();
        Check(changed.Length > 10 && changed.All(i => i % Width is >= 224 and <= 304 && i / Width >= 344),
            "身体停稳后只有尾尖尚有余摆");
        if (!Environment.GetCommandLineArgs().Contains("--preview")) return;
        System.Collections.Generic.List<BitmapSource>[] clips = [new(), new(), new()];
        var detail = new Int32Rect(211, 255, 144, 156);
        for (int i = 0; i <= 118; i++)
        {
            var frame = render(i * .025).Clone();
            clips[2].Add(new CroppedBitmap(frame, detail));
            if (i % 2 != 0) continue;
            clips[0].Add(frame);
            clips[1].Add(new CroppedBitmap(frame, detail));
        }
        ExportPreview(clips, ["偷偷瞄尾巴", "局部 · 原速", "局部 · 二倍慢放"], 128, "rig-tail.gif");
    }

    private static void CheckWingMotion(object poses, BitmapSource front, BitmapSource half, BitmapSource closed)
    {
        var Render = Gesture(poses, front, half, closed, "WingStretch");
        var rest = ReadLayer(front);
        Check(ReadLayer(Render(0)).SequenceEqual(rest), "展开前还原站姿");
        Check(ReadLayer(Render(.76, 0)).SequenceEqual(rest), "动作取消后不残留翼尖摆动");
        Check(ReadLayer(Render(2.62)).SequenceEqual(rest), "收拢后还原站姿");
        var peak = ReadLayer(Render(.76));
        int exposedLeft = 0, exposedRight = 0;
        for (int y = 216; y < 264; y++)
        for (int x = 0; x < 70; x++)
        {
            if (peak[y * Width + x] >= 0x80000000) exposedLeft++;
            if (peak[y * Width + Width - 1 - x] >= 0x80000000) exposedRight++;
        }
        Console.WriteLine($"最高点头发外侧翼膜面积 {exposedLeft}/{exposedRight}");
        Check(Math.Min(exposedLeft, exposedRight) * 2 >= Math.Max(exposedLeft, exposedRight) &&
            Math.Min(exposedLeft, exposedRight) > 110, "展翅时两侧翼膜应露出，不能有一侧缩进头发");
        var follow = ReadLayer(Render(2.54));
        int left = 0, right = 0;
        for (int i = 0; i < rest.Length; i++)
        {
            if (follow[i] == rest[i]) continue;
            int x = i % Width, y = i / Width;
            if (y is < 205 or > 302 || x is > 98 and < 291)
                throw new InvalidOperationException($"翼尖收势时身体或翼根仍在移动 {x},{y}");
            if (x < 98) left++; else right++;
        }
        Check(left > 10 && right > 10, $"翼尖应在翼根停稳后跟随，左右变化像素为 {left}/{right}");
        Console.WriteLine($"双翼收势通过，翼尖变化像素 {left}/{right}，其余部位静止");
        if (!Environment.GetCommandLineArgs().Contains("--preview")) return;
        System.Collections.Generic.List<BitmapSource>[] clips = [new(), new(), new()];
        for (int i = 0; i <= 53; i++)
        {
            var frame = Render(Math.Min(i * .05, 2.62)).Clone();
            clips[0].Add(frame);
            clips[1].Add(new CroppedBitmap(frame, new Int32Rect(26, 190, 120, 130)));
            clips[2].Add(new CroppedBitmap(frame, new Int32Rect(235, 190, 120, 130)));
        }
        ExportPreview(clips, ["舒展双翼", "画面左翼 · 局部", "画面右翼 · 局部"], 62, "rig-wings.gif");
    }

    private static void CheckLayers(object poses, BitmapSource original)
    {
        var source = ReadLayer(original);
        var body = ReadLayer(Field<BitmapSource>(poses, "_front"));
        var wings = Field<uint[]>(poses, "_wingLayer");
        var tail = Field<uint[]>(poses, "_tailLayer");
        // 原画中压在翼根前的发束和下方发梢，不能被展翼动作拉走。
        foreach (var (x, y) in new[] { (90, 238), (81, 292), (264, 273), (267, 279), (301, 246) })
        {
            int i = y * Width + x;
            Check(source[i] != 0 && body[i] == source[i], $"发丝误入活动图层 {x},{y}");
        }
        foreach (var (x, y) in new[] { (72, 265), (97, 260), (283, 259), (304, 263) })
            Check(wings[y * Width + x] != 0, $"翼膜缺失 {x},{y}");
        for (int y = 260; y < 280; y++)
        for (int x = 280; x < 330; x++)
            if (body[y * Width + x] != 0)
                throw new InvalidOperationException($"右翼抬起后残留描边 {x},{y}");
        var left = new uint[source.Length];
        var right = new uint[source.Length];
        var restored = new uint[source.Length];
        for (int i = 0; i < source.Length; i++)
        {
            (i % Width < Width / 2 ? left : right)[i] = wings[i];
            int layers = (body[i] == 0 ? 0 : 1) + (wings[i] == 0 ? 0 : 1) + (tail[i] == 0 ? 0 : 1);
            if (layers > 1) throw new InvalidOperationException($"站姿分层覆盖冲突 {i % Width},{i / Width}");
            restored[i] = body[i] | wings[i] | tail[i];
        }
        Check(source.SequenceEqual(restored), "重新合成站姿必须逐像素匹配原画");
        uint[][] parts = [body, left, right, tail];
        string[] names = ["身体与前景", "画面左翼", "画面右翼", "可见尾巴"];
        var crops = new Int32Rect[parts.Length];
        for (int n = 0; n < parts.Length; n++)
        {
            var visible = Enumerable.Range(0, source.Length).Where(i => parts[n][i] != 0).ToArray();
            Check(visible.Length > 0, names[n] + "不能为空");
            int x = visible.Min(i => i % Width), y = visible.Min(i => i / Width);
            crops[n] = new Int32Rect(x, y, visible.Max(i => i % Width) - x + 1, visible.Max() / Width - y + 1);
            Console.WriteLine($"{names[n]} 可见像素 {visible.Length}，范围 {crops[n]}");
        }
        Console.WriteLine($"站姿复合校验 {restored.Length} 像素一致");
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            void Label(string label, double x, double y, double size = 17)
            {
                var line = new FormattedText(label, CultureInfo.GetCultureInfo("zh-CN"),
                    FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), size,
                    new SolidColorBrush(Color.FromRgb(69, 61, 96)), 1);
                dc.DrawText(line, new Point(x - line.Width / 2, y));
            }
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(245, 245, 253)), null, new Rect(0, 0, 1056, 646));
            Label("GPT 娘    /    站姿分层与还原检查", 528, 22, 22);
            BitmapSource[] top = [original, LayerImage(body), LayerImage(restored)];
            string[] labels = ["站姿原画", "移开翅膀与尾巴", "重新合成 · 像素完全一致"];
            for (int n = 0; n < 3; n++)
            {
                int center = 176 + n * 352;
                dc.DrawImage(top[n], new Rect(center - 144, 56, 288, 312));
                Label(labels[n], center, 377);
                var crop = new CroppedBitmap(LayerImage(parts[n + 1]), crops[n + 1]);
                double w = crop.PixelWidth * 1.35, h = crop.PixelHeight * 1.35;
                dc.DrawImage(crop, new Rect(center - w / 2, 505 - h / 2, w, h));
                Label(names[n + 1], center, 596);
            }
        }
        var sheet = new RenderTargetBitmap(1056, 646, 96, 96, PixelFormats.Pbgra32);
        sheet.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(sheet));
        using var file = File.Create(Path.Combine(AppContext.BaseDirectory, "rig-layers.png"));
        png.Save(file);
    }
}
