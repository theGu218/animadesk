using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static partial class Program
{
    // 例：--gesture TailPeek --from 0.2 --to 0.9 --speed 0.5 --focus tail
    // 时间单位为秒。每栏从同一时刻开始，先播完的停在末帧。PNG 对应变速栏的每个采样点。
    private static bool TryGesturePreview(object poses, BitmapSource front, BitmapSource half, BitmapSource closed)
    {
        var args = Environment.GetCommandLineArgs().Skip(1).Where(a => a != "--preview").ToArray();
        if (!args.Contains("--gesture")) return false;
        var options = new Dictionary<string, string>();
        for (int i = 0; i < args.Length; i += 2)
        {
            if (args[i] is not ("--gesture" or "--from" or "--to" or "--speed" or "--focus") ||
                i + 1 == args.Length || !options.TryAdd(args[i], args[i + 1]))
                throw new ArgumentException($"无效、重复或缺值的参数 {args[i]}");
        }

        // 直接取动作定义，新增动作后无需维护第二份时长表。
        var daily = poses.GetType().GetMethod("Daily", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var pose = daily.GetParameters()[3].ParameterType;
        var kind = pose.GetProperty("Kind")!.PropertyType;
        var names = Enum.GetNames(kind);
        string? name = names.FirstOrDefault(n => n.Equals(options["--gesture"], StringComparison.OrdinalIgnoreCase));
        if (name == null) throw new ArgumentException("可选动作有 " + string.Join("、", names));
        var durationMs = pose.GetMethod("DurationMs", BindingFlags.Static | BindingFlags.NonPublic)!;
        double duration = (double)durationMs.Invoke(null, [Enum.Parse(kind, name)])! / 1000;
        double Number(string key, double fallback)
        {
            if (!options.TryGetValue(key, out var raw)) return fallback;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n))
                return n;
            throw new ArgumentException($"{key} 需要有限数值，小数点请用 .");
        }

        double from = Number("--from", 0), to = Number("--to", duration), speed = Number("--speed", .5);
        if (from < 0 || to > duration || from > to || speed is < .25 or > 2)
            throw new ArgumentException($"{name} 的时间范围为 0～{duration} 秒，起点不能晚于终点，倍速为 0.25～2");
        var region = PreviewRegion(options.GetValueOrDefault("--focus", "face"));
        var render = Gesture(poses, front, half, closed, name);
        int liftPad = 0;
        if (name == "HappyHop")
        {
            // 腾空与挤压在主窗由界面变换施加；预览用同样的脚底锚点合成到加高画布。
            var inner = render;
            var kindValue = Enum.Parse(pose.GetProperty("Kind")!.PropertyType, name);
            var lift = pose.GetProperty("HopLift", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var scaleX = pose.GetProperty("HopScaleX", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var scaleY = pose.GetProperty("HopScaleY", BindingFlags.Instance | BindingFlags.NonPublic)!;
            render = (seconds, weight) =>
            {
                var poseValue = Activator.CreateInstance(pose, kindValue, seconds, weight)!;
                return HopPreviewFrame(inner(seconds, weight), (double)lift.GetValue(poseValue)!,
                    (double)scaleX.GetValue(poseValue)!, (double)scaleY.GetValue(poseValue)!);
            };
            liftPad = HopPreviewPad;
        }
        List<BitmapSource>[] clips = [new(), new(), new()];
        // ExportPreview 每帧 50 毫秒。限制帧数，并只保留预览尺寸，避免长期持有原尺寸可写位图。
        int Steps(double rate) => (int)Math.Ceiling((to - from) * 20 / rate - 1e-9);
        int normal = Steps(1), selected = Steps(speed);
        if (Math.Max(normal, selected) >= 300)
            throw new ArgumentException("单次最多导出 300 帧，请用 --from 和 --to 分段");
        string stem = $"gesture-{name}";
        var times = new List<double>();
        for (int i = 0; i <= selected; i++)
        {
            double t = i == selected ? to : from + i * speed / 20;
            times.Add(t);
            var frame = render(t);
            clips[0].Add(PreviewTile(frame, new Int32Rect(0, 0, Width, Height + liftPad)));
            clips[1].Add(PreviewTile(frame, new Int32Rect(region.X, region.Y + liftPad, region.Width, region.Height)));
        }
        if (speed == 1) clips[2] = clips[1];
        else for (int i = 0; i <= normal; i++)
            clips[2].Add(PreviewTile(render(i == normal ? to : from + i / 20.0),
                new Int32Rect(region.X, region.Y + liftPad, region.Width, region.Height)));

        ExportPreview(clips, [$"{name} · {speed:g}×", $"局部 · {speed:g}×", "局部 · 原速"],
            Math.Max(normal, selected) + 9, stem + ".gif");
        int pages = WriteGestureSheets(stem, clips[1], times);
        Console.WriteLine($"预览 {Path.Combine(AppContext.BaseDirectory, stem)}.gif，{from:g}～{to:g} 秒，" +
            $"局部逐帧图 {stem}-01.png 起，共 {pages} 页、{times.Count} 帧");
        return true;
    }

    private static Int32Rect PreviewRegion(string focus)
    {
        switch (focus)
        {
            case "face": return new Int32Rect(119, 98, 144, 156);
            case "hair": return new Int32Rect(109, 36, 144, 156);
            case "left": return new Int32Rect(26, 190, 120, 130);
            case "right": return new Int32Rect(235, 190, 120, 130);
            case "hem": return new Int32Rect(91, 208, 192, 208);
            case "tail": return new Int32Rect(211, 255, 144, 156);
        }
        var parts = focus.Split(',');
        if (parts.Length == 4 && int.TryParse(parts[0], out int x) && int.TryParse(parts[1], out int y) &&
            int.TryParse(parts[2], out int w) && int.TryParse(parts[3], out int h) &&
            x >= 0 && y >= 0 && w > 0 && h > 0 && x <= Width - w && y <= Height - h)
            return new Int32Rect(x, y, w, h);
        throw new ArgumentException("--focus 支持 face、hair、left、right、hem、tail 或原画范围内的 x,y,宽,高");
    }

    private const int HopPreviewPad = 56;

    // 与主窗 MotionScale/MotionTranslate 相同的脚底锚点 (0.5, 0.965)：先按脚底缩放，再向上平移 2×lift 像素（画布整体下移 pad 留出头顶空间）。
    private static BitmapSource HopPreviewFrame(BitmapSource frame, double liftDip, double scaleX, double scaleY)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new System.Windows.Media.TranslateTransform(0, HopPreviewPad - 2 * liftDip));
            dc.PushTransform(new System.Windows.Media.ScaleTransform(scaleX, scaleY, 192, 401.4));
            dc.DrawImage(frame, new Rect(0, 0, Width, Height));
            dc.Pop();
            dc.Pop();
        }
        var canvas = new RenderTargetBitmap(Width, Height + HopPreviewPad, 96, 96, PixelFormats.Pbgra32);
        canvas.Render(visual);
        canvas.Freeze();
        return canvas;
    }

    private static BitmapSource PreviewTile(BitmapSource frame, Int32Rect region)
    {
        double scale = Math.Min(240.0 / region.Width, 260.0 / region.Height);
        double w = region.Width * scale, h = region.Height * scale;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawImage(new CroppedBitmap(frame, region), new Rect((240 - w) / 2, (260 - h) / 2, w, h));
        var tile = new RenderTargetBitmap(240, 260, 96, 96, PixelFormats.Pbgra32);
        tile.Render(visual);
        tile.Freeze();
        return tile;
    }

    private static int WriteGestureSheets(string stem, List<BitmapSource> frames, List<double> times)
    {
        const int columns = 4, perPage = 16;
        int page = 0;
        for (int start = 0; start < frames.Count; start += perPage)
        {
            int count = Math.Min(perPage, frames.Count - start);
            int width = Math.Min(columns, count) * 240, height = (count + columns - 1) / columns * 288;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.GhostWhite, null, new Rect(0, 0, width, height));
                for (int j = 0; j < count; j++)
                {
                    int i = start + j, x = j % columns * 240, y = j / columns * 288;
                    dc.DrawImage(frames[i], new Rect(x, y, 240, 260));
                    var label = new FormattedText($"#{i + 1:D3}   {times[i]:F4} s", CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight, new Typeface("Consolas"), 15, Brushes.DarkSlateBlue, 1);
                    dc.DrawText(label, new Point(x + (240 - label.Width) / 2, y + 263));
                }
            }
            var sheet = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            sheet.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(sheet));
            using var file = File.Create(Path.Combine(AppContext.BaseDirectory, $"{stem}-{++page:D2}.png"));
            encoder.Save(file);
        }
        return page;
    }
}
