using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AnimaDesk.App;
using AnimaDesk.App.Rendering;
using AnimaDesk.Core.Logic;
using AnimaDesk.Core.Models;

internal static partial class Program
{
    private static void ReportMemory(string stage, int count)
    {
        // 只在独立检查进程中回收，统一各次采样的口径。
        long managed = GC.GetTotalMemory(true);
        using var process = Process.GetCurrentProcess();
        Console.WriteLine($"{stage}，外挂 {count} 张，托管 {managed / 1048576d:F1} MiB，工作集 {process.WorkingSet64 / 1048576d:F1} MiB");
    }

    private static void CheckSheetCache(string folder, CharacterManifest model)
    {
        var main = Path.Combine(folder, model.Spritesheet);
        if (!File.Exists(main))
        {
            CheckCacheFixtures();
            Console.WriteLine("[跳过] 未找到角色原图，未测真实图集的工作集和切帧耗时。");
            return;
        }
        var timer = Stopwatch.StartNew();
        var slicer = new SpritesheetSlicer(main, model);
        timer.Stop();
        ReportMemory($"切片器启动 {timer.Elapsed.TotalMilliseconds:F1} ms", slicer.CachedSheetCount);
        Check(slicer.AvailableAnimations.SetEquals(model.Animations.Keys), "原图齐全时所有动作应可用");
        Check(slicer.CachedSheetCount == 0 && slicer.LoadAttempts == 0, "启动时应只解码主图集");
        var poses = new PoseRenderer(null);
        var released = PlaySheets(slicer, model, poses);
        ReportMemory("全部播放后", slicer.CachedSheetCount);
        Check(!released.IsAlive, "坐姿过渡结束后，姿势渲染器不应阻止已淘汰的图集回收");
        GC.KeepAlive(poses);
        slicer.TrimIdle(Environment.TickCount64 + 31_000);
        Check(slicer.CachedSheetCount == 1, "停留在伸懒腰时即使超时也要保留该图集");
        _ = slicer.GetFrame(model.NeutralFrame.ToFrameRef(null));
        slicer.TrimIdle(Environment.TickCount64 + 31_000);
        Check(slicer.CachedSheetCount == 0, "回到主图闲置后释放全部外挂");
        ReportMemory("模拟回站姿后闲置 31 秒", slicer.CachedSheetCount);
        GC.KeepAlive(slicer);
        CheckCacheFixtures();
    }

    // 避免测量回收时本方法的局部变量还保留着最后一张图。
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference PlaySheets(SpritesheetSlicer slicer, CharacterManifest model, PoseRenderer poses)
    {
        int cold = 0;
        void Measure(string name, int columns, int rows, Func<int, BitmapSource> frame)
        {
            int count = rows * columns;
            var timer = Stopwatch.StartNew();
            var first = frame(0);
            timer.Stop();
            cold++;
            Check(slicer.LoadAttempts == cold && slicer.CachedSheetCount == Math.Min(cold, 2),
                $"首次访问 {name} 只增加一次解码，最多驻留两张");
            for (int i = 0; i < count; i++)
                Check(frame(i) is CroppedBitmap { IsFrozen: true } cell &&
                    cell.SourceRect == new Int32Rect(i % columns * 384, i / columns * 416, 384, 416),
                    $"{name} 第 {i} 格必须使用原始矩形");

            // 仅计已缓存的切片访问，不计图片绘制或屏幕刷新。
            const int samples = 20_000;
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < samples; i++) _ = frame(i % count);
            double ns = Stopwatch.GetElapsedTime(start).TotalNanoseconds / samples;
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            Check(first == frame(0) && slicer.LoadAttempts == cold, $"{name} 连续取帧不得重复加载");
            Console.WriteLine($"{name} 首次 {timer.Elapsed.TotalMilliseconds:F1} ms，热取帧 {samples} 次，均值 {ns:F0} ns，分配 {bytes} B");
        }

        WeakReference? seated = null;
        foreach (var group in model.Animations.Values.Where(a => a.Sheet != null).GroupBy(a => a.Sheet!))
        {
            var animation = group.First();
            int columns = animation.Columns!.Value;
            Measure(group.Key, columns, animation.Rows!.Value,
                i => slicer.GetFrame(new SpriteFrameRef(group.Key, i / columns, i % columns)));
            foreach (var action in group)
                _ = slicer.GetFrame(action.Frames[0].ToFrameRef(action.Sheet));
            Check(slicer.LoadAttempts == cold, "同一张图的不同动作共享切片");
            if (animation == model.Animations[PetActionState.SitDangle])
            {
                var cell = (CroppedBitmap)slicer.GetFrame(animation.Frames[0].ToFrameRef(group.Key));
                poses.Seat(slicer.GetFrame(new GridCoord(0, 0)), cell, .5);
                seated = new WeakReference(cell.Source);
            }
        }
        Measure("walk-v1", 16, 8, i => slicer.WalkFrames![i]);
        Measure("stretch-v1", 10, 10, i => slicer.StretchFrames![i]);
        return seated ?? throw new InvalidOperationException("未测试坐姿图集");
    }

    private static void CheckCacheFixtures()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "sheet-checks");
        string dir = Directory.CreateDirectory(Path.Combine(root, "pet")).FullName;
        string FileName(string name) => Path.Combine(dir, name);
        void Write(string name, byte red)
        {
            var encoder = new PngBitmapEncoder();
            byte[] pixels = [0, 0, red, 255, 0, 0, red, 128];
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null, pixels, 8)));
            using var file = File.Create(FileName(name));
            encoder.Save(file);
        }
        static byte[] Pixel(BitmapSource frame)
        {
            byte[] pixel = new byte[4];
            new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0).CopyPixels(pixel, 4, 0);
            return pixel;
        }
        static SpriteAnimationSpec Spec(string? name, int columns = 2) =>
            new() { Sheet = name, Columns = columns, Frames = [new() { Column = 1 }] };

        Write("main.png", 1);
        Write("a.png", 2);
        Write("b.png", 3);
        Write("c.png", 4);
        Write("../outside.png", 5);
        Write("small.png", 6);
        File.WriteAllBytes(FileName("broken.png"), [137, 80, 78, 71]);
        var model = new CharacterManifest
        {
            Id = "test", CellWidth = 1, CellHeight = 1, Rows = 1, Columns = 2,
            NeutralFrame = new() { Column = 1 },
            Animations = new()
            {
                [PetActionState.Idle] = Spec(null),
                [PetActionState.Fly] = Spec("a.png"),
                [PetActionState.Land] = Spec("./a.png"),
                [PetActionState.Sleep] = Spec("b.png"),
                [PetActionState.Wake] = Spec("c.png"),
                [PetActionState.Yawn] = Spec("small.png", 3),
                [PetActionState.Blink] = Spec("c.png", 3),
                [PetActionState.Coding] = Spec("broken.png"),
                [PetActionState.ReadBook] = Spec("missing.png"),
                [PetActionState.Sad] = Spec("../outside.png"),
                [PetActionState.Think] = Spec(FileName("b.png")),
                [PetActionState.Jump] = Spec("bad\0name.png")
            }
        };
        model.Validate();
        var slicer = new SpritesheetSlicer(FileName("main.png"), model);
        BitmapSource Frame(string? name, int column = 0) => slicer.GetFrame(new SpriteFrameRef(name, 0, column));
        var neutral = Frame(null, 1);
        Check(slicer.AvailableAnimations.SetEquals([PetActionState.Idle, PetActionState.Fly, PetActionState.Land,
            PetActionState.Sleep, PetActionState.Wake]), "缺图、坏图、越界路径和尺寸不足不解锁");
        Check(Frame("../outside.png") == neutral && Frame("broken.png") == neutral && Frame("unknown.png") == neutral,
            "无效图集回退到指定中性帧");

        Write("a.png", 7);
        var a = Frame("a.png", 1);
        Check(a.IsFrozen && Pixel(a).SequenceEqual(new byte[] { 0, 0, 7, 128 }), "首次取帧应看到启动后替换的新图和原透明度");
        using (File.Open(FileName("a.png"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Check(Frame("./a.png", 1) == a, "同一文件的等价相对路径应共享切片");
            for (int i = 0; i < 100; i++)
                Check(Frame("A.PNG", 100) == a && Frame("a.png", -1) != neutral, "文件被独占时仍应命中同一套切片");
        }
        var b = Frame("b.png");
        Check(a == Frame("a.png", 1), "命中时更新最近使用顺序");
        _ = Frame("c.png");
        Check(a == Frame("a.png", 1), "保留最近播放的图集");
        var reloaded = Frame("b.png");
        Check(b != reloaded && Pixel(reloaded).SequenceEqual(Pixel(b)), "淘汰后重新解码，像素应一致");
        Check(slicer.LoadAttempts == 4 && slicer.CachedSheetCount == 2, "A B A C A B 只需解码四次");
        _ = slicer.GetOverlayFrame(new SpriteFrameRef("a.png", 0, 0));
        _ = slicer.GetOverlayFrame(new SpriteFrameRef("c.png", 0, 0));
        slicer.TrimIdle(Environment.TickCount64 + 31_000);
        Check(slicer.CachedSheetCount == 1 && reloaded == Frame("b.png"), "叠加层和超时均不得淘汰身体图集");
        Check(neutral == Frame(null, 1), "主图不参与淘汰");
        slicer.TrimIdle(Environment.TickCount64 + 31_000);
        Write("a.png", 42);
        int attempts = slicer.LoadAttempts;
        var concurrent = new BitmapSource[16];
        Parallel.For(0, concurrent.Length, i => concurrent[i] = Frame("a.png"));
        Check(slicer.LoadAttempts == attempts + 1 && concurrent.All(f => f == concurrent[0]) && Pixel(concurrent[0])[2] == 42,
            "热替换后并发取帧应只读一次新图，不复用旧像素");

        // 文件在通过轻校验后被破坏。保留正确的 IHDR 和 IEND，首次解码才会失败。
        var bad = File.ReadAllBytes(FileName("a.png"));
        bad.AsSpan(33, bad.Length - 45).Clear();
        File.WriteAllBytes(FileName("a.png"), bad);
        var broken = new SpritesheetSlicer(FileName("main.png"), model);
        var frame = new SpriteFrameRef("a.png", 0, 0);
        Check(broken.AvailableAnimations.Contains(PetActionState.Fly) && broken.LoadAttempts == 0, "启动不能预解码像素");
        Check(broken.GetFrame(frame) == broken.GetFrame(model.NeutralFrame.ToCoord()) &&
            broken.GetOverlayFrame(frame) == null && broken.LoadAttempts == 1 && broken.CachedSheetCount == 0,
            "坏图身体回退、附加层隐藏，不逐帧重读");
        Check(!broken.AvailableAnimations.Contains(PetActionState.Fly) && !broken.AvailableAnimations.Contains(PetActionState.Land)
            && broken.AvailableAnimations.Contains(PetActionState.Sleep), "仅禁用共用坏图的动作");
        var smaller = new PngBitmapEncoder();
        smaller.Frames.Add(BitmapFrame.Create(neutral));
        using (var file = File.Create(FileName("b.png"))) smaller.Save(file);
        Check(broken.GetFrame(new SpriteFrameRef("b.png", 0, 0)) == broken.GetFrame(model.NeutralFrame.ToCoord()) &&
            !broken.AvailableAnimations.Contains(PetActionState.Sleep), "启动后换成过小图集，首次取帧仍需校验");
        CheckBrokenSheetMenu(model, dir);
        Console.WriteLine("小图集懒加载、文件替换、透明度、LRU、并发、坏图回退与菜单解锁通过");
    }

    // 未显示的独立测试窗口，只用刚生成的小图和检查目录中的临时设置。
    private static void CheckBrokenSheetMenu(CharacterManifest model, string dir)
    {
        var frame = new SpriteFrameRef("a.png", 0, 0);
        model.Animations[PetActionState.ReadBook] = model.Animations[PetActionState.Fly];
        var pet = new MainWindow(model, Path.Combine(dir, "main.png"), new PetSettings(),
            new SettingsStore(Path.Combine(dir, "check-settings.json")));
        try
        {
            var menu = Field<ContextMenu>(pet, "_contextMenu");
            var actions = menu.Items.OfType<MenuItem>().Single(i => i.Header.ToString() == "互动小动作");
            bool Offered(string name) => actions.Items.OfType<MenuItem>().Any(i =>
                i.Header.ToString() == name && i.Visibility == Visibility.Visible);
            Check(Offered("捧书看书") && !Offered("认真写代码"), "头部可用时解锁，坏头不解锁");
            _ = Field<SpritesheetSlicer>(pet, "_slicer").GetFrame(frame);
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            Check(!Offered("捧书看书"), "首次解码失败后不应继续提供损坏的点播");
        }
        finally
        {
            pet.CleanupBeforeExit();
            pet.Close();
        }
    }
}
