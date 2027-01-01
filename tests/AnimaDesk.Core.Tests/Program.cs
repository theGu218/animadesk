using System.Text;
using AnimaDesk.Core.Logic;
using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Tests;

/// <summary>
/// AnimaDesk.Core 纯逻辑单元测试入口：零外部 NuGet 依赖，自带断言与汇总。
/// 任一断言失败会输出明确原因并以非零退出码结束。
/// </summary>
public static partial class Program
{
    private static int _pass;
    private static int _fail;
    private static readonly List<string> Failures = new();

    public static int Main()
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { /* 某些宿主不支持改编码，忽略 */ }

        string jsonPath = FindCharacterJson();
        var manifest = CharacterManifest.LoadFromFile(jsonPath);
        Console.WriteLine($"已加载角色清单: {jsonPath}");
        Console.WriteLine();

        RunManifestTests(jsonPath, manifest);
        RunPngSheetTests();
        RunBlinkTests();
        RunGazeTests(manifest);
        RunPlayerTests(manifest);
        RunSettingsTests();
        RunBrainTests();
        RunMotionFeelTests();
        RunPlayerUpgradeTests(jsonPath, manifest);
        RunSleepTimelineTests(manifest);
        RunBrainUpgradeTests();
        RunHeadPatTests(manifest);
        RunPersonalityTests();
        RunMoodChecks(manifest);
        RunAttentionChecks(manifest);
        RunCadenceChecks(manifest);
        RunLifeRhythmChecks(manifest);
        RunDailyRhythmChecks(manifest);
        RunDailyGestureTests();
        RunMicroRoutineTests(manifest);
        RunNearbyTests(manifest);
        RunSeatBlendTests(manifest);
        RunMovingSeatTests(manifest);
        RunReliabilityTests(manifest);
        RunInterruptionTests(manifest);
        foreach (int seed in new[] { 20261231, 11, 8675309, 20270101 })
            Run($"T5 8 小时固定种子双屏动态窗沿与交互压测 {seed}", () => RunEightHourSimulation(manifest, seed));

        Console.WriteLine();
        Console.WriteLine($"测试汇总: 通过 {_pass}，失败 {_fail}，共 {_pass + _fail}");
        if (_fail > 0)
        {
            Console.WriteLine("失败明细:");
            foreach (var f in Failures)
                Console.WriteLine("  - " + f);
            return 1;
        }

        Console.WriteLine("全部测试通过。");
        return 0;
    }

    private static void RunNearbyTests(CharacterManifest manifest)
    {
        var world = new WorldSnapshot([new ScreenRect(0, 0, 1920, 1040)],
            [new PerchSurface(-1, SurfaceKind.TaskbarFloor, 0, 1920, 1040)]);
        var settings = new PetSettings { Parking = ParkingMode.StandInPlace, RoamNearby = true,
            Frequency = ActivityFrequency.VeryEnergetic };
        var clips = new HashSet<PetActionState> { PetActionState.Idle, PetActionState.RunLeft, PetActionState.RunRight };

        Run("附近活动：右上角禁飞时能水平走动，途中不下落，也会走回放置点", () =>
        {
            var b = new AutonomousPetBrain(1710, 16, 192, 208, new Random(31)) { RecordedWalkEnabled = true };
            b.RestoreParking(settings, world, clips);
            bool away = false, returned = false;
            for (int i = 0; i < 1800; i++)
            {
                var step = b.Step(50, world, CompanionMode.Lively, true, false, clips);
                True(step.Phase is PetBehaviorPhase.Idle or PetBehaviorPhase.Walk, "禁飞时仅可走或停");
                Near(16, step.Top, .01, "水平散步高度");
                True(step.Left >= 960 && step.Left + 192 <= 1920, "整个人在右半屏");
                if (step.Left < 1610 && step.Phase == PetBehaviorPhase.Walk) away = true;
                if (away && step.Phase == PetBehaviorPhase.Idle && Math.Abs(step.Left - 1710) < .01) returned = true;
            }
            True(away, "没有在右上角空白处迈步");
            True(returned, "没有走回放置点");
        });

        Run("附近活动：换高度必须展翅，回到常驻点，飞行中拖放后改认新家", () =>
        {
            var flight = new HashSet<PetActionState> { PetActionState.Idle, PetActionState.Fly, PetActionState.Land };
            var b = new AutonomousPetBrain(1710, 16, 192, 208, new Random(81));
            b.RestoreParking(settings, world, flight);
            bool flew = false, returned = false, dragged = false;
            for (int i = 0; i < 2400; i++)
            {
                var prev = b.Phase;
                double y = b.Body.Top;
                var step = b.Step(50, world, CompanionMode.Lively, true, true, flight);
                if (step.Phase == PetBehaviorPhase.Fly && prev != PetBehaviorPhase.Fly)
                    True(step.RequestedAnimation == PetActionState.Fly, "起飞时没有展翅");
                if (Math.Abs(y - step.Top) > .01)
                    True(step.Phase == PetBehaviorPhase.Fly || prev == PetBehaviorPhase.Fly, "没有飞行就换高度");
                if (dragged)
                {
                    True(step.Left >= 0 && step.Left <= 768 && step.Top >= 520 && step.Top <= 832, "拖放后离开左下活动区");
                    if (step.Top < 790) flew = true;
                    if (flew && step.Phase == PetBehaviorPhase.Idle && Math.Abs(step.Top - 820) < .01 && Math.Abs(step.Left - 12) < .01)
                        returned = true;
                    continue;
                }
                True(step.Left >= 960 && step.Left <= 1728 && step.Top >= 0 && step.Top <= 312, "飞出右上活动区");
                if (step.Top > 80) flew = true;
                if (flew && step.Phase == PetBehaviorPhase.Idle && Math.Abs(step.Top - 16) < .01 && Math.Abs(step.Left - 1710) < .01)
                    returned = true;
                if (returned && step.Phase == PetBehaviorPhase.Fly && step.Top > 35)
                {
                    b.BeginDrag(12, 820);
                    b.EndDrag(world, true);
                    dragged = true;
                    flew = returned = false;
                }
            }
            True(dragged && returned, "没有完成两次返航");
        });

        Run("附近活动：负坐标副屏缩放、安静、睡眠和断屏不会越界或继续旧路线", () =>
        {
            var dual = new WorldSnapshot([new ScreenRect(-1920, -100, 0, 940), world.WorkAreas[0]], world.Surfaces);
            var b = new AutonomousPetBrain(-200, -90, 192, 208, new Random(7));
            b.RestoreParking(settings, dual, clips);
            for (int i = 0; i < 200 && b.Phase != PetBehaviorPhase.Walk; i++)
                b.Step(50, dual, CompanionMode.Lively, true, false, clips);
            Eq(PetBehaviorPhase.Walk, b.Phase, "开始散步");
            b.SyncBodyGeometry(-248, -190, 288, 312, dual, true);
            for (int i = 0; i < 900; i++)
            {
                var step = b.Step(50, dual, CompanionMode.Lively, true, false, clips);
                True(step.Left >= -960 && step.Left <= -288 && step.Top >= -100 && step.Top <= 108, "缩放后角色越界");
            }
            var still = b.Step(50, dual, CompanionMode.Quiet, true, true, clips);
            for (int i = 0; i < 300; i++)
            {
                var next = b.Step(50, dual, CompanionMode.Quiet, true, true, clips);
                Near(still.Left, next.Left, .001, "安静时不移动");
            }
            b.EnterSleep();
            var safe = b.Step(50, world, CompanionMode.Lively, true, true, clips);
            True(safe.Left >= 0 && safe.Top >= 0 && safe.Phase == PetBehaviorPhase.Sleep, "断屏后留在可见区并保留睡眠");
        });

        Run("附近活动：完整角色在右上角半小时，有走有飞并能回家", () =>
        {
            var screen = new WorldSnapshot([new ScreenRect(0, 0, 2560, 1400)],
                [new PerchSurface(-1, SurfaceKind.TaskbarFloor, 0, 2560, 1400),
                 new PerchSurface(10, SurfaceKind.WindowTop, 1500, 2560, 350)]);
            var b = new AutonomousPetBrain(2200, 19, 317, 343, new Random(20261231))
                { DailyGesturesEnabled = true, RecordedWalkEnabled = true };
            var all = manifest.Animations.Keys.ToHashSet();
            b.RestoreParking(settings, screen, all);
            var player = new SpriteTimelinePlayer(manifest);
            player.OneShotCompleted += _ => b.NotifyOneShotCompleted();
            int walks = 0, flights = 0, returns = 0, study = 0, away = 0, longest = 0;
            const int dt = 50, total = 30 * 60 * 1000;
            for (int ms = 0; ms < total; ms += dt)
            {
                if (b.ShouldAdvanceTimeline(player.CurrentState)) player.Advance(dt);
                var before = b.Phase;
                var step = b.Step(dt, screen, CompanionMode.Lively, true, settings.ActiveFlightPreference, all);
                if (step.RequestedAnimation is { } action) player.Play(action, step.RestartAnimation);
                True(step.Left >= 1280 && step.Left + 317 <= 2560 && step.Top >= 0 && step.Top + 343 <= 700, "右上区域越界");
                if (step.Phase != before && step.Phase == PetBehaviorPhase.Walk) walks++;
                if (step.Phase != before && step.Phase == PetBehaviorPhase.Fly) flights++;
                if (step.Phase == PetBehaviorPhase.Activity) study += dt;
                if (Math.Abs(step.Left - 2200) < .01 && Math.Abs(step.Top - 19) < .01)
                {
                    if (away > 0) returns++;
                    away = 0;
                }
                else longest = Math.Max(longest, away += dt);
            }
            Console.WriteLine($"附近活动 30 分钟模拟：散步 {walks}，飞行 {flights}，回家 {returns}，最长离家 {longest / 1000} 秒，学习占 {study / (double)total:P1}");
            True(walks > 0 && flights > 0 && returns > 0 && study > 0, "移动、返航与学习均可触发");
            True(longest <= 120_000, "非常活泼且不受打断时，离家两分钟还没回来");
        });
    }

    private static void RunPngSheetTests()
    {
        // 1×1 灰度带透明度，独立于角色原画和 WPF。
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        static bool Fits(byte[] data, long width = 1, long height = 1) =>
            PngSheet.Fits(new MemoryStream(data), width, height);

        Run("PNG 轻校验仅查边界，不解码中间的图像数据", () =>
        {
            True(Fits(png), "正常 1×1 PNG 应可用");
            var brokenPixels = png.ToArray();
            brokenPixels[41] = 0;
            True(Fits(brokenPixels), "像素损坏留给首次解码处理");
            True(!Fits(png, 2) && !Fits(png, 1, 2), "宽高不足");
            True(!Fits(png, (long)int.MaxValue * 2) && !Fits(png, 0), "异常网格尺寸");
        });
        Run("PNG 轻校验拒绝签名、IHDR、校验码损坏及截断", () =>
        {
            foreach (int offset in new[] { 0, 7, 11, 12, 19, 23, 28, 32, png.Length - 1 })
            {
                var damaged = png.ToArray();
                damaged[offset] ^= 1;
                True(!Fits(damaged), $"损坏位置 {offset}");
            }
            foreach (int size in new[] { 0, 8, 24, 32, 33, png.Length - 1 })
                True(!Fits(png[..size]), $"截断至 {size} 字节");
        });
    }

    private static void RunSeatBlendTests(CharacterManifest manifest)
    {
        foreach (var state in new[] { PetActionState.ReadBook, PetActionState.Coding })
        Run($"{state} 只在双手空闲时坐下起身，窗沿先收腿，拖起随时取消", () =>
        {
            var world = MakeSingleWorld(out var floor, out var edge);
            var set = manifest.Animations.Keys.ToHashSet();
            foreach (var surface in new[] { floor, edge })
            {
                var b = NewBrain();
                LandOn(b, surface, world, true, 640);
                var player = new SpriteTimelinePlayer(manifest);
                player.OneShotCompleted += _ => b.NotifyOneShotCompleted();
                b.NotifyOneShotStarted(state);
                void Tick(int dt)
                {
                    player.Advance(dt);
                    var step = b.Step(dt, world, CompanionMode.Quiet, true, false, set);
                    if (step.RequestedAnimation is { } action) player.Play(action, step.RestartAnimation);
                }
                Tick(10);
                Near(0, b.SeatTransition(player)!.Value, .001, "站姿切入");
                Tick(100);
                True(b.SeatTransition(player) is > .3 and < .5, "按首帧时长过渡");
                for (int i = 0; i < 20; i++) Tick(10);
                True(b.SeatTransition(player) is null, "拿道具不能被覆盖");
                int length = manifest.Animations[state].Frames.Sum(f => f.DurationMs);
                for (int i = 300; i < length - 170; i++) Tick(1);
                if (surface == edge)
                {
                    True(b.SeatTransition(player) == null, "窗沿还需保持空手坐姿");
                    Tick(90);
                    Tick(80);
                    True(b.SeatTransition(player) is > .6 and < 1, "收腿时才起身");
                }
                else True(b.SeatTransition(player) is > .4 and < .6, "地面利用最后一帧起身");
                b.BeginDrag(0, 0);
                True(b.SeatTransition(player) == null, "拖起取消过渡");
            }
        });
    }

    private static void RunMovingSeatTests(CharacterManifest manifest)
    {
        var world = MakeSingleWorld(out var floor, out var edge);
        var set = manifest.Animations.Keys.ToHashSet();
        // 复现窗口每帧顺序，播放完毕的回调发生在大脑决定下一姿势之前。
        BehaviorStepResult Tick(AutonomousPetBrain b, SpriteTimelinePlayer player, WorldSnapshot current,
            int ms = 10, bool perch = true)
        {
            player.Advance(ms);
            b.HoldingPose = player.Patting;
            var step = b.Step(ms, current, CompanionMode.Quiet, perch, false, set);
            if (step.RequestedAnimation is { } action) player.Play(action, step.RestartAnimation);
            return step;
        }

        Run("原地站立在学习和收腿时关窗或关闭停靠，保留可见位置和进度", () =>
        {
            foreach (var state in new[] { PetActionState.ReadBook, PetActionState.Coding })
            foreach (bool closing in new[] { true, false })
            foreach (int? fromEnd in new int?[] { null, -45, 140 })
            {
                var b = NewBrain();
                b.SetParkingMode(ParkingMode.StandInPlace, world, true);
                LandOn(b, edge, world, true, 640);
                var player = new SpriteTimelinePlayer(manifest);
                player.OneShotCompleted += _ => b.NotifyOneShotCompleted();
                b.NotifyOneShotStarted(state);
                Tick(b, player, world);
                int length = manifest.Animations[state].Frames.Sum(f => f.DurationMs);
                bool rising = fromEnd > 0;
                int elapsed = (length + fromEnd) ?? 1060;
                for (int t = 0; t < elapsed; t += 10) Tick(b, player, world, Math.Min(10, elapsed - t));
                var before = Tick(b, player, world);
                Eq(rising ? PetBehaviorPhase.Sit : PetBehaviorPhase.Activity, before.Phase, "脱离前阶段");
                int index = player.CurrentFrameIndex;
                double progress = player.FrameProgress;
                var current = closing ? new WorldSnapshot(world.WorkAreas, [floor]) : world;
                var after = Tick(b, player, current, 1, perch: closing);
                True(after.PerchedSurfaceId == null && after.RequestedAnimation == null, "解绑不重播");
                Near(before.Top, after.Top, .01, "脱离时不应丢失裙面至鞋底的偏移");
                Eq(before.Phase, after.Phase, "保留当前阶段");
                Eq(index, player.CurrentFrameIndex, "保留当前帧");
                True(player.FrameProgress > progress, "帧内时间继续");
                if (rising) True(b.SeatTransition(player) is > 0 and < 1, "收腿不中断");
                if (fromEnd == -45)
                {
                    True(b.SeatTransition(player) == null, "末帧解绑不应直接跳到已站起的姿势");
                    for (int i = 0; i < 6; i++) Tick(b, player, current, perch: closing);
                    True(b.SeatTransition(player) is > .8 and < 1, "末帧后再平顺起身");
                }
            }
        });

        Run("移动窗沿跨越站姿净空，摸头后继续学习，结束时留在低窗沿", () =>
        {
            var start = edge with { TopY = 202 };
            var high = new WorldSnapshot(world.WorkAreas, [floor, start]);
            var low = new WorldSnapshot(world.WorkAreas,
                [floor, start with { Left = start.Left + 41, Right = start.Right + 41, TopY = 200 }]);
            foreach (var state in new[] { PetActionState.ReadBook, PetActionState.Coding })
            {
                var b = NewBrain();
                LandOn(b, start, high, true, 640);
                var player = new SpriteTimelinePlayer(manifest);
                int completed = 0;
                player.OneShotCompleted += _ => { completed++; b.NotifyOneShotCompleted(); };
                b.NotifyOneShotStarted(state);
                Tick(b, player, high);
                for (int i = 0; i < 106; i++) Tick(b, player, high);
                var before = Tick(b, player, high);
                True(player.RequestHeadPat() && player.Patting, "坐稳后摸头");
                double progress = player.FrameProgress;
                for (int t = 0; t < SpriteTimelinePlayer.PatDurationMs; t += 10)
                {
                    bool moved = t < 500 || t >= 1200;
                    var step = Tick(b, player, moved ? low : high);
                    Near(before.Top - (moved ? 2 : 0), step.Top, .01, "不重复下沉");
                    Near(before.Left + (moved ? 41 : 0), step.Left, .01, "跟随平移");
                    Near(progress, player.FrameProgress, .001, "保留摸头前的帧内时间");
                    True(player.CurrentState == state && b.SeatTransition(player) == null, "不闪回站姿");
                }
                True(!player.Patting, "摸头结束");
                Tick(b, player, low);
                True(player.FrameProgress > progress, "原帧接着播放");
                for (int i = 0; i < 1600 && completed == 0; i++) Tick(b, player, low);
                Eq(1, completed, "只触发一次结束回调");
                Eq(PetActionState.SitDangle, player.CurrentState, "只够坐时留在原位晃腿");
                Near(before.Top - 2, Tick(b, player, low).Top, .01, "结束后位置稳定");
            }
        });

        Run("晃腿、读书、编程的坐下与起身各时点抓起，过渡不残留", () =>
        {
            foreach (var state in new[] { PetActionState.SitDangle, PetActionState.ReadBook, PetActionState.Coding })
            foreach (bool rising in new[] { false, true })
            foreach (int offset in new[] { 20, 130, 220 })
            {
                var b = NewBrain();
                LandOn(b, edge, world, true, 640);
                var player = new SpriteTimelinePlayer(manifest);
                player.OneShotCompleted += _ => b.NotifyOneShotCompleted();
                b.NotifyOneShotStarted(state);
                var step = Tick(b, player, world);
                int riseAt = state == PetActionState.SitDangle ? 7200 - 320 - 10 :
                    manifest.Animations[state].Frames.Sum(f => f.DurationMs);
                int elapsed = offset + (rising ? riseAt : 0);
                for (int t = 0; t < elapsed; t += 10) step = Tick(b, player, world, Math.Min(10, elapsed - t));
                True(b.SeatTransition(player) is > 0 and < 1, $"拖起前在过渡中 {state}/{rising}/{offset}");
                b.BeginDrag(step.Left, step.Top);
                var held = Tick(b, player, world);
                Eq(PetActionState.Fly, player.CurrentState, "马上切入飞行");
                True(b.SeatTransition(player) == null && held.PerchedSurfaceId == null, "清空站坐过渡");
                Near(step.Top, held.Top, .01, "拖起不偏移");
            }
        });
    }

    private static void RunDailyGestureTests()
    {
        var world = MakeSingleWorld(out var floor, out _);
        var set = AnimSet(PetActionState.Idle, PetActionState.Fly, PetActionState.SitDangle);
        Run("每种站姿小动作都能自主触发，安静模式不移动，不连续重复", () =>
        {
            var b = NewBrain(new Random(709));
            LandOn(b, floor, world, true, 800);
            b.DailyGesturesEnabled = true;
            b.SetFrequency(ActivityFrequency.VeryEnergetic);
            DailyGesture? last = null;
            var seen = new HashSet<DailyGesture>();
            for (int i = 0; i < 40000; i++)
            {
                var before = b.Phase;
                b.Step(50, world, CompanionMode.Quiet, true, false, set);
                if (before == PetBehaviorPhase.Idle && b.DailyPose is { } pose)
                {
                    True(pose.Kind != last, "不能连选相同动作");
                    last = pose.Kind;
                    seen.Add(pose.Kind);
                }
                Near(800, b.Body.CenterX, .01, "不移动");
            }
            True(seen.Count >= 12, "应包含新增的四个全身动作");
            True(!seen.Contains(DailyGesture.Greet) && !seen.Contains(DailyGesture.ShyGlance), "安静时不主动招呼");
            True(!seen.Contains(DailyGesture.Droop), "垂翅委屈仅手动点播或回应");
            True(!seen.Contains(DailyGesture.Notice), "新消息提醒预演仅手动点播");
            True(!seen.Contains(DailyGesture.Think) && !seen.Contains(DailyGesture.Review),
                "托腮动作与左右张望走手势池（本场景未加载手势图集）");
            Eq(Enum.GetValues<DailyGesture>().Length - 6, seen.Count, "其余普通日常动作均可被选中");
        });

        Run("绑定网格后自主选中：托腮发呆和认真思考独立播放，左右张望走原画网格小动作", () =>
        {
            var b = NewBrain(new Random(711));
            LandOn(b, floor, world, true, 800);
            b.DailyGesturesEnabled = true;
            b.SetFrequency(ActivityFrequency.VeryEnergetic);
            var gestureSet = AnimSet(PetActionState.Idle, PetActionState.Think, PetActionState.Daydream, PetActionState.Review);
            bool thinkSheet = false, daydreamSheet = false, reviewGrid = false;
            for (int i = 0; i < 60000 && !(thinkSheet && daydreamSheet && reviewGrid); i++)
            {
                var step = b.Step(50, world, CompanionMode.Quiet, true, false, gestureSet);
                if (step.RequestedAnimation == PetActionState.Think) thinkSheet = true;
                if (step.RequestedAnimation == PetActionState.Daydream) daydreamSheet = true;
                True(step.RequestedAnimation != PetActionState.Review, "左右张望不应再请求旧 Review 图册");
                if (b.DailyPose is { Kind: DailyGesture.Review }) reviewGrid = true;
            }
            True(thinkSheet && daydreamSheet, "两种姿势都能独立自主选中");
            True(reviewGrid, "左右张望应以原画网格小动作播放");
        });

        Run("连点时先收势再切换，最后回待机，拖动不会复活动作", () =>
        {
            var b = NewBrain();
            LandOn(b, floor, world, true, 800);
            b.DailyGesturesEnabled = true;
            void Tick() => b.Step(50, world, CompanionMode.Lively, true, false, set);
            True(b.PlayDaily(DailyGesture.TailPeek), "主动点播");
            for (int i = 0; i < 20; i++) Tick();
            b.PlayDaily(DailyGesture.WingStretch);
            b.PlayDaily(DailyGesture.DrowsyNod);
            Tick();
            True(b.DailyPose is { Kind: DailyGesture.TailPeek, Strength: > 0 and < 1 }, "还在收尾");
            for (int i = 0; i < 6; i++) Tick();
            Eq(DailyGesture.DrowsyNod, b.DailyPose!.Value.Kind, "最新点播优先");
            for (int i = 0; i < 80; i++) Tick();
            True(b.Phase == PetBehaviorPhase.Idle && b.DailyPose == null, "回待机");
            b.PlayDaily(DailyGesture.WingStretch);
            Tick();
            b.BeginDrag(500, 100);
            True(!b.PlayDaily(DailyGesture.TailPeek) && b.DailyPose == null, "拖起立即中止");
            b.EndDrag(world, true);
            True(!b.PlayDaily(DailyGesture.TailPeek), "悬停不播站姿");
        });

        Run("伸懒腰点播打断时沿最近一端收回，不越过最高点", () =>
        {
            foreach (int first in new[] { 12, 35, 37, 56 })
            {
                var b = NewBrain();
                LandOn(b, floor, world, true, 800);
                b.DailyGesturesEnabled = true;
                void Tick() => b.Step(50, world, CompanionMode.Lively, true, false, set);
                b.PlayDaily(DailyGesture.BodyStretch);
                for (int i = 0; i < first; i++) Tick();
                double start = b.DailyPose!.Value.StretchProgress;
                b.PlayDaily(DailyGesture.HeadTilt);
                for (int i = 0; i < 4; i++)
                {
                    Tick();
                    double next = b.DailyPose!.Value.StretchProgress;
                    True(start < .5 ? next < start : next > start, "朝同一端连续收势");
                    start = next;
                }
                Tick();
                Eq(DailyGesture.HeadTilt, b.DailyPose!.Value.Kind, "继续最新点播");
            }
        });

        Run("瞄尾巴中途被拖起时清空待播动作", () =>
        {
            var b = NewBrain();
            LandOn(b, floor, world, true, 800);
            b.DailyGesturesEnabled = true;
            True(b.PlayDaily(DailyGesture.TailPeek), "主动点播");
            for (int i = 0; i < 14; i++) b.Step(50, world, CompanionMode.Quiet, true, false, set);
            True(b.PlayDaily(DailyGesture.WingStretch), "排队展翼");
            b.BeginDrag(500, 100);
            True(b.DailyPose == null, "拖起立即接管");
            b.EndDrag(world, false);
            for (int i = 0; i < 12; i++)
            {
                b.Step(50, world, CompanionMode.Quiet, false, false, set);
                True(b.DailyPose == null, "放下后无残留");
            }
        });

        Run("缺少绑定、学习中、睡觉和只够坐的窗沿均不被站姿小动作打断", () =>
        {
            var b = NewBrain();
            LandOn(b, floor, world, true, 800);
            True(!b.PlayDaily(DailyGesture.DrowsyNod), "未加载绑定");
            b.DailyGesturesEnabled = true;
            b.NotifyOneShotStarted(PetActionState.ReadBook);
            True(!b.PlayDaily(DailyGesture.TailPeek) && b.Phase == PetBehaviorPhase.Activity, "读书中");
            b.EnterSleep();
            True(!b.PlayDaily(DailyGesture.WingStretch) && b.Phase == PetBehaviorPhase.Sleep, "睡眠中");
            b.Step(16, world, CompanionMode.Quiet, true, false, set);
            b.BeginDrag(500, 180 - 208 * .785);
            b.EndDrag(new WorldSnapshot(world.WorkAreas, [floor, new PerchSurface(81, SurfaceKind.WindowTop, 300, 900, 180)]), true);
            Eq(81L, b.Body.PerchedSurfaceId, "只够坐的窗沿");
            True(!b.PlayDaily(DailyGesture.TailPeek), "不能站起");
        });

        Run("开心跳曲线：腾空 24 像素、起落连续、不穿地、结束回正", () =>
        {
            Eq(1250.0, DailyPose.DurationMs(DailyGesture.HappyHop), "时长");
            var start = new DailyPose(DailyGesture.HappyHop, 0, 1);
            Near(0, start.HopLift, 1e-9, "起始贴地");
            Near(1, start.HopScaleX, 1e-9, "起始不挤压 X");
            Near(1, start.HopScaleY, 1e-9, "起始不挤压 Y");
            var end = new DailyPose(DailyGesture.HappyHop, 1.249, 1);
            Near(0, end.HopLift, 1e-9, "收尾贴地");
            Near(1, end.HopScaleX, 1e-9, "收尾回正 X");
            Near(1, end.HopScaleY, 1e-9, "收尾回正 Y");
            double prevLift = 0, prevX = 1, prevY = 1, peak = 0, highY = 1, lowY = 1;
            for (int ms = 1; ms <= 1250; ms++)
            {
                var p = new DailyPose(DailyGesture.HappyHop, ms / 1000.0, 1);
                True(p.HopLift >= 0, $"腾空高度不能为负 {ms}");
                True(Math.Abs(p.HopLift - prevLift) < .25, $"腾空曲线连续 {ms}");
                True(Math.Abs(p.HopScaleY - prevY) < .01 && Math.Abs(p.HopScaleX - prevX) < .01, $"挤压曲线连续 {ms}");
                prevLift = p.HopLift; prevX = p.HopScaleX; prevY = p.HopScaleY;
                peak = Math.Max(peak, p.HopLift); highY = Math.Max(highY, p.HopScaleY); lowY = Math.Min(lowY, p.HopScaleY);
            }
            Near(DailyPose.HopHeightPx, peak, .05, "跳起高度");
            True(highY > 1.05, "起跳拉伸");
            True(lowY < .90, "蓄力或落地压扁");
            var crouch = new DailyPose(DailyGesture.HappyHop, .14, 1);
            True(crouch.HopScaleY < .90 && crouch.HopLift == 0, "蓄力时压扁不离地");
            var land = new DailyPose(DailyGesture.HappyHop, .69, 1);
            True(land.HopScaleY < .90 && land.HopLift == 0, "落地时压扁");
            var other = new DailyPose(DailyGesture.HeadTilt, .4, 1);
            Eq(0.0, other.HopLift, "其他动作不离地");
            Eq(1.0, other.HopScaleY, "其他动作不挤压");
            var half = new DailyPose(DailyGesture.HappyHop, .14, .5);
            Near(1 + (crouch.HopScaleY - 1) / 2, half.HopScaleY, 1e-9, "收势按强度衰减");
        });
    }

    private static void RunMicroRoutineTests(CharacterManifest manifest)
    {
        var world = MakeSingleWorld(out var floor, out var edge);
        AutonomousPetBrain Ready(PerchSurface surface, params double[] draws)
        {
            // 构造、落地、设置频率各抽一次间隔，随后才是自主选择和小动作。
            var brain = NewBrain(new ScriptedRandom([0, 0, 0, .. draws]));
            LandOn(brain, surface, world, true, 650, CompanionMode.Lively);
            brain.DailyGesturesEnabled = true;
            brain.SetFrequency(ActivityFrequency.VeryEnergetic);
            return brain;
        }

        BehaviorStepResult Advance(AutonomousPetBrain b, IReadOnlySet<PetActionState> set, int ms,
            WorldSnapshot? scene = null, CompanionMode mode = CompanionMode.Lively)
        {
            BehaviorStepResult result = default;
            for (; ms > 0; ms -= 50)
                result = b.Step(Math.Min(50, ms), scene ?? world, mode, true, false, set);
            return result;
        }

        var reading = AnimSet(PetActionState.Idle, PetActionState.ReadBook);
        AutonomousPetBrain Reading()
        {
            var b = Ready(floor);
            Eq(PetActionState.ReadBook, Advance(b, reading, 3000).RequestedAnimation, "自主读书");
            return b;
        }

        Run("短片段：地面读完书和窗沿合上电脑都先站稳，再舒展或理袖口", () =>
        {
            foreach (var (surface, study, draw, expected) in new[]
            {
                (floor, PetActionState.ReadBook, 0.0, DailyGesture.BodyStretch),
                // 窗沿晃腿占前 48 份，学习占接下来 20 份。
                (edge, PetActionState.Coding, .52, DailyGesture.CuffTidy)
            })
            {
                var b = Ready(surface, draw);
                var set = AnimSet(PetActionState.Idle, study, PetActionState.SitDangle);
                var player = new SpriteTimelinePlayer(manifest);
                player.OneShotCompleted += _ => b.NotifyOneShotCompleted();
                void Tick()
                {
                    player.Advance(50);
                    var step = b.Step(50, world, CompanionMode.Lively, true, false, set);
                    if (step.RequestedAnimation is { } action) player.Play(action, step.RestartAnimation);
                }
                for (int i = 0; i < 60; i++) Tick();
                Eq(study, player.CurrentState, "自主开始学习");
                for (int i = 0; i < 360 && b.Phase == PetBehaviorPhase.Activity; i++) Tick();
                if (surface == edge)
                {
                    Eq(PetBehaviorPhase.Sit, b.Phase, "保留收腿过渡");
                    for (int i = 0; i < 8 && b.Phase == PetBehaviorPhase.Sit; i++) Tick();
                }
                Eq(PetBehaviorPhase.Idle, b.Phase, "已经站稳");
                for (int i = 0; i < 6; i++) Tick();
                Eq(PetBehaviorPhase.Idle, b.Phase, "留出短暂停顿");
                for (int i = 0; i < 18 && b.DailyPose == null; i++) Tick();
                Eq(expected, b.DailyPose?.Kind, "在下次自主决策前衔接一次");
                for (int i = 0; i < 80; i++) Tick();
                Eq(PetBehaviorPhase.Idle, b.Phase, "舒展结束，回到正常待机");
            }
        });

        Run("短片段：未抽中学习后续时，原有间隔和下一次小动作的随机顺序不变", () =>
        {
            var b = Ready(floor, .25, .5, 0, .68); // 14 个日常动作里 .68 落在理袖口（新增挥手后顺移）
            Eq(PetActionState.ReadBook, Advance(b, reading, 3000).RequestedAnimation, "选中单发阅读");
            b.NotifyOneShotCompleted();
            Eq(PetBehaviorPhase.Idle, Advance(b, reading, 1500).Phase, "没有额外动作");
            Eq(PetBehaviorPhase.Idle, Advance(b, reading, 2999).Phase, "原间隔为 4500ms");
            Advance(b, reading, 1);
            Eq(DailyGesture.CuffTidy, b.DailyPose?.Kind, "下一次按原序列抽到理袖口");
        });

        Run("短片段：学习收尾避开上次小动作，仍保留读书和编程交替", () =>
        {
            var b = Ready(floor);
            var both = AnimSet(PetActionState.Idle, PetActionState.ReadBook, PetActionState.Coding);
            True(b.PlayDaily(DailyGesture.BodyStretch), "先点播伸懒腰");
            Advance(b, both, 3650);
            Eq(PetActionState.Coding, Advance(b, both, 3000).RequestedAnimation, "先编程");
            b.NotifyOneShotCompleted();
            Advance(b, both, 1000);
            Eq(DailyGesture.CuffTidy, b.DailyPose?.Kind, "不重复上一次的伸懒腰");
            for (int i = 0; i < 65 && b.DailyPose != null; i++) Advance(b, both, 50);
            Eq(PetActionState.ReadBook, Advance(b, both, 3000).RequestedAnimation, "编程后轮到读书");
        });

        Run("短片段：学习中摸头、只做回弹或短暂切安静都保留阅读，撤掉后续", () =>
        {
            foreach (string interrupt in new[] { "摸头", "仅回弹", "切安静" })
            {
                var b = Reading();
                if (interrupt == "仅回弹") b.Personality.Pat(1000);
                b.HoldingPose = interrupt == "摸头";
                var mode = interrupt == "切安静" ? CompanionMode.Quiet : CompanionMode.Lively;
                Eq(PetBehaviorPhase.Activity, Advance(b, reading, 50, mode: mode).Phase, interrupt);
                b.HoldingPose = false;
                Advance(b, reading, 100);
                b.NotifyOneShotCompleted();
                Eq(PetBehaviorPhase.Idle, Advance(b, reading, 1500).Phase, $"恢复后不补播 · {interrupt}");
            }
        });

        Run("短片段：停顿中拖放、点播、哄睡或切模式，恢复时没有遗留动作", () =>
        {
            foreach (string interrupt in new[] { "拖放", "摸头", "点播表情", "点播日常", "点播学习", "手动飞行", "睡醒", "原地", "安静" })
            {
                var b = Reading();
                b.NotifyOneShotCompleted();
                Eq(PetBehaviorPhase.Idle, Advance(b, reading, 200).Phase, "站立停顿");
                switch (interrupt)
                {
                    case "拖放":
                        b.BeginDrag(b.Body.Left, b.Body.Top);
                        b.EndDrag(world, true); // 在两帧之间完成拖放
                        break;
                    case "摸头":
                        b.HoldingPose = true;
                        b.HoldingPose = false;
                        break;
                    case "点播表情":
                        b.NotifyOneShotStarted(PetActionState.Wave);
                        Eq(PetActionState.Wave, Advance(b, reading, 50).RequestedAnimation, "手动挥手");
                        b.NotifyOneShotCompleted();
                        break;
                    case "点播日常":
                        True(b.PlayDaily(DailyGesture.HeadTilt), "可以点播歪头");
                        Advance(b, reading, 2350);
                        break;
                    case "点播学习":
                        b.NotifyOneShotStarted(PetActionState.ReadBook);
                        Advance(b, reading, 400);
                        b.NotifyOneShotCompleted();
                        break;
                    case "手动飞行":
                        LandOn(b, edge, world, true, 650, CompanionMode.Lively);
                        break;
                    case "睡醒":
                        b.EnterSleep();
                        Eq(PetBehaviorPhase.Sleep, Advance(b, reading, 600).Phase, "遵从手动哄睡");
                        b.WakeUp();
                        break;
                    case "原地":
                        b.SetParkingMode(ParkingMode.StandInPlace, world, true);
                        b.SetParkingMode(ParkingMode.FreeHover, world, true);
                        break;
                    case "安静":
                        Advance(b, reading, 50, mode: CompanionMode.Quiet);
                        break;
                }
                Eq(PetBehaviorPhase.Idle, Advance(b, reading, 1500).Phase, $"等待正常活动间隔 · {interrupt}");
            }
        });

        var seated = AnimSet(PetActionState.Idle, PetActionState.ReadBook, PetActionState.SitDangle);
        var low = new WorldSnapshot(world.WorkAreas, [floor, edge with { TopY = 180 }]);
        Run("短片段：仅够坐的窗沿可以学习，留在低处或中途恢复净空都不跟站姿动作", () =>
        {
            foreach (var finish in new[] { low, world })
            {
                var b = Ready(edge);
                Eq(PetActionState.ReadBook, Advance(b, seated, 3000, low).RequestedAnimation, "低窗沿可阅读");
                Advance(b, seated, 400, finish);
                b.NotifyOneShotCompleted();
                for (int i = 0; i < 35; i++)
                {
                    var step = Advance(b, seated, 50, finish);
                    True(b.DailyPose == null && step.Phase is PetBehaviorPhase.Sit or PetBehaviorPhase.Idle, "不追加舒展");
                    if (finish == low) True(!b.CanPlayDaily && step.RequestedAnimation != PetActionState.Idle, "保持坐姿");
                }
            }
        });

        Run("短片段：原地站立可在宽窗沿舒展，收腿时关窗、缩放解绑或变低则作废", () =>
        {
            var closed = new WorldSnapshot(world.WorkAreas, [floor]);
            foreach (string change in new[] { "无变化", "关窗", "缩放解绑", "变低又恢复" })
            {
                var b = Ready(edge);
                b.SetParkingMode(ParkingMode.StandInPlace, world, true);
                Eq(PetBehaviorPhase.Activity, Advance(b, reading, 3000).Phase, "原地阅读");
                Advance(b, seated, 400);
                b.NotifyOneShotCompleted();
                Eq(PetBehaviorPhase.Sit, b.Phase, "窗沿收腿");
                if (change == "缩放解绑")
                    b.SyncBodyGeometry(b.Body.Left, b.Body.Top, 192, 208, closed, true);
                var scene = change == "关窗" ? closed : change == "变低又恢复" ? low : world;
                Advance(b, seated, 400, scene);
                if (change == "变低又恢复") True(!b.CanPlayDaily, "净空不足只能坐");
                Advance(b, seated, 1300);
                if (change == "无变化") Eq(DailyGesture.BodyStretch, b.DailyPose?.Kind, "原地舒展");
                else Eq(PetBehaviorPhase.Idle, b.Phase, $"不在新位置补播 · {change}");
            }
        });

        var sleepy = AnimSet(PetActionState.Idle, PetActionState.Yawn, PetActionState.CurlUp, PetActionState.Sleep);
        Run("短片段：夜间点头或揉眼后只接一次哈欠，冷却中不再接，也不入睡", () =>
        {
            foreach (bool nod in new[] { true, false })
            {
                var first = nod ? DailyGesture.DrowsyNod : DailyGesture.EyeRub;
                var second = nod ? DailyGesture.EyeRub : DailyGesture.DrowsyNod;
                var b = Ready(floor, 0, nod ? .15 : .95, 0, 0, nod ? .95 : .15);
                b.Personality.Update(new PetSettings(), 1, 0);
                Advance(b, sleepy, 3000);
                Eq(first, b.DailyPose?.Kind, "自主困倦动作");
                Advance(b, sleepy, (int)DailyPose.DurationMs(first));
                Eq(PetBehaviorPhase.Idle, b.Phase, "先收势");
                var yawn = Advance(b, sleepy, 500);
                Eq(PetActionState.Yawn, yawn.RequestedAnimation, "柔和衔接哈欠");
                Eq(PetBehaviorPhase.Emote, yawn.Phase, "哈欠是独立表情");
                b.NotifyOneShotCompleted();
                Eq(PetBehaviorPhase.Idle, b.Phase, "打完哈欠不蜷尾");
                Advance(b, sleepy, 3000);
                Eq(second, b.DailyPose?.Kind, "下次仍可选另一种困倦动作");
                for (int ms = 3000; ms < 89900; ms += 100)
                {
                    var step = b.Step(100, world, CompanionMode.Lively, true, false, sleepy);
                    True(step.Phase != PetBehaviorPhase.Sleep &&
                        step.RequestedAnimation is not (PetActionState.Yawn or PetActionState.CurlUp or PetActionState.Sleep),
                        "冷却期既不重复哈欠也不自行睡下");
                }
            }
        });

        Run("短片段：点头单发、白天、困意消退、哈欠缺图或中途点播均不补哈欠", () =>
        {
            var noYawn = AnimSet(PetActionState.Idle);
            foreach (string reason in new[] { "单发", "白天", "天亮", "缺图", "临时缺图", "手动点头", "改点歪头" })
            {
                var b = Ready(floor, reason == "单发" ? .4 : 0, .2);
                var settings = new PetSettings();
                b.Personality.Update(settings, reason == "白天" ? 12 : 1, 0);
                if (reason == "手动点头") True(b.PlayDaily(DailyGesture.DrowsyNod), "点播成功");
                else Advance(b, reason == "缺图" ? noYawn : sleepy, 3000);
                Eq(DailyGesture.DrowsyNod, b.DailyPose?.Kind, reason);
                if (reason == "改点歪头") True(b.PlayDaily(DailyGesture.HeadTilt), "手动接管");
                if (reason == "天亮") b.Personality.Update(settings, 6, 1000);
                Advance(b, reason == "临时缺图" ? noYawn : sleepy, 50);
                b.Personality.Update(settings, 1, 2000);
                Eq(PetBehaviorPhase.Idle, Advance(b, sleepy, 4200).Phase, $"仍是单发 · {reason}");
            }
        });

        var walking = AnimSet(PetActionState.Idle, PetActionState.RunLeft, PetActionState.RunRight);
        Run("短片段：散步到终点、回正、停稳才有微动作，结束后等完整活动间隔", () =>
        {
            foreach (var (surface, recorded, draw, expected) in new[]
            {
                (floor, false, .00, DailyGesture.TailSway),
                (edge, true, .05, DailyGesture.WingFlick),
                (floor, true, .09, DailyGesture.HeadTilt)
            })
            {
                var b = Ready(surface, draw, 0, .9);
                b.RecordedWalkEnabled = recorded;
                Eq(PetBehaviorPhase.Walk, Advance(b, walking, 3000).Phase, "自主散步");
                bool returning = false;
                for (int i = 0; i < 200 && b.Phase == PetBehaviorPhase.Walk; i++)
                {
                    if (b.WalkRemaining < .01 && b.RecordedWalkFrame != null) returning = true;
                    Advance(b, walking, 50);
                }
                True(!recorded || returning, "录制步态走完回正段");
                Near(810, b.Body.CenterX, .01, "向右走到目标");
                Eq(PetBehaviorPhase.Idle, Advance(b, walking, 450).Phase, "先站稳");
                Advance(b, walking, 50);
                Eq(expected, b.DailyPose?.Kind, "跟随步态的小动作");
                Advance(b, walking, (int)DailyPose.DurationMs(expected));
                Eq(PetBehaviorPhase.Idle, Advance(b, walking, 2999).Phase, "结束后等满间隔");
                Near(810, b.Body.CenterX, .01, "收势不移位");
                Eq(PetBehaviorPhase.Walk, Advance(b, walking, 1).Phase, "到点按去重规则正常选择");
            }
        });

        Run("短片段：散步单发、窄窗沿、停步后变窄或中途切安静都不追加动作", () =>
        {
            var narrow = new WorldSnapshot(world.WorkAreas, [floor, edge with { Right = 580 }]);
            foreach (string reason in new[] { "窄窗沿", "临时变窄", "安静", "单发" })
            {
                var b = Ready(edge, reason == "单发" ? .3 : 0);
                var scene = reason == "窄窗沿" ? narrow : world;
                if (scene == narrow) b.SyncBodyGeometry(490 - 96, b.Body.Top, 192, 208, scene, true);
                Eq(PetBehaviorPhase.Walk, Advance(b, walking, 3000, scene).Phase, "先有合法散步");
                if (reason == "安静") Advance(b, walking, 50, mode: CompanionMode.Quiet);
                for (int i = 0; i < 100 && b.Phase == PetBehaviorPhase.Walk; i++) Advance(b, walking, 50, scene);
                Eq(PetBehaviorPhase.Idle, b.Phase, "停稳");
                if (reason == "临时变窄") Advance(b, walking, 50, narrow);
                Eq(edge.SurfaceId, b.Body.PerchedSurfaceId, "仍在原窗沿");
                Eq(PetBehaviorPhase.Idle, Advance(b, walking, 800).Phase, reason);
            }
        });

        Run("短片段：地面缩短迫使提前停步，不当作走到目标", () =>
        {
            var b = Ready(floor, 0, 0, .9);
            Eq(PetBehaviorPhase.Walk, Advance(b, walking, 3000).Phase, "开始向右散步");
            var limited = new WorldSnapshot(world.WorkAreas, [floor with { Right = 710 }]);
            Advance(b, walking, 1500, limited);
            Near(710, b.Body.CenterX, .01, "在原目标之前停步");
            Eq(PetBehaviorPhase.Idle, b.Phase, "被迫中止不追加动作");
        });
    }

    private static void RunReliabilityTests(CharacterManifest manifest)
    {
        var world = MakeSingleWorld(out var floor, out var edge);
        var set = manifest.Animations.Keys.ToHashSet();

        Run("T5 飞行中连地面快照也消失，结束改道且不反复落地失足", () =>
        {
            foreach (var empty in new[] { new WorldSnapshot(world.WorkAreas, []), new WorldSnapshot([], []) })
            {
                var b = NewBrain(new Random(5));
                b.ForceFlyTo(edge, 650);
                b.Step(50, world, CompanionMode.Quiet, true, false, set);
                for (int ms = 0; ms < 8000; ms += 50)
                {
                    var step = b.Step(50, empty, CompanionMode.Quiet, true, false, set);
                    if (ms >= 4000)
                        Eq(PetBehaviorPhase.Idle, step.Phase, $"空快照 {ms}ms 应已停稳");
                }
                True(b.Body.PerchedSurfaceId == null, "不绑定不存在的平台");
            }
        });

        Run("T5 坠落中失去所有平台，不反复绑定虚构地面", () =>
        {
            var b = NewBrain(new Random(5));
            b.BeginDrag(420, 50);
            b.UpdateDrag(420, 60, 0, 440);
            b.EndDrag(world, true);
            var empty = new WorldSnapshot(world.WorkAreas, []);
            for (int ms = 0; ms < 10000; ms += 50)
            {
                var step = b.Step(50, empty, CompanionMode.Quiet, true, false, set);
                if (ms > 7000) Eq(PetBehaviorPhase.Idle, step.Phase, "不得循环失足");
            }
        });

        Run("T5 飞行目标连续消失，不能反复重置改道时间", () =>
        {
            var b = NewBrain(new Random(5));
            b.ForceFlyTo(edge, 650);
            for (int ms = 0; ms < 7000; ms += 50)
            {
                var transient = new WorldSnapshot(world.WorkAreas, [edge with { SurfaceId = ms + 10 }]);
                var step = b.Step(50, transient, CompanionMode.Quiet, true, false, set);
                if (ms >= 6000) Eq(PetBehaviorPhase.Idle, step.Phase, "失去目标和地面后就地停放");
            }
        });

        Run("T5 双向散步跨过 32px 的工作区缝隙，逐帧前进并按时收步", () =>
        {
            var left = floor with { Right = 1000 };
            var right = floor with { SurfaceId = -2, Left = 1032 };
            var gap = new WorldSnapshot([new(0, 0, 1000, 1040), new(1032, 0, 1920, 1040)], [left, right]);
            foreach (int dir in new[] { -1, 1 })
            {
                var b = NewBrain(new ScriptedRandom(0, 0, 0, 0, 0, dir > 0 ? .8 : 0));
                b.RecordedWalkEnabled = true;
                LandOn(b, dir > 0 ? left : right, gap, true, 1016 - dir * 60);
                b.SetFrequency(ActivityFrequency.VeryEnergetic);
                var walk = AnimSet(PetActionState.RunLeft, PetActionState.RunRight);
                BehaviorStepResult Tick() => b.Step(20, gap, CompanionMode.Lively, true, false, walk);
                for (int i = 0; i < 150; i++) Tick();
                Eq(PetBehaviorPhase.Walk, b.Phase, "开始跨屏散步");
                for (int i = 0; i < 500 && b.Phase == PetBehaviorPhase.Walk; i++)
                {
                    double x = b.Body.CenterX;
                    Tick();
                    True((b.Body.CenterX - x) * dir is >= 0 and < 5, "缝隙中不回跳和瞬移");
                }
                Eq(PetBehaviorPhase.Idle, b.Phase, "十秒内结束，不能在屏幕边界来回切换");
                Eq(dir > 0 ? right.SurfaceId : left.SurfaceId, b.Body.PerchedSurfaceId, "跨到相邻地面");
            }
        });

        Run("T5 关窗、瞬间横移或缩窄到脚下无支撑，从上帧可见位置解绑", () =>
        {
            foreach (var changed in new[] {
                edge with { Left = 1760, Right = 1920 }, // 只剩比角色窄的可见片段
                edge with { Left = 1400, Right = 1900 }, // 同一个句柄，整段跳到远处
                edge with { Left = 440, Right = 610, TopY = 480 } })
            foreach (var parking in Enum.GetValues<ParkingMode>())
            {
                var b = NewBrain(new Random(5));
                LandOn(b, edge, world, true, 860);
                b.SetParkingMode(parking, world, true);
                b.EnterSleep();
                var before = b.Step(16, world, CompanionMode.Quiet, true, false, set);
                var next = b.Step(16, new WorldSnapshot(world.WorkAreas, [floor, changed]),
                    CompanionMode.Quiet, true, false, set);
                Near(before.Left, next.Left, .01, "脱离时不被带走");
                Near(before.Top, next.Top, 1, "从上一帧高度开始");
                Eq(parking == ParkingMode.StandInPlace ? PetBehaviorPhase.Sleep : PetBehaviorPhase.Fall,
                    next.Phase, "按停放方式恢复");
                True(next.PerchedSurfaceId == null, "脱离原窗沿");
            }
        });

        Run("T5 从左侧裁窄但脚下仍有窗沿，不能视作整窗平移", () =>
        {
            var b = NewBrain(new Random(5));
            LandOn(b, edge, world, true, 810);
            var narrow = new WorldSnapshot(world.WorkAreas, [floor, edge with { Left = 740 }]);
            var step = b.Step(16, narrow, CompanionMode.Quiet, true, false, set);
            Eq(edge.SurfaceId, step.PerchedSurfaceId, "仍有支撑");
            Near(810, b.Body.CenterX, .01, "保留脚下位置");
        });

        Run("T5 临着陆时目标突然移到屏幕另一端，不能一帧横跨桌面", () =>
        {
            var b = NewBrain(new Random(5));
            LandOn(b, floor, world, true, 650);
            b.ForceFlyTo(edge, 650);
            for (int ms = 0; ms < 1240; ms += 20)
                b.Step(20, world, CompanionMode.Quiet, true, false, set);
            var jumped = new WorldSnapshot(world.WorkAreas,
                [floor, edge with { Left = 1400, Right = 1900 }]);
            for (int ms = 0; ms < 5000; ms += 20)
            {
                var before = b.Body;
                var step = b.Step(20, jumped, CompanionMode.Quiet, true, false, set);
                True(Math.Abs(step.Left - before.Left) < 32 && Math.Abs(step.Top - before.Top) < 32,
                    $"改道突跳 {step.Left - before.Left:F1}, {step.Top - before.Top:F1}");
            }
            Eq(PetBehaviorPhase.Idle, b.Phase, "限时停稳");
            True(b.Body.PerchedSurfaceId.HasValue, "落在真实平台");
        });

        Run("T5 无效落点、窗沿和工作区不能污染飞行坐标与时长", () =>
        {
            foreach (double bad in new[] { double.NaN, double.NegativeInfinity, double.PositiveInfinity })
            {
                var b = NewBrain(new Random(5));
                LandOn(b, floor, world, true, 650);
                b.ForceFlyTo(edge, bad);
                var step = b.Step(20, world, CompanionMode.Quiet, true, false, set);
                True(double.IsFinite(step.Left + step.Top + step.VelocityX + step.VelocityY),
                    $"非法目标中心 {bad}");
                b.ForceFlyTo(edge, 650);
                var invalid = new WorldSnapshot([new(0, bad, 1600, 900), .. world.WorkAreas],
                    [floor, edge with { Left = bad }]);
                for (int ms = 0; ms < 6000; ms += 20)
                {
                    step = b.Step(20, invalid, CompanionMode.Quiet, true, false, set);
                    True(double.IsFinite(step.Left + step.Top + step.VelocityX + step.VelocityY),
                        $"异常快照 {bad}，第 {ms}ms");
                }
                Eq(PetBehaviorPhase.Idle, b.Phase, "脱离异常目标");
                Eq(floor.SurfaceId, b.Body.PerchedSurfaceId, "改道正常地面");
            }
        });

        Run("T5 甩手下落恰好穿过双屏缝隙时，不穿透整个桌面底边", () =>
        {
            var gap = new WorldSnapshot([new(0, 0, 1000, 1040), new(1032, 0, 1920, 1040)],
                [floor with { Right = 1000 }, floor with { SurfaceId = -2, Left = 1032 }]);
            var b = NewBrain(new Random(5));
            double top = 965 - 208 * AutonomousPetBrain.FootRatio;
            b.BeginDrag(808, top);
            b.UpdateDrag(808, top, 900, 600);
            b.EndDrag(gap, true);
            for (int ms = 0; ms < 2000; ms += 20)
            {
                b.Step(20, gap, CompanionMode.Quiet, true, false, set);
                True(b.Body.FootY <= 1040.01, $"缝隙处脚底越界 {b.Body.FootY:F2}");
            }
            True(b.Body.PerchedSurfaceId.HasValue, "吸附到缝隙边缘");
        });

        Run("T5 没有可用平台时在桌面底边甩手，不能先飞出屏幕再弹回来", () =>
        {
            var empty = new WorldSnapshot(world.WorkAreas, []);
            var b = NewBrain(new Random(5));
            double top = floor.TopY - 208 * AutonomousPetBrain.FootRatio;
            b.BeginDrag(600, top);
            b.UpdateDrag(600, top, 0, 900);
            b.EndDrag(empty, true);
            for (int ms = 0; ms < 1500; ms += 20)
            {
                b.Step(20, empty, CompanionMode.Quiet, true, false, set);
                True(b.Body.FootY <= 1040.01, $"无平台时越界 {b.Body.FootY:F2}");
            }
            Eq(PetBehaviorPhase.Idle, b.Phase, "停稳");
        });

        Run("T5 同一帧缩放与窗沿突移，尺寸同步不能绕过支撑检查", () =>
        {
            var b = NewBrain(new Random(5));
            LandOn(b, edge, world, true, 650);
            var changed = new WorldSnapshot(world.WorkAreas, [floor, edge with { Left = 1400, Right = 1900 }]);
            b.SyncBodyGeometry(650 - 144, 500 - 312 * AutonomousPetBrain.FootRatio, 288, 312, changed, true);
            Near(650, b.Body.CenterX, .01, "不吸到远处窗沿");
            Eq(PetBehaviorPhase.Fall, b.Phase, "恢复失足保护");
        });

        Run("T5 在连续双屏接缝甩手，不先挪动半个身位", () =>
        {
            var adjacent = new WorldSnapshot([new(0, 0, 1000, 1040), new(1000, 0, 1920, 1040)],
                [floor with { Right = 1000 }, floor with { SurfaceId = -2, Left = 1000 }]);
            var b = NewBrain(new Random(5));
            b.BeginDrag(904, 300);
            b.UpdateDrag(904, 300, 600, 0);
            b.EndDrag(adjacent, true);
            Near(1000, b.Body.CenterX, .01, "甩手的起点仍是屏幕接缝");
            b.Step(20, adjacent, CompanionMode.Quiet, true, false, set);
            True(b.Body.CenterX is > 1000 and <= 1012, "只叠加一帧惯性");
        });

        Run("T5 松手吸附后首帧已重新起飞或失足，不把旧落地冲击带入新阶段", () =>
        {
            foreach (bool fly in new[] { true, false })
            {
                var b = NewBrain(new Random(5));
                double top = edge.TopY - 208 * AutonomousPetBrain.FootRatio;
                b.BeginDrag(540, top);
                b.UpdateDrag(540, top, 230, 250);
                b.EndDrag(world, true);
                if (fly) b.ForceFlyTo(floor, 1300);
                var step = b.Step(20, world, CompanionMode.Quiet, false, false, set);
                Eq(fly ? PetBehaviorPhase.Fly : PetBehaviorPhase.Fall, step.Phase, "已离开窗沿");
                True(!step.JustLanded, "已被抢占的落地不再触发回弹");
                Near(b.Body.VelocityY, step.VelocityY, .01, "使用当前速度");
            }
        });

        Run("T5 屏幕边缘高速甩手，接住前身体不能完全飞出桌面", () =>
        {
            foreach (int dir in new[] { 1, -1 })
            {
                var b = NewBrain(new Random(5));
                double left = dir > 0 ? 1728 : 0;
                b.BeginDrag(left, 0);
                b.UpdateDrag(left, 0, dir * 900, -900);
                b.EndDrag(world, true);
                for (int ms = 0; ms < 12000; ms += 20)
                {
                    var s = b.Step(20, world, CompanionMode.Quiet, false, false, set);
                    True(b.Body.CenterX is >= 0 and <= 1920 && s.Top >= 0 && b.Body.FootY <= 1040.01,
                        $"甩出 {ms}ms，中心 {b.Body.CenterX:F1} 顶边 {s.Top:F1}");
                }
                Eq(floor.SurfaceId, b.Body.PerchedSurfaceId, "最终落到地面");
            }
        });
    }

    // 复用主窗的先后顺序。输入先改变行为，时间轴完成回调先于 Step，最后才切换动作。
    private sealed class PetSimulation
    {
        public readonly AutonomousPetBrain Brain;
        public readonly SpriteTimelinePlayer Player;
        public readonly PetSettings Settings;
        public readonly List<PetActionState> Completed = [];
        public WorldSnapshot World;
        public PetBehaviorPhase BeforeStep;
        private readonly HashSet<PetActionState> _animations;

        public PetSimulation(CharacterManifest manifest, WorldSnapshot world, PerchSurface start,
            ParkingMode parking = ParkingMode.FreeHover, int seed = 5)
        {
            World = world;
            Settings = new PetSettings { Parking = parking, Mode = CompanionMode.Quiet };
            _animations = manifest.Animations.Keys.ToHashSet();
            Brain = new AutonomousPetBrain((start.Left + start.Right) / 2 - 96,
                start.TopY - 208 * AutonomousPetBrain.FootRatio, 192, 208, new Random(seed))
            {
                DailyGesturesEnabled = true,
                RecordedWalkEnabled = true,
                FlightPreparationMs = manifest.Animations[PetActionState.Fly].TakeoffFrames!
                    .Take(5).Sum(f => f.DurationMs)
            };
            Brain.RestoreParking(Settings, world, _animations);
            Player = new SpriteTimelinePlayer(manifest);
            Player.OneShotCompleted += state =>
            {
                if (state == PetActionState.Blink) return;
                Completed.Add(state);
                Brain.NotifyOneShotCompleted();
            };
        }

        public void Play(PetActionState action)
        {
            if (Brain.Phase == PetBehaviorPhase.Sleep) Brain.WakeUp();
            Brain.NotifyOneShotStarted(action);
            if (Brain.Phase is PetBehaviorPhase.Emote or PetBehaviorPhase.Activity && Player.CurrentState == action)
                Player.Play(action, restartIfSame: true);
        }

        public void Grab()
        {
            Player.CancelHeadPat();
            var pose = Brain.Step(0, World, Settings.Mode, Settings.WindowPerchEnabled);
            Brain.BeginDrag(pose.Left, pose.Top);
        }

        public void SwitchParking()
        {
            Settings.Parking = Settings.Parking == ParkingMode.FreeHover
                ? ParkingMode.StandInPlace : ParkingMode.FreeHover;
            Brain.SetParkingMode(Settings.Parking, World, Settings.WindowPerchEnabled);
        }

        public BehaviorStepResult Tick(int dt = 20)
        {
            if (Brain.ShouldAdvanceTimeline(Player.CurrentState)) Player.Advance(dt);
            Brain.HoldingPose = Player.Patting;
            BeforeStep = Brain.Phase;
            var step = Brain.Step(dt, World, Settings.Mode, Settings.WindowPerchEnabled,
                Settings.ActiveFlightPreference, _animations);
            if (step.RequestedAnimation is { } action)
            {
                bool opening = step.Phase is PetBehaviorPhase.Fly or PetBehaviorPhase.Dragged &&
                    Player.CurrentState is PetActionState.Idle or PetActionState.Blink;
                Player.Play(action, step.RestartAnimation);
                if (opening) Player.OpenWings();
            }
            return step;
        }

        public void Advance(int ms)
        {
            for (; ms > 0; ms -= 20) Tick(Math.Min(20, ms));
        }
    }

    private static void RunInterruptionTests(CharacterManifest manifest)
    {
        var world = MakeSingleWorld(out var floor, out var edge);
        Run("T5 尺寸同步碰上关窗，沿用正常失去窗沿的处理，不丢睡眠和坐姿", () =>
        {
            foreach (var mode in Enum.GetValues<ParkingMode>())
            foreach (var phase in new[] { PetBehaviorPhase.Idle, PetBehaviorPhase.Sleep, PetBehaviorPhase.Activity })
            {
                var sim = new PetSimulation(manifest, world, edge, mode);
                if (phase == PetBehaviorPhase.Sleep) sim.Brain.EnterSleep();
                if (phase == PetBehaviorPhase.Activity) sim.Play(PetActionState.ReadBook);
                sim.Advance(1200);
                var last = sim.Tick();
                var body = sim.Brain.Body;
                sim.World = new WorldSnapshot(world.WorkAreas, [floor]);
                sim.Brain.SyncBodyGeometry(body.Left, body.Top, body.Width, body.Height, sim.World, true);
                var next = sim.Tick();
                Eq(mode == ParkingMode.FreeHover ? PetBehaviorPhase.Fall : phase, next.Phase, $"{mode} {phase}");
                Near(last.Top, next.Top, 1, "不能跳回站立锚点");
                True(next.PerchedSurfaceId == null, "不再跟随");
            }
        });

        Run("T5 起飞途中拖起、松手收翅、落地末格再拖起，不抢跑也不补发完成", () =>
        {
            var sim = new PetSimulation(manifest, world, edge, ParkingMode.StandInPlace);
            sim.Brain.ForceFlyTo(edge, 690);
            sim.Advance(200);
            sim.Grab();
            Eq(PetBehaviorPhase.Dragged, sim.Tick().Phase, "短途展翅时接管");
            var pose = sim.Player.CurrentFrameRef;
            sim.Brain.EndDrag(world, true);
            sim.Tick(100);
            Eq(PetActionState.Land, sim.Player.CurrentState, "松手收翅");
            Eq(pose, sim.Player.CurrentFrameRef, "收翅首格从可见翼角开始");
            for (int i = 0; i < 3; i++)
            {
                for (int ms = 0; ms < 1000 && !sim.Player.OnLastFrame; ms++) sim.Tick(1);
                Eq(PetActionState.Land, sim.Player.CurrentState, "正在收翅");
                pose = sim.Player.CurrentFrameRef;
                sim.Grab();
                sim.Tick(100);
                Eq(PetActionState.Fly, sim.Player.CurrentState, "重新抓起");
                Eq(0, sim.Completed.Count, "不能结束已取消的落地");
                Eq(pose, sim.Player.CurrentFrameRef, "接回同一翼角");
                sim.Advance(120);
                sim.Brain.EndDrag(world, true);
                sim.Tick();
            }
            sim.Advance(1500);
            True(sim.Completed.SequenceEqual([PetActionState.Land]), "只完成最后一次收翅");
            Eq(PetBehaviorPhase.Idle, sim.Brain.Phase, "最终站稳");
        });

        PetSimulation BeforeTransition(PetActionState stage, ParkingMode mode)
        {
            var sim = new PetSimulation(manifest, world, edge, mode);
            sim.Brain.EnterSleep();
            sim.Tick();
            sim.Advance(stage switch
            {
                PetActionState.Yawn => 2499,
                PetActionState.CurlUp => 2500 + 3839,
                PetActionState.Sleep => 2500 + 3840 + 14999,
                _ => 2500 + 3840 + 200
            });
            if (stage == PetActionState.Wake)
            {
                sim.Brain.WakeUp();
                sim.Tick();
                sim.Advance(3839); // 倒放 96 格蜷尾的最后 1ms
            }
            Eq(stage, sim.Player.CurrentState, "到达指定打断位置");
            sim.Completed.Clear();
            return sim;
        }

        foreach (var stage in new[] { PetActionState.Yawn, PetActionState.CurlUp, PetActionState.Sleep, PetActionState.Wake })
        Run($"T5 {stage} 末格拖起、关窗、切换停放、连续点播", () =>
        {
            foreach (var mode in Enum.GetValues<ParkingMode>())
            {
                var drag = BeforeTransition(stage, mode);
                drag.Grab();
                Eq(PetBehaviorPhase.Dragged, drag.Tick().Phase, "随时能拖起");
                Eq(0, drag.Completed.Count, "取消的睡眠过渡不能回调");
                drag.Brain.EndDrag(world, true);
                drag.Advance(1600);
                Eq(PetBehaviorPhase.Idle, drag.Brain.Phase, "松手站稳");

                var close = BeforeTransition(stage, mode);
                close.World = new WorldSnapshot(world.WorkAreas, [floor]);
                var result = close.Tick();
                True(result.PerchedSurfaceId == null, "关窗解除绑定");
                if (mode == ParkingMode.FreeHover)
                {
                    Eq(PetBehaviorPhase.Fall, result.Phase, "自由模式从原处下落");
                    close.Advance(6500);
                    Eq(floor.SurfaceId, close.Brain.Body.PerchedSurfaceId, "失足被接住");
                    Eq(PetBehaviorPhase.Idle, close.Brain.Phase, "落地后不复睡");
                }
                else if (stage != PetActionState.Wake)
                    Eq(PetBehaviorPhase.Sleep, result.Phase, "原地站立时保留睡眠");

                var changed = BeforeTransition(stage, mode);
                changed.SwitchParking();
                changed.Tick();
                if (stage == PetActionState.Wake)
                    Eq(PetActionState.Idle, changed.Player.CurrentState, "切换停放不吞掉起身进度，末格收完回待机");
                else
                {
                    changed.Advance(4000);
                    Eq(PetActionState.Sleep, changed.Player.CurrentState, "不重新打哈欠，按原进度入睡");
                }

                var replay = BeforeTransition(stage, mode);
                replay.Play(PetActionState.ReadBook);
                replay.Tick();
                replay.Advance(500);
                replay.Play(PetActionState.ReadBook);
                Eq(0, replay.Player.CurrentFrameIndex, "主动重播从头开始");
                replay.Advance(16000);
                True(replay.Completed.SequenceEqual([PetActionState.ReadBook]), "只完成最后点播的动作");
                Eq(PetBehaviorPhase.Idle, replay.Brain.Phase, "收腿并恢复待机");
            }
        });

        foreach (var study in new[] { PetActionState.ReadBook, PetActionState.Coding })
        Run($"T5 {study} 等待摸头安全帧时拖起、切安静、哄睡和重播", () =>
        {
            foreach (string input in new[] { "拖起", "安静", "哄睡", "重播" })
            {
                var sim = new PetSimulation(manifest, world, edge);
                sim.Settings.Mode = CompanionMode.Lively;
                int from = study == PetActionState.ReadBook ? 5950 : 11000;   // 转身末段 / 第二段倾身，均非安全帧
                int safeAt = study == PetActionState.ReadBook ? 6740 : 11967; // 下一段静读 / 打字的第一个安全帧
                int safeIndex = study == PetActionState.ReadBook ? 135 : 233;
                sim.Play(study);
                sim.Tick();
                sim.Advance(from);
                True(sim.Player.RequestHeadPat() && !sim.Player.Patting, "已申请，仍在等手部动作结束");
                sim.Advance(safeAt - from - 1);
                True(!sim.Player.Patting, "离安全帧还剩 1ms");
                switch (input)
                {
                    case "拖起": sim.Grab(); break;
                    case "安静": sim.Settings.Mode = CompanionMode.Quiet; break;
                    case "哄睡": sim.Brain.EnterSleep(); break;
                    case "重播": sim.Play(study); break;
                }
                sim.Tick();
                Eq(input == "安静", sim.Player.Patting, "切安静保留互动，其他输入主动接管");
                Eq(sim.Player.Patting, sim.Brain.HoldingPose, $"{input} 后不能残留旧的暂停状态");
                if (input == "拖起")
                {
                    Eq(PetBehaviorPhase.Dragged, sim.Brain.Phase, "拖起优先");
                    sim.Brain.EndDrag(world, true);
                }
                if (input == "安静")
                {
                    Eq(study, sim.Player.CurrentState, "保留学习内容");
                    Eq(safeIndex, sim.Player.CurrentFrameIndex, "在目标安全帧暂停");
                }
                sim.Advance(17000);
                Eq(input == "哄睡" ? PetBehaviorPhase.Sleep : PetBehaviorPhase.Idle, sim.Brain.Phase, input);
                Eq(input is "安静" or "重播" ? 1 : 0, sim.Completed.Count(s => s == study), "活动完成次数");
            }
        });

        Run("T5 学习或表情最后 1ms 被哄睡打断，不补发过期完成事件", () =>
        {
            foreach (var action in new[] { PetActionState.Coding, PetActionState.ReadBook, PetActionState.Wave })
            {
                var sim = new PetSimulation(manifest, world, edge);
                sim.Play(action);
                sim.Tick();
                sim.Advance(manifest.Animations[action].Frames.Sum(f => f.DurationMs) - 1);
                sim.Brain.EnterSleep();
                sim.Tick();
                Eq(0, sim.Completed.Count, $"{action} 已被中断");
                Eq(PetActionState.Yawn, sim.Player.CurrentState, "新动作生效");
            }
        });

        Run("T5 亲近状态和气泡冷却跨越长整型时钟上界，间隔仍有效", () =>
        {
            var p = new CompanionPersonality();
            var settings = new PetSettings { BubblesEnabled = true };
            long start = long.MaxValue - 1000;
            p.Pat(start);
            p.Update(settings, 8, start + 1);
            Eq(CompanionMood.Content, p.Mood, "时钟接近上界时摸头仍生效");
            True(p.TryLine(settings, CompanionMoment.Reading, start) != null, "第一次表达");
            True(p.TryLine(settings, CompanionMoment.Pat, start + 1) == null, "不因溢出连发");
            p.Update(settings, 8, unchecked(start + 90000));
            Eq(CompanionMood.Calm, p.Mood, "亲近到期");
            True(p.TryLine(settings, CompanionMoment.Pat, unchecked(start + 120000)) != null, "两分钟后回应");
            True(p.TryLine(settings, CompanionMoment.Coding, unchecked(start + 419999)) == null, "主动冷却未结束");
            True(p.TryLine(settings, CompanionMoment.Coding, unchecked(start + 420000)) != null, "七分钟后主动表达");
        });

        Run("T5 连眨等待遇到长时间禁止眨眼，倒计时停在零且恢复后只补一下", () =>
        {
            var blink = new IdleBlinkController(doubleBlinkChance: 1, random: new ScriptedRandom());
            True(blink.Tick(6000, true), "第一次眨眼");
            for (int i = 0; i < 1000; i++) blink.Tick(50, false);
            Near(0, blink.RemainingMs, 0, "等待期间不能累积负值");
            True(blink.Tick(1, true) && !blink.Tick(200, true), "恢复后没有三连眨");
        });

        Run("T5 最长 995ms 收翅遇到松手首帧卡顿也能完整播完", () =>
        {
            var sim = new PetSimulation(manifest, world, edge, ParkingMode.StandInPlace);
            sim.Grab();
            sim.Tick();
            var fly = manifest.Animations[PetActionState.Fly];
            int hover = Array.IndexOf(manifest.Animations[PetActionState.Land].LandingFrames!, 0);
            sim.Advance(fly.TakeoffFrames!.Sum(f => f.DurationMs) + fly.Frames.Take(hover).Sum(f => f.DurationMs));
            Eq(hover, sim.Player.CurrentFrameIndex, "进入最长收翅轨迹");
            sim.Brain.EndDrag(world, true);
            sim.Tick(100);
            sim.Advance(994);
            Eq(PetActionState.Land, sim.Player.CurrentState, "最后一格没有提前切断");
            sim.Tick(1);
            True(sim.Completed.SequenceEqual([PetActionState.Land]), "只由播放器自然结束一次");
        });

        Run("T5 倒计时在非整除帧步长耗尽时归零，丢失完成通知也能退出", () =>
        {
            var b = NewBrain(new ScriptedRandom());
            LandOn(b, floor, world, true, 620);
            b.SetFrequency(ActivityFrequency.VeryEnergetic);
            var actions = AnimSet(PetActionState.Think);
            BehaviorStepResult Tick() => b.Step(73, world, CompanionMode.Quiet, true, false, actions);
            for (int i = 0; i < 42; i++) Tick();
            Eq(PetBehaviorPhase.Emote, b.Phase, "已做决策");
            Near(0, b.Timers.Decision, 0, "待机倒计时");
            foreach (var action in new[] { PetActionState.Think, PetActionState.ReadBook, PetActionState.SitDangle })
            {
                b.NotifyOneShotStarted(action);
                for (int i = 0; i < 260 && b.Phase != PetBehaviorPhase.Idle; i++) Tick();
                Eq(PetBehaviorPhase.Idle, b.Phase, $"{action} 超时退出");
                var t = b.Timers;
                True(t.Emote >= 0 && t.Activity >= 0 && t.Sit >= 0, $"{action} 超时不留下负数");
            }
        });
    }

    private static void RunEightHourSimulation(CharacterManifest manifest, int seed)
    {
        const int duration = 28_800_000, dt = 20;
        var random = new Random(seed);
        var areas = new ScreenRect[] { new(0, 0, 1920, 1040), new(-1600, 80, -16, 1080) };
        var floor = new PerchSurface(-1, SurfaceKind.TaskbarFloor, 0, 1920, 1040);
        var secondary = new PerchSurface(-2, SurfaceKind.TaskbarFloor, -1600, -16, 1080);
        var windows = new PerchSurface?[]
        {
            new(1, SurfaceKind.WindowTop, 100, 920, 480),
            new(2, SurfaceKind.WindowTop, 1100, 1710, 180),
            new(3, SurfaceKind.WindowTop, -1500, -800, 650)
        };
        WorldSnapshot Snapshot() => new(areas, [floor, secondary, .. windows.OfType<PerchSurface>()]);
        var sim = new PetSimulation(manifest, Snapshot(), floor, seed: seed + 1);
        var (brain, player, settings) = (sim.Brain, sim.Player, sim.Settings);
        settings.Mode = CompanionMode.Lively;
        settings.Frequency = ActivityFrequency.VeryEnergetic;
        settings.AllowStandingFlight = settings.BubblesEnabled = true;
        brain.SetFrequency(settings);
        var motion = new MotionFeelEngine { FlightIncludesHover = true };
        var blink = new IdleBlinkController(random: new Random(seed + 2));
        var eyes = new SpriteTimelinePlayer(manifest);
        var gaze = new GazeTracker(manifest.LookDirections, manifest.NeutralFrame.ToCoord());
        var oneShotLimits = manifest.Animations.Where(pair => !pair.Value.Loop)
            .ToDictionary(pair => pair.Key, pair => pair.Value.Frames.Sum(f => f.DurationMs));
        // 叫醒时还可能倒放 96 格蜷尾（原速 40ms/格，最长 3840ms），长于清单中从熟睡叫醒的 1500ms。
        oneShotLimits[PetActionState.Wake] = 4000;

        int added = 0, closed = 0, moved = 0, narrow = 0, low = 0, jumps = 0;
        void ChangeWindow()
        {
            int i = random.Next(windows.Length);
            var area = areas[i == 2 ? 1 : 0];
            double x = area.Left + random.Next(20, (int)area.Width - 750);
            double y = area.Top + random.Next(260, 850);
            var edge = new PerchSurface(i + 1, SurfaceKind.WindowTop, x, x + 700, y);
            if (windows[i] is not { } old) added++;
            else
            {
                switch (random.Next(8))
                {
                    case 0: windows[i] = null; closed++; return;
                    case 1: edge = old with { Right = old.Left + 160 }; narrow++; break;
                    case 2: edge = old with { TopY = area.Top + 180 }; low++; break;
                    case 3: jumps++; break;
                    default:
                        double dx = Math.Clamp(old.Left + random.Next(-60, 61), area.Left, area.Right - old.Width) - old.Left;
                        edge = old with { Left = old.Left + dx, Right = old.Right + dx,
                            TopY = Math.Clamp(old.TopY + random.Next(-40, 41), area.Top + 160, area.Bottom - 80) };
                        moved++;
                        break;
                }
            }
            windows[i] = edge;
        }

        int now = 0, lastLine = -420000, lastActiveLine = -420000, lines = 0;
        void Speak(CompanionMoment moment)
        {
            if (brain.Personality.TryLine(settings, moment, now) == null) return;
            True(now - lastLine >= 120000, "气泡间隔不足两分钟");
            lastLine = now;
            lines++;
            if (moment == CompanionMoment.Pat) return;
            True(settings.Mode != CompanionMode.Quiet && now - lastActiveLine >= 420000, "主动表达违反冷却或模式");
            lastActiveLine = now;
        }

        int nextInput = 6000, releaseAt = -1, plays = 0, pats = 0, queuedPats = 0, sleeps = 0, wakes = 0;
        int drags = 0, modeChanges = 0, parkingChanges = 0, manualFlights = 0;
        int age = 0, shotMs = 0, patMs = 0;
        PetActionState[] actions = [PetActionState.ReadBook, PetActionState.Coding, PetActionState.SitDangle,
            PetActionState.Yawn, PetActionState.Wave, PetActionState.Think, PetActionState.Notify];
        void Wake()
        {
            brain.WakeUp();
            if (brain.Phase == PetBehaviorPhase.Idle) sim.Play(PetActionState.Wave);
            wakes++;
        }

        void Interact()
        {
            // 随机间隔有意长于部分动作，让超时检查也能覆盖没有用户接管的整段。
            nextInput = now + dt * random.Next(150, 1401);
            int choice = random.Next(12);
            if (choice == 0)
            {
                settings.Mode = settings.Mode == CompanionMode.Lively ? CompanionMode.Quiet : CompanionMode.Lively;
                modeChanges++;
            }
            else if (choice == 1)
            {
                sim.SwitchParking();
                parkingChanges++;
            }
            else if (choice == 2) settings.WindowPerchEnabled = !settings.WindowPerchEnabled;
            else if (choice is 3 or 4)
            {
                sim.Grab();
                drags++;
                releaseAt = now + dt * random.Next(1, 28);
            }
            else if (brain.Phase == PetBehaviorPhase.Sleep) Wake();
            else if (brain.Phase is not (PetBehaviorPhase.Fly or PetBehaviorPhase.Fall or PetBehaviorPhase.WingCatch))
            {
                if (choice == 5)
                {
                    brain.EnterSleep();
                    sleeps++;
                }
                else if (choice == 6)
                {
                    var target = sim.World.Surfaces[random.Next(settings.WindowPerchEnabled ? sim.World.Surfaces.Count : 2)];
                    brain.ForceFlyTo(target, (target.Left + target.Right) / 2);
                    manualFlights++;
                }
                else if (choice is 7 or 8 && brain.Phase is PetBehaviorPhase.Activity or PetBehaviorPhase.Idle)
                {
                    brain.Personality.Pat(now);
                    motion.TriggerPatBounce();
                    Speak(CompanionMoment.Pat);
                    if (player.RequestHeadPat() && !player.Patting) queuedPats++;
                    pats++;
                }
                else
                {
                    var action = actions[random.Next(actions.Length)];
                    sim.Play(action);
                    settings.RememberSelection(action);
                    plays++;
                    age = shotMs = patMs = 0; // 显式重播才重置同名动作的超时计时。
                }
            }
        }

        void Drag()
        {
            var target = sim.World.Surfaces[random.Next(sim.World.Surfaces.Count)];
            double x = (target.Left + target.Right - brain.Body.Width) / 2;
            double y = target.TopY - brain.Body.Height * AutonomousPetBrain.FootRatio;
            bool release = now == releaseAt;
            bool toss = release && random.Next(3) == 0;
            if (!release || toss || random.Next(4) == 0) y = random.Next(80, 740);
            brain.UpdateDrag(x, y, toss ? random.Next(-900, 901) : 0, toss ? 750 : 0);
            if (release) brain.EndDrag(sim.World, settings.WindowPerchEnabled);
        }

        int frames = 0, walks = 0, flights = 0, quietFrames = 0, standingFrames = 0;
        int quietWalks = 0, quietFlights = 0, standingWalks = 0, blinks = 0, landings = 0;
        var maximum = new int[Enum.GetValues<PetBehaviorPhase>().Length];
        PetBehaviorPhase previous = brain.Phase;
        PetActionState previousAnimation = player.CurrentState;
        void CheckFrame(BehaviorStepResult step)
        {
            var body = brain.Body;
            True(double.IsFinite(step.Left) && double.IsFinite(step.Top) &&
                double.IsFinite(step.VelocityX) && double.IsFinite(step.VelocityY) &&
                double.IsFinite(body.VelocityX) && double.IsFinite(body.VelocityY), "坐标或速度非有限值");
            True(body.CenterX is >= -1600 and <= 1920 && body.Top >= 0 && body.FootY <= 1080.01 &&
                step.Left >= -1600 - body.Width / 2 && step.Left <= 1920 - body.Width / 2 &&
                step.Top >= 0 && step.Top + body.Height * AutonomousPetBrain.FootRatio <= 1080.01, "越过虚拟桌面");
            if (step.PerchedSurfaceId is long id)
                True(sim.World.Surfaces.Any(s => s.SurfaceId == id), "仍绑定已消失的窗口");

            var t = brain.Timers;
            True(t.Decision is >= 0 and <= 120000 && t.Emote is >= 0 and <= 6000 &&
                t.Activity is >= 0 and <= 18000 && t.Sit is >= 0 and <= 16000 &&
                t.YawnCooldown is >= 0 and <= 90000 && t.Walk is >= 0 and <= 16000 &&
                t.Fall is >= 0 and <= 320 && t.FlightDuration is >= 0 and <= 2400 &&
                t.Flight >= -brain.FlightPreparationMs && t.Flight <= t.FlightDuration + dt, "计时器越界");
            True(blink.RemainingMs is >= 0 and <= 6000 && player.FrameProgress is >= 0 and < 1 &&
                player.PatElapsedMs is >= 0 and < SpriteTimelinePlayer.PatDurationMs &&
                brain.RecordedWalkFrame is null or (>= 0 and < 128), "眨眼、摸头或动画帧越界");

            if (step.Phase != previous) age = patMs = 0;
            age += dt;
            if (player.Patting) patMs += dt;
            int limit = step.Phase switch
            {
                PetBehaviorPhase.Fly => 5100, // 2400ms 航程 + 一次改道 + 蓄力和帧余量
                PetBehaviorPhase.Walk => 16000,
                PetBehaviorPhase.Emote => 6500,
                PetBehaviorPhase.Activity => 18100 + patMs,
                PetBehaviorPhase.Sit => 16100,
                PetBehaviorPhase.Fall => 320,
                PetBehaviorPhase.WingCatch => 10000,
                PetBehaviorPhase.Dragged => 600,
                _ => int.MaxValue // 悬停、待机和熟睡允许持续。
            };
            True(age <= limit && patMs <= 10000, "阶段超过退出时限");
            maximum[(int)step.Phase] = Math.Max(maximum[(int)step.Phase], age);
            if (player.CurrentState != previousAnimation || !player.IsPlayingOneShot) shotMs = 0;
            if (player.IsPlayingOneShot && !player.Patting)
            {
                shotMs += dt;
                True(shotMs <= oneShotLimits[player.CurrentState] + 2 * dt, "非循环动画超时");
            }
            if (step.Phase == PetBehaviorPhase.Sleep && age > 6500)
                Eq(PetActionState.Sleep, player.CurrentState, "入睡过渡超时");

            bool quiet = settings.Mode == CompanionMode.Quiet;
            bool standing = settings.Parking == ParkingMode.StandInPlace;
            if (quiet) quietFrames++;
            if (standing) standingFrames++;
            if (step.JustLanded) landings++;
            if (step.Phase == PetBehaviorPhase.Walk && sim.BeforeStep != PetBehaviorPhase.Walk)
            {
                walks++;
                if (quiet) quietWalks++;
                if (standing) standingWalks++;
            }
            // 手动命令在 Step 前已进入 Fly。空中转向、拖拽、失足保护都不算新起飞。
            if (step.Phase == PetBehaviorPhase.Fly && sim.BeforeStep != PetBehaviorPhase.Fly)
            {
                flights++;
                if (quiet) quietFlights++;
            }
            True(step.Phase != PetBehaviorPhase.Walk || (!quiet && !standing), "禁止移动时仍在散步");
            previous = step.Phase;
            previousAnimation = player.CurrentState;
        }

        void Animate(BehaviorStepResult step)
        {
            if (step.RequestedAnimation == PetActionState.ReadBook) Speak(CompanionMoment.Reading);
            if (step.RequestedAnimation == PetActionState.Coding) Speak(CompanionMoment.Coding);
            if (step is { Phase: PetBehaviorPhase.Emote, RequestedAnimation: PetActionState.Yawn })
                Speak(CompanionMoment.Yawn);
            bool idle = player.CurrentState == PetActionState.Idle && !player.Patting;
            bool looking = false;
            if (step.AllowGaze && idle && now % 8000 < 2400)
            {
                var result = gaze.Update(now / 20 % 600 - 300, 140, dt);
                looking = result.IsLooking;
                True(!looking || result.AngleDeg is >= 0 and < 360, "注视角度越界");
            }
            else gaze.Reset();
            if (player.CurrentState == PetActionState.SitDangle && brain.SeatTransition(player) == null)
            {
                if (eyes.IsPlayingOneShot) eyes.Advance(dt);
                if (blink.Tick(dt, !eyes.IsPlayingOneShot)) { eyes.Play(PetActionState.FlyBlink); blinks++; }
            }
            else
            {
                if (eyes.IsPlayingOneShot) eyes.Play(PetActionState.Idle);
                if (step.AllowBlink && !looking && blink.Tick(dt, idle))
                {
                    // 连眨两下时，第一下完成和第二下启动可能位于同一拍。
                    player.Play(PetActionState.Blink);
                    shotMs = 0;
                    blinks++;
                }
            }
            var phase = player.CurrentState == PetActionState.Fly && step.Phase == PetBehaviorPhase.Idle
                ? PetBehaviorPhase.Fly : step.Phase;
            var m = motion.Update(dt, phase, step.VelocityX, step.VelocityY, step.JustLanded);
            True(m.ScaleX is >= .82 and <= 1.18 && m.ScaleY is >= .82 and <= 1.18 &&
                Math.Abs(m.OffsetX) <= 20 && Math.Abs(m.OffsetY) <= 20 && Math.Abs(m.RotationDeg) <= 18,
                "微动超出范围");
        }

        try
        {
            for (; now < duration; now += dt)
            {
                // 最后 30 秒停止随机输入，必要时先叫醒，再等待已开始的动作自然结束。
                if (now == duration - 30000)
                {
                    settings.Frequency = ActivityFrequency.Relaxed;
                    brain.SetFrequency(settings);
                    if (brain.Phase == PetBehaviorPhase.Sleep) Wake();
                }
                if (now % 120 == 0)
                {
                    if (now % 1200 == 0 && now < duration - 30000)
                    {
                        ChangeWindow();
                        sim.World = Snapshot();
                    }
                    brain.UpdateClock(settings, new DateTime(2026, 12, 31, 20, 0, 0).AddMilliseconds(now), now);
                }
                if (now == nextInput && now < duration - 30000) Interact();
                if (brain.Phase == PetBehaviorPhase.Dragged) Drag();
                var step = sim.Tick(dt);
                Animate(step);
                CheckFrame(step);
                frames++;
            }
        }
        catch (Exception ex)
        {
            throw new Exception($"seed={seed} t={now}ms {brain.Phase}/{player.CurrentState} 持续{age}ms，" +
                $"位置({brain.Body.Left:F2},{brain.Body.Top:F2}) 计时{brain.Timers}，{ex.Message}", ex);
        }
        Console.WriteLine($"    模拟统计 seed={seed} {frames * dt}ms {frames}帧，窗沿增{added} 删{closed} 平移{moved} 突移{jumps} 窄{narrow} 低{low}");
        Console.WriteLine($"    模拟统计 点播{plays} 摸头{pats} 排队{queuedPats} 哄睡{sleeps} 叫醒{wakes} 拖拽{drags} 切陪伴{modeChanges} 切停放{parkingChanges} 手动飞{manualFlights}");
        Console.WriteLine($"    模拟统计 自主走{walks} 飞{flights} 落地信号{landings} 眨眼{blinks} 气泡{lines}，安静{quietFrames}帧走{quietWalks}飞{quietFlights}，原地{standingFrames}帧走{standingWalks}");
        Console.WriteLine("    模拟统计 各阶段最长连续毫秒 " + string.Join(" ", Enum.GetValues<PetBehaviorPhase>()
            .Select(phase => $"{phase}={maximum[(int)phase]}")));
        Eq(duration, frames * dt, "完整八小时");
        Eq(PetBehaviorPhase.Idle, brain.Phase, "最后一段自行收尾");
        Eq(0, quietWalks + quietFlights + standingWalks, "禁行场景零违规");
        True(quietFrames > 100000 && standingFrames > 100000 && walks > 0 && flights > 0 &&
            maximum.All(ms => ms > 0) && queuedPats > 0 && sleeps > 0 && wakes > 0 &&
            drags > 0 && manualFlights > 0 && plays > 0 && modeChanges > 0 && parkingChanges > 0 &&
            added > 0 && closed > 0 && narrow > 0 && low > 0 && jumps > 0 && moved > 0 &&
            lines > 0 && blinks > 0, "覆盖不足，检查固定种子或输入分布");
    }

    private static void RunCadenceChecks(CharacterManifest manifest)
    {
        Run("固定双屏场景模拟半小时，活动档位有明显差异，安静、禁飞和原地站立守界", () =>
        {
            var world = new WorldSnapshot(
                [new ScreenRect(0, 0, 2560, 1400), new ScreenRect(-1920, 150, 0, 1190)],
                [new PerchSurface(-1, SurfaceKind.TaskbarFloor, 0, 2560, 1400),
                 new PerchSurface(-2, SurfaceKind.TaskbarFloor, -1920, 0, 1190),
                 new PerchSurface(1, SurfaceKind.WindowTop, 250, 1100, 290),
                 new PerchSurface(2, SurfaceKind.WindowTop, 1250, 2110, 640),
                 new PerchSurface(3, SurfaceKind.WindowTop, -1320, -340, 580)]);
            var set = manifest.Animations.Keys.ToHashSet();
            int Simulate(ActivityFrequency frequency, CompanionMode mode, ParkingMode parking, bool fly)
            {
                var settings = new PetSettings { Mode = mode, Frequency = frequency, Parking = parking,
                    AllowRandomFlight = fly, AllowStandingFlight = fly };
                var b = new AutonomousPetBrain(600, 1400 - 345 * .965, 366, 345, new Random(20261229));
                var player = new SpriteTimelinePlayer(manifest);
                player.OneShotCompleted += _ => b.NotifyOneShotCompleted();
                b.DailyGesturesEnabled = true;
                b.RestoreParking(settings, world, set);
                int actions = 0, walks = 0, flights = 0, elapsed = 0, longest = 0, walkingMs = 0;
                const int dt = 50;
                for (int ms = 0; ms < 30 * 60 * 1000; ms += dt)
                {
                    player.Advance(dt);
                    var before = b.Phase;
                    var step = b.Step(dt, world, mode, true, fly, set);
                    if (step.RequestedAnimation is { } action) player.Play(action, step.RestartAnimation);
                    walkingMs = step.Phase == PetBehaviorPhase.Walk ? walkingMs + dt : 0;
                    True(walkingMs < 10000, "小数坐标收步不能卡在散步循环");
                    if (before == PetBehaviorPhase.Idle)
                    {
                        elapsed += dt;
                        longest = Math.Max(longest, elapsed);
                        if (step.Phase != PetBehaviorPhase.Idle)
                        {
                            actions++;
                            if (step.Phase == PetBehaviorPhase.Walk) walks++;
                            if (step.Phase == PetBehaviorPhase.Fly) flights++;
                            elapsed = 0;
                        }
                    }
                }
                Console.WriteLine($"    {frequency} {mode} {parking} 允许飞行={fly} 决策 {actions} 散步 {walks} 飞行 {flights} 最长待机 {longest}ms");
                if (mode == CompanionMode.Quiet || parking == ParkingMode.StandInPlace) Eq(0, walks, "禁止散步");
                if (mode == CompanionMode.Quiet || !fly) Eq(0, flights, "禁止飞行");
                else True(flights > 0, "有合法的自主探索");
                if (frequency == ActivityFrequency.VeryEnergetic) True(longest <= 6050, "无第二轮空等");
                return actions;
            }
            int regular = Simulate(ActivityFrequency.Moderate, CompanionMode.Lively, ParkingMode.FreeHover, true);
            int active = Simulate(ActivityFrequency.VeryEnergetic, CompanionMode.Lively, ParkingMode.FreeHover, true);
            True(active > regular * 2, "非常活泼应明显更常行动");
            Simulate(ActivityFrequency.VeryEnergetic, CompanionMode.Quiet, ParkingMode.FreeHover, true);
            Simulate(ActivityFrequency.VeryEnergetic, CompanionMode.Lively, ParkingMode.StandInPlace, false);
            Simulate(ActivityFrequency.VeryEnergetic, CompanionMode.Lively, ParkingMode.StandInPlace, true);
        });
    }

    private static void RunPersonalityTests()
    {
        Run("深夜更慵懒，摸头后短暂亲近，随后自然恢复，不更改陪伴模式", () =>
        {
            var settings = new PetSettings();
            var p = new CompanionPersonality();
            p.Update(settings, 22, 100);
            Eq(CompanionMood.Calm, p.Mood, "日间");
            p.Update(settings, 23, 1000);
            Eq(CompanionMood.Sleepy, p.Mood, "夜间");
            p.Pat(1100);
            p.Update(settings, 1, 80000);
            Eq(CompanionMood.Content, p.Mood, "短期亲近");
            p.Update(settings, 2, 93000);
            Eq(CompanionMood.Sleepy, p.Mood, "自然回落");
            Eq(CompanionMode.Lively, settings.Mode, "不改变用户模式");
        });
        Run("文字气泡需开启、限制频率、避免紧邻重复，安静时不主动说话", () =>
        {
            var s = new PetSettings();
            var p = new CompanionPersonality();
            True(p.TryLine(s, CompanionMoment.Pat, 0) == null, "默认不打扰");
            s.BubblesEnabled = true;
            var first = p.TryLine(s, CompanionMoment.Pat, 1);
            True(first != null, "开启后可以回应");
            True(p.TryLine(s, CompanionMoment.Pat, 119999) == null, "两分钟冷却");
            var next = p.TryLine(s, CompanionMoment.Pat, 120001);
            True(next != null && next != first, "下一次换句话");
            s.Mode = CompanionMode.Quiet;
            True(p.TryLine(s, CompanionMoment.Reading, 620001) == null, "安静时不打扰");
            s.Mode = CompanionMode.Lively;
            True(p.TryLine(s, CompanionMoment.Reading, 620002) != null, "有机会陪读");
            True(p.TryLine(s, CompanionMoment.Coding, 800002) == null, "主动表达间隔至少七分钟");
        });
        Run("记住手动点播偏好后首次学习倾向对应动作，安静且禁飞时不会移动", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var s = new PetSettings { RememberStudy = true };
            s.RememberSelection(PetActionState.Coding);
            s.RememberSelection(PetActionState.Coding);
            var b = NewBrain(new ScriptedRandom(0, 0, 0, .5, .5, .5));
            b.Personality.Update(s, 13, 0);
            b.SetFrequency(ActivityFrequency.VeryEnergetic);
            LandOn(b, floor, world, true, 800);
            var set = AnimSet(PetActionState.ReadBook, PetActionState.Coding, PetActionState.Fly);
            for (int i = 0; i < 40; i++)
            {
                var step = b.Step(100, world, CompanionMode.Quiet, true, false, set);
                if (step.RequestedAnimation == PetActionState.Coding) return;
                True(step.Phase == PetBehaviorPhase.Idle, "不能抢跑或选错动作");
            }
            throw new Exception("没有按偏好开始编程");
        });
    }

    private static void RunHeadPatTests(CharacterManifest manifest)
    {
        foreach (var state in new[] { PetActionState.ReadBook, PetActionState.Coding, PetActionState.Idle })
        {
            Run($"{state} 摸头停在当前姿势，恢复时保留帧内时间和结束回调", () =>
            {
                var p = new SpriteTimelinePlayer(manifest);
                var frames = manifest.Animations[state].Frames;
                p.Play(state);
                int finished = 0;
                p.OneShotCompleted += _ => finished++;
                int start = state == PetActionState.Idle ? 0 : 20;
                p.Advance(frames.Take(start).Sum(f => f.DurationMs) + 41.5);
                True(p.RequestHeadPat(), "当前帧可以摸头");
                p.Advance(600);
                True(p.Patting && p.CurrentFrameIndex == start, "保持当前帧");
                True(p.RequestHeadPat(), "连续摸头合并");
                p.Advance(SpriteTimelinePlayer.PatDurationMs - 600 + frames[start].DurationMs - 42);
                True(!p.Patting && p.CurrentFrameIndex == start, "还剩半毫秒");
                p.Advance(.5);
                Eq(start + 1, p.CurrentFrameIndex, "帧内时间没有丢失");
                Eq(0, finished, "没有提前完成");
                p.Advance(19000);
                Eq(state == PetActionState.Idle ? 0 : 1, finished, "只回调一次");
            });
        }
        Run("转身段摸头要等落稳 790 毫秒，拖动始终优先", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            p.Play(PetActionState.ReadBook);
            p.Advance(5950); // 密帧版：转身末段第 119 帧起，下一安全帧在 6740ms
            True(p.RequestHeadPat(), "排队等待落稳");
            p.Advance(789);
            True(!p.Patting && p.CurrentFrameIndex == 134, "转身没有提前打断");
            p.Advance(2);
            True(p.Patting && p.CurrentFrameIndex == 135, "刚进入稳定帧");
            Near(1, p.PatElapsedMs, .01, "本次 tick 多余时间转给摸头");
            p.Play(PetActionState.Fly);
            p.Advance(200);
            True(!p.Patting && p.CurrentState == PetActionState.Fly, "拖起取消");
        });
        Run("合电脑时没有剩余安全帧，轻触不会丢失收尾", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            p.Play(PetActionState.Coding);
            p.Advance(12500); // 密帧版共 13297ms：12500ms 已在合电脑后的反向收尾段，无剩余安全帧
            True(!p.RequestHeadPat() && p.CurrentState == PetActionState.Coding, "结束前保留进度");
            p.Advance(797);
            Eq(PetActionState.Idle, p.CurrentState, "正常结束");
        });
    }

    // ---------- 测试运行与断言基础设施 ----------

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _pass++;
            Console.WriteLine($"  [通过] {name}");
        }
        catch (Exception ex)
        {
            _fail++;
            Failures.Add($"{name} -> {ex.Message}");
            Console.WriteLine($"  [失败] {name}: {ex.Message}");
        }
    }

    private static void True(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private static void Eq<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{label}: 期望 [{expected}]，实际 [{actual}]");
    }

    private static void Near(double expected, double actual, double tolerance, string label)
    {
        if (double.IsNaN(actual) || Math.Abs(expected - actual) > tolerance)
            throw new Exception($"{label}: 期望≈{expected}，实际 {actual}（容差 {tolerance}）");
    }

    private static void Throws<TEx>(Action action, string label) where TEx : Exception
    {
        try
        {
            action();
        }
        catch (TEx)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new Exception($"{label}: 期望抛出 {typeof(TEx).Name}，实际抛出 {ex.GetType().Name}");
        }
        throw new Exception($"{label}: 期望抛出 {typeof(TEx).Name}，但未抛出任何异常");
    }

    // 从运行目录向上查找仓库根，定位真实角色清单。
    private static string FindCharacterJson()
    {
        var starts = new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() };
        foreach (var start in starts)
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                string candidate = Path.Combine(dir.FullName, "characters", "gpt-dragon", "character.json");
                if (File.Exists(candidate))
                    return candidate;
                dir = dir.Parent;
            }
        }
        throw new FileNotFoundException("未能定位 characters/gpt-dragon/character.json");
    }

    // 由时钟方位角与距离构造屏幕坐标增量（0°=正上，顺时针）。
    private static (double Dx, double Dy) Vec(double angleDeg, double distance)
    {
        double rad = angleDeg * Math.PI / 180.0;
        return (distance * Math.Sin(rad), -distance * Math.Cos(rad));
    }

    // ---------- CharacterManifest 测试 ----------

    private static void RunManifestTests(string jsonPath, CharacterManifest manifest)
    {
        Console.WriteLine("[CharacterManifest]");

        Run("加载真实 gpt-dragon 清单的基础字段", () =>
        {
            Eq("gpt-dragon", manifest.Id, "Id");
            Eq(8, manifest.Columns, "Columns");
            Eq(11, manifest.Rows, "Rows");
            Eq(384, manifest.CellWidth, "CellWidth（高清素材像素）");
            Eq(416, manifest.CellHeight, "CellHeight（高清素材像素）");
            Eq(192, manifest.DisplayWidth, "DisplayWidth（逻辑基准宽）");
            Eq(208, manifest.DisplayHeight, "DisplayHeight（逻辑基准高）");
            Eq(new GridCoord(0, 6), manifest.NeutralFrame.ToCoord(), "NeutralFrame");
            Eq(23, manifest.Animations.Count, "动画数量");
            var fly = manifest.Animations[PetActionState.Fly];
            Eq("animations/flight-v5.png", fly.Sheet, "使用原画站姿对齐的小翼飞行图集");
            Eq(73, fly.Frames.Count, "只循环空中段");
            Eq(3042, fly.Frames.Sum(f => f.DurationMs), "24 fps 的完整一圈");
            True(fly.Loop && !manifest.Animations[PetActionState.FlyBlink].Loop, "飞行循环，保留坐姿眨眼");
            var yawn = manifest.Animations[PetActionState.Yawn];
            True(!yawn.Loop && yawn.Frames.Sum(f => f.DurationMs) == 2500, "打哈欠只播 2.5 秒");
            var sit = manifest.Animations[PetActionState.SitDangle];
            True(sit.Loop && sit.Frames.Sum(f => f.DurationMs) == 2400, "晃腿每圈 2.4 秒");
            Eq(13, manifest.LookDirections.Count, "注视方向数量");
            True(manifest.Animations[PetActionState.Idle].Loop, "Idle 应为循环动画");
            Eq(3, manifest.Animations[PetActionState.Idle].Frames.Count, "Idle 帧数（纯睁眼呼吸微动）");
        });

        Run("托腮发呆和认真思考各播自己的 104 格，3.12 秒后各自结束一次", () =>
        {
            var player = new SpriteTimelinePlayer(manifest);
            var done = new List<PetActionState>();
            player.OneShotCompleted += done.Add;
            foreach (var (state, sheet) in new[] { (PetActionState.Daydream, "animations/daydream-v1.png"),
                (PetActionState.Think, "animations/think-v3.png") })
            {
                done.Clear();
                player.Play(state);
                for (int i = 0; i < 104; i++)
                {
                    Eq(new SpriteFrameRef(sheet, i / 8, i % 8), player.CurrentFrameRef, $"第 {i} 格");
                    player.Advance(30);
                }
                Eq(state, done.Single(), "完成回调对应点播的动作");
            }
        });

        Run("小翼起飞单独播一次，不能误发落地或互动完成事件", () =>
        {
            var fly = manifest.Animations[PetActionState.Fly];
            var takeoff = fly.TakeoffFrames!;
            Eq(34, takeoff.Count, "起飞格数");
            Eq(680, takeoff.Sum(f => f.DurationMs), "在最短自主航程内起飞");
            var p = new SpriteTimelinePlayer(manifest);
            var done = new List<PetActionState>();
            p.OneShotCompleted += done.Add;
            p.Play(PetActionState.Fly);
            p.OpenWings();
            foreach (var f in takeoff)
            {
                Eq(f.ToFrameRef(fly.Sheet), p.CurrentFrameRef, "逐帧展翼");
                p.Advance(f.DurationMs);
            }
            Eq(fly.Frames[0].ToFrameRef(fly.Sheet), p.CurrentFrameRef, "整段后无缝接入空中循环");
            Eq(0, done.Count, "起飞不算一次性动作完成");
            p.Play(PetActionState.Land);
            p.Advance(800);
            Eq(PetActionState.Land, done.Single(), "仅在结束时报告一次收翅");
        });

        Run("起飞段越界拒绝加载，旧角色没有起飞段时仍能按收翅序列展开", () =>
        {
            var copy = CharacterManifest.LoadFromFile(jsonPath);
            var fly = copy.Animations[PetActionState.Fly];
            fly.TakeoffFrames![0].Column = fly.Columns!.Value;
            Throws<InvalidDataException>(copy.Validate, "起飞帧不能越界");
            fly.TakeoffFrames = null;
            copy.Validate();
            var fold = copy.Animations[PetActionState.Land];
            var p = new SpriteTimelinePlayer(copy);
            p.Play(PetActionState.Fly);
            p.OpenWings();
            Eq(fold.Frames[^1].ToFrameRef(fold.Sheet), p.CurrentFrameRef, "旧式倒播入口");
            p.Advance((fold.Frames.Count - 1 - fold.LandingFrames![0]) * 25 + 45);
            Eq(fly.Frames[1].ToFrameRef(fly.Sheet), p.CurrentFrameRef, "旧式展翅也保留余时");
        });

        Run("自主起飞从收拢的翅膀展开，途中落下时从当前翼角收翅", () =>
        {
            var fly = manifest.Animations[PetActionState.Fly];
            var fold = manifest.Animations[PetActionState.Land];
            var p = new SpriteTimelinePlayer(manifest);
            p.Play(PetActionState.Fly);
            Eq(fly.Frames[0].ToFrameRef(fly.Sheet), p.CurrentFrameRef, "已在空中时无需等展翅");
            p.Play(PetActionState.Idle);
            p.Play(PetActionState.Fly);
            p.OpenWings();
            Eq(new SpriteFrameRef(fly.Sheet, 0, 0), p.CurrentFrameRef, "从第一张站立帧蓄力起飞");
            p.Advance(120);
            var partial = p.CurrentFrameRef;
            True(partial != fold.Frames[^1].ToFrameRef(fold.Sheet) && partial.Sheet == fold.Sheet, "翅膀展开途中");
            p.Play(PetActionState.Land);
            Eq(partial, p.CurrentFrameRef, "中途收翅不能换角度");
            p.Advance(800);
            Eq(PetActionState.Idle, p.CurrentState, "短程收回后恢复待机");
            p.Play(PetActionState.Fly);
            p.OpenWings();
            p.Advance(60);
            p.CancelOpening();
            Eq(fly.Frames[0].ToFrameRef(fly.Sheet), p.CurrentFrameRef, "显式取消展翼回到悬停");
            p.OpenWings();
            p.Advance(680 + 45);
            Eq(fly.Frames[1].ToFrameRef(fly.Sheet), p.CurrentFrameRef, "大步长跨过展翅后保留余时");
            p.Advance(3042 * 5);
            Eq(fly.Frames[1].ToFrameRef(fly.Sheet), p.CurrentFrameRef, "在空中不能重复起飞");
            Eq(p.CurrentFrame, p.CurrentFrameRef.Coord, "两种取帧接口一致");
        });

        Run("自主飞行蓄力时脚不滑动，离地后照常飞行，鼠标可立即接管", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain();
            LandOn(b, floor, world, true, 500);
            b.FlightPreparationMs = 100;
            var start = b.Body;
            var available = AnimSet(PetActionState.Idle, PetActionState.Fly, PetActionState.Land);
            b.ForceFlyTo(floor, 1100);
            for (int i = 0; i < 5; i++)
            {
                var step = b.Step(20, world, CompanionMode.Quiet, true, false, available);
                Near(start.Left, step.Left, .001, "蓄力时鞋底保持原位");
                Near(0, step.VelocityX, .001, "尚未离地不前倾");
            }
            True(b.Step(50, world, CompanionMode.Quiet, true, false, available).Left > start.Left,
                "第一拍展翼后前进");
            b.BeginDrag(240, 250);
            b.UpdateDrag(280, 300, 150, 0);
            Near(280, b.Body.Left, .001, "拖拽位置立即由鼠标控制");
        });

        Run("展翼途中松手又抓起，逐帧从当前姿势往返", () =>
        {
            var fly = manifest.Animations[PetActionState.Fly];
            var p = new SpriteTimelinePlayer(manifest);
            int done = 0;
            p.OneShotCompleted += _ => done++;
            foreach (var frame in fly.TakeoffFrames!)
            {
                p.Play(PetActionState.Fly, true);
                p.OpenWings();
                p.Advance(fly.TakeoffFrames.TakeWhile(f => f != frame).Sum(f => f.DurationMs));
                p.Play(PetActionState.Land);
                p.Advance(10);
                p.Play(PetActionState.Fly);
                Eq(frame.ToFrameRef(fly.Sheet), p.CurrentFrameRef, "重新抓起从可见帧出发");
                p.Advance(680);
                True(fly.Frames.Any(f => f.ToFrameRef(fly.Sheet) == p.CurrentFrameRef), "重新接上悬停");
            }
            Eq(0, done, "被打断的收翅不能触发完成事件");
        });

        Run("每个悬停姿势落地后再托起，反复松手保留翼角和悬停进度", () =>
        {
            var fly = manifest.Animations[PetActionState.Fly];
            var fold = manifest.Animations[PetActionState.Land];
            var p = new SpriteTimelinePlayer(manifest);
            int time = 0;
            for (int i = 0; i < fly.Frames.Count; i++)
            {
                p.Play(PetActionState.Fly, true);
                p.Advance(time);
                time += fly.Frames[i].DurationMs;
                p.Play(PetActionState.Land);
                int entry = p.CurrentFrameIndex;
                p.Advance(340);
                var partial = p.CurrentFrameRef;
                p.Play(PetActionState.Fly);
                Eq(partial, p.CurrentFrameRef, "收翅中再次托起");
                p.Advance(65);
                var raised = p.CurrentFrameRef;
                p.Play(PetActionState.Land);
                Eq(raised, p.CurrentFrameRef, "展翼中再次放下");
                int last = p.CurrentFrameIndex;
                p.Play(PetActionState.Fly);
                p.Advance(fold.Frames.Skip(entry).Take(last - entry + 1).Sum(f => f.DurationMs) + 3);
                Eq(fly.Frames[i].ToFrameRef(fly.Sheet), p.CurrentFrameRef, "恢复原悬停位置");
                Near(3.0 / fly.Frames[i].DurationMs, p.FrameProgress, .001, "余时不丢失");
            }
        });

        Run("落地收翅从振翅中最接近的角度起播，着陆后只触发一次", () =>
        {
            var land = PetActionState.Land;
            var p = new SpriteTimelinePlayer(manifest);
            var fly = manifest.Animations[PetActionState.Fly];
            var fold = manifest.Animations[land];
            var map = fold.LandingFrames!;
            Eq(fly.Frames.Count, map.Length, "每个翼姿均有收翅入口");
            True(map.Distinct().Count() > 4, "不同翼姿不能全挤在一个落地帧");
            int time = 0;
            for (int i = 0; i < map.Length; i++)
            {
                int start = map[i];
                True(start >= 0 && start < fold.Frames.Count, "收翅入口必须有效");
                p.Play(PetActionState.Fly);
                p.Advance(time);
                Eq(i, p.CurrentFrameIndex, "按帧时长抵达目标翼姿");
                time += fly.Frames[i].DurationMs;
                p.Play(land);
                Eq(start, p.CurrentFrameIndex, "匹配落地时翼角");
                True(p.IsPlayingOneShot, "只收一次翅");
                p.Advance(1000);
                Eq(PetActionState.Idle, p.CurrentState, "恢复站立");
            }
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain();
            var animations = AnimSet(PetActionState.Fly, PetActionState.Idle, land);
            b.ForceFlyTo(floor, 1200);
            int count = 0;
            for (int i = 0; i < 230; i++)
            {
                var step = b.Step(16, world, CompanionMode.Lively, true, false, animations);
                if (step.RequestedAnimation != land) continue;
                True(step.JustLanded, "仅在接触平台时收翅");
                count++;
            }
            Eq(1, count, "落地只请求一次收翅");
            Eq(PetBehaviorPhase.Idle, b.Phase, "动画丢失时超时恢复");
        });

        Run("Idle 为睁眼呼吸微动、Blink 为独立一次性眨眼", () =>
        {
            var idle = manifest.Animations[PetActionState.Idle];
            Eq(new GridCoord(0, 0), idle.Frames[0].ToCoord(), "Idle 第 0 帧");
            Eq(new GridCoord(0, 4), idle.Frames[1].ToCoord(), "Idle 第 1 帧");
            Eq(new GridCoord(0, 5), idle.Frames[2].ToCoord(), "Idle 第 2 帧");
            True(idle.Frames.All(f => f.Column != 1 && f.Column != 2 && f.Column != 3), "Idle 不应再混入闭眼帧");

            var blink = manifest.Animations[PetActionState.Blink];
            True(!blink.Loop, "Blink 应为一次性动画");
            Eq(3, blink.Frames.Count, "Blink 帧数");
            Eq(new GridCoord(0, 1), blink.Frames[0].ToCoord(), "Blink 第 0 帧");
            Eq(new GridCoord(0, 2), blink.Frames[1].ToCoord(), "Blink 第 1 帧");
            Eq(new GridCoord(0, 3), blink.Frames[2].ToCoord(), "Blink 第 2 帧");
        });

        Run("13 个自然方向剔除翻下巴仰头帧（仅 45°..315°）", () =>
        {
            Eq(13, manifest.LookDirections.Count, "方向数量");
            for (int i = 0; i < 13; i++)
            {
                double expected = 45.0 + i * 22.5;
                Near(expected, manifest.LookDirections[i].AngleDeg, 1e-9, $"方向 {i} 角度");
                double d = Math.Abs(manifest.LookDirections[i].AngleDeg) % 360.0;
                double topDist = d > 180.0 ? 360.0 - d : d;
                True(topDist > 22.0, $"方向 {i} 不应落在正上 22° 禁区内");
            }
        });

        Run("缺失文件抛出 FileNotFoundException", () =>
        {
            Throws<FileNotFoundException>(
                () => CharacterManifest.LoadFromFile(Path.Combine(Path.GetTempPath(), "不存在的清单_" + Guid.NewGuid() + ".json")),
                "缺失清单文件");
        });

        Run("中性帧坐标越界被校验拦截", () =>
        {
            var m = CharacterManifest.LoadFromFile(jsonPath);
            m.NeutralFrame.Row = m.Rows; // 越界（最大应为 Rows-1）
            Throws<InvalidDataException>(() => m.Validate(), "中性帧行越界");
        });

        Run("动画帧坐标越界被校验拦截", () =>
        {
            var m = CharacterManifest.LoadFromFile(jsonPath);
            m.Animations[PetActionState.Idle].Frames[0].Column = m.Columns; // 越界
            Throws<InvalidDataException>(() => m.Validate(), "动画帧列越界");
        });

        Run("负数坐标被校验拦截", () =>
        {
            var m = CharacterManifest.LoadFromFile(jsonPath);
            m.LookDirections[0].Row = -1;
            Throws<InvalidDataException>(() => m.Validate(), "注视方向负行号");
        });

        Run("非法帧时长被校验拦截", () =>
        {
            var m = CharacterManifest.LoadFromFile(jsonPath);
            m.Animations[PetActionState.Idle].Frames[0].DurationMs = 0;
            Throws<InvalidDataException>(() => m.Validate(), "零帧时长");
        });
    }

    // ---------- IdleBlinkController 测试 ----------

    /// <summary>按脚本依次返回 NextDouble 的确定性随机源（耗尽后恒返回 0）。</summary>
    private sealed class ScriptedRandom : Random
    {
        private readonly Queue<double> _values;
        public ScriptedRandom(params double[] values) => _values = new Queue<double>(values);
        public override double NextDouble() => _values.Count > 0 ? _values.Dequeue() : 0.0;
    }

    private static void RunBlinkTests()
    {
        Console.WriteLine("[IdleBlinkController]");

        Run("正常间隔下限 3500ms：未到不触发、到点触发", () =>
        {
            var c = new IdleBlinkController(doubleBlinkChance: 0.0, random: new ScriptedRandom(0.0, 0.0));
            True(!c.Tick(3499, true), "3499ms 未到下限不应触发");
            True(c.Tick(1, true), "累计 3500ms 应触发眨眼");
        });

        Run("正常间隔上限 6000ms 与中间值 4750ms 精确触发", () =>
        {
            var c = new IdleBlinkController(doubleBlinkChance: 0.0, random: new ScriptedRandom(1.0, 0.5, 0.0));
            True(!c.Tick(5999, true), "5999ms 未到上限不应触发");
            True(c.Tick(1, true), "累计 6000ms 应触发眨眼");
            True(!c.Tick(4749, true), "下一次间隔 4750ms，4749ms 不应触发");
            True(c.Tick(1, true), "累计 4750ms 应触发眨眼");
        });

        Run("canBlink=false 不触发且暂停计时（回到 Idle 不连发）", () =>
        {
            var c = new IdleBlinkController(doubleBlinkChance: 0.0, random: new ScriptedRandom(0.0, 0.0));
            True(!c.Tick(3000, false), "canBlink=false 不应触发");
            True(!c.Tick(3000, false), "canBlink=false 持续不触发");
            True(!c.Tick(3499, true), "暂停期间不消耗倒计时，3499ms 仍不应触发");
            True(c.Tick(1, true), "恢复后累计 3500ms 才触发");
        });

        Run("doubleBlinkChance=1.0 恰好连眨 2 下（间隔 190ms），绝无第 3 下", () =>
        {
            var c = new IdleBlinkController(doubleBlinkChance: 1.0, random: new ScriptedRandom(0.0, 0.0, 0.0, 0.0));
            True(c.Tick(3500, true), "第 1 下应在 3500ms 触发");
            True(!c.Tick(189, true), "短间隔 189ms 未到不应触发第 2 下");
            True(c.Tick(1, true), "短间隔 190ms 到点应触发第 2 下");
            True(!c.Tick(189, true), "第 2 下之后 189ms 不应有第 3 下连眨");
            True(!c.Tick(1, true), "第 2 下之后 190ms 仍不应有第 3 下连眨");
            True(!c.Tick(3309, true), "连眨结束回到正常间隔，3309ms 不应触发");
            True(c.Tick(1, true), "再累计满 3500ms 才允许下一次正常眨眼");
        });

        Run("连眨第二下的短间隔在 canBlink=false 期间继续倒计时", () =>
        {
            var c = new IdleBlinkController(doubleBlinkChance: 1.0, random: new ScriptedRandom(0.0, 0.0, 0.0));
            True(c.Tick(3500, true), "第 1 下触发");
            True(!c.Tick(100, false), "播放 Blink 期间不触发");
            True(!c.Tick(90, false), "短间隔倒计时继续但不触发");
            True(c.Tick(1, true), "第一下播完恢复 Idle 时第 2 下应立即自然衔接");
        });

        Run("doubleBlinkChance=0 永不连眨", () =>
        {
            var c = new IdleBlinkController(doubleBlinkChance: 0.0, random: new ScriptedRandom(0.0, 0.0));
            True(c.Tick(3500, true), "第 1 次眨眼");
            True(!c.Tick(190, true), "190ms 短间隔处不应有第 2 下");
            True(!c.Tick(3309, true), "正常间隔未满不应触发");
            True(c.Tick(1, true), "满 3500ms 才触发下一次");
        });

        Run("Reset 重置计时器并清除连眨标志", () =>
        {
            var c = new IdleBlinkController(doubleBlinkChance: 1.0, random: new ScriptedRandom(0.0, 0.0, 0.0, 0.0));
            True(!c.Tick(3000, true), "前置消耗 3000ms");
            c.Reset();
            True(!c.Tick(3499, true), "Reset 后重新计时，3499ms 不应触发");
            True(c.Tick(1, true), "Reset 后满 3500ms 触发第 1 下");
            c.Reset(); // 此时正等待连眨第二下，Reset 应清除连眨标志
            True(!c.Tick(190, true), "Reset 清除连眨标志后 190ms 不应触发第二下");
            True(!c.Tick(3309, true), "应按正常间隔重新计时");
            True(c.Tick(1, true), "满 3500ms 才触发");
        });

        Run("非法 deltaMs（NaN/Infinity/0/负数）安全返回 false 且不消耗倒计时", () =>
        {
            var c = new IdleBlinkController(doubleBlinkChance: 0.0, random: new ScriptedRandom(0.0, 0.0));
            True(!c.Tick(double.NaN, true), "NaN 应安全返回 false");
            True(!c.Tick(double.PositiveInfinity, true), "正无穷应安全返回 false");
            True(!c.Tick(double.NegativeInfinity, true), "负无穷应安全返回 false");
            True(!c.Tick(0, true), "零增量应安全返回 false");
            True(!c.Tick(-10, true), "负增量应安全返回 false");
            True(!c.Tick(double.NaN, false), "canBlink=false 时 NaN 同样安全");
            True(!c.Tick(3499, true), "非法增量不消耗倒计时，3499ms 不应触发");
            True(c.Tick(1, true), "累计满 3500ms 正常触发");
        });

        Run("构造参数 min/max 倒置时自动交换仍在合法区间触发", () =>
        {
            var c = new IdleBlinkController(minIntervalMs: 6000, maxIntervalMs: 3500, doubleBlinkChance: 0.0, random: new Random(7));
            double t = 0;
            bool fired = false;
            while (t < 7000)
            {
                t += 16;
                if (c.Tick(16, true)) { fired = true; break; }
            }
            True(fired, "倒置参数仍应在有限时间内触发");
            True(t >= 3500 && t <= 6016, $"首次眨眼时刻 {t}ms 应落在 [3500, 6016]");
        });

        Run("长时间节奏统计：3.5~6s 正常间隔 + 偶发双眨、绝不三连眨", () =>
        {
            var c = new IdleBlinkController(random: new Random(2026)); // 默认 3500~6000ms、15% 双眨、190ms 短间隔
            var fireTimes = new List<double>();
            for (double t = 0; t < 180_000; t += 16)
            {
                if (c.Tick(16, true))
                    fireTimes.Add(t + 16);
            }
            True(fireTimes.Count >= 25 && fireTimes.Count <= 80, $"180 秒内眨眼次数 {fireTimes.Count} 应在合理范围 [25,80]");

            int doubleCount = 0;
            bool prevWasDouble = false;
            for (int i = 1; i < fireTimes.Count; i++)
            {
                double gap = fireTimes[i] - fireTimes[i - 1];
                bool isDoubleGap = gap >= 180 && gap <= 220;
                bool isNormalGap = gap >= 3499 && gap <= 6020;
                True(isDoubleGap || isNormalGap, $"第 {i} 次间隔 {gap}ms 既非正常间隔也非双眨短间隔");
                if (isDoubleGap)
                {
                    True(!prevWasDouble, "出现连续两个短间隔 = 三连眨，必须禁止");
                    doubleCount++;
                    prevWasDouble = true;
                }
                else
                {
                    prevWasDouble = false;
                }
            }
            True(doubleCount >= 1, "180 秒内应至少出现一次俏皮双眨（固定种子下确定发生）");
        });
    }

    // ---------- GazeTracker 测试 ----------

    // 构造完整 16 方向闭环表（含正上 0°），用于对比禁区与闭环步进行为。
    private static List<LookDirectionSpec> MakeFullDirections()
    {
        var list = new List<LookDirectionSpec>();
        for (int i = 0; i < 16; i++)
            list.Add(new LookDirectionSpec { AngleDeg = i * 22.5, Row = i / 8, Column = i % 8 });
        return list;
    }

    private static void RunGazeTests(CharacterManifest manifest)
    {
        Console.WriteLine("[GazeTracker]");
        var dirs = manifest.LookDirections; // 13 个自然方向：45°..315°
        var neutral = manifest.NeutralFrame.ToCoord();
        GazeTracker NewTracker(double maxLook = 540.0, int maxStep = 1, double minHold = 130.0, double topCone = 22.0) =>
            new(dirs, neutral, deadzoneRadius: 36.0, maxLookDistance: maxLook, hysteresisDeg: 8.0,
                minHoldMs: minHold, maxStepPerUpdate: maxStep, topDeadConeHalfDeg: topCone);
        GazeTracker NewFullTracker(int maxStep = 1) =>
            new(MakeFullDirections(), neutral, deadzoneRadius: 36.0, maxLookDistance: 540.0, hysteresisDeg: 8.0,
                minHoldMs: 130.0, maxStepPerUpdate: maxStep, topDeadConeHalfDeg: 22.0);

        Run("13 个自然方向精确映射（45°..315° 逐方向）", () =>
        {
            for (int i = 0; i < 13; i++)
            {
                var tracker = NewTracker();
                double angle = 45.0 + i * 22.5;
                var (dx, dy) = Vec(angle, 100);
                var r = tracker.Update(dx, dy, 100);
                True(r.IsLooking, $"方向 {i}（{angle}°）应注视");
                Eq(i, r.DirectionIndex, $"方向 {i} 下标");
                Eq(dirs[i].ToCoord(), r.Frame, $"方向 {i} 帧坐标");
                Near(angle, r.AngleDeg!.Value, 1e-6, $"方向 {i} 角度");
            }
        });

        Run("关键角度映射 45/90/180/270/315", () =>
        {
            var cases = new (double Angle, int Index)[]
            {
                (45, 0), (90, 2), (180, 6), (270, 10), (315, 12)
            };
            foreach (var (angle, index) in cases)
            {
                var tracker = NewTracker();
                var (dx, dy) = Vec(angle, 100);
                var r = tracker.Update(dx, dy, 100);
                Eq(index, r.DirectionIndex, $"角度 {angle} 的方向下标");
                Eq(dirs[index].ToCoord(), r.Frame, $"角度 {angle} 的帧坐标");
            }
        });

        Run("正上方柔和禁区：0°/10°/350° 等极高角温和回退不注视", () =>
        {
            foreach (double angle in new[] { 0.0, 10.0, 350.0, 21.9, 338.1 })
            {
                var tracker = NewTracker();
                var (dx, dy) = Vec(angle, 100);
                var r = tracker.Update(dx, dy, 100);
                True(!r.IsLooking, $"角度 {angle} 在正上禁区内应不注视");
                Eq(neutral, r.Frame, $"角度 {angle} 应回退中性帧");
                True(r.AngleDeg is null, $"角度 {angle} 角度应为 null");
                Eq(-1, r.DirectionIndex, $"角度 {angle} 方向下标应为 -1");
            }
        });

        Run("禁区边界：22°/338° 恰好出禁区仍正常注视", () =>
        {
            var t1 = NewTracker();
            var r1 = t1.Update(Vec(22, 100).Dx, Vec(22, 100).Dy, 100);
            True(r1.IsLooking, "22° 恰在禁区边界外应注视");
            Eq(0, r1.DirectionIndex, "22° 应就近锁定 45°（下标 0）");
            var t2 = NewTracker();
            var r2 = t2.Update(Vec(338, 100).Dx, Vec(338, 100).Dy, 100);
            True(r2.IsLooking, "338° 恰在禁区边界外应注视");
            Eq(12, r2.DirectionIndex, "338° 应就近锁定 315°（下标 12）");
        });

        Run("鼠标从 315° 划到正上再到 45°：温和待机，绝不猛甩", () =>
        {
            var tracker = NewTracker();
            var a = tracker.Update(Vec(315, 100).Dx, Vec(315, 100).Dy, 200);
            Eq(12, a.DirectionIndex, "先锁定 315°");
            var top = tracker.Update(Vec(0, 100).Dx, Vec(0, 100).Dy, 200);
            True(!top.IsLooking, "正上方应温和回退待机");
            Eq(neutral, top.Frame, "正上方帧应为中性帧");
            var b = tracker.Update(Vec(45, 100).Dx, Vec(45, 100).Dy, 0);
            True(b.IsLooking, "离开禁区后应恢复注视");
            Eq(0, b.DirectionIndex, "应从温和正面就近重新锁定 45°，而不是从 315° 绕半圈甩过来");
        });

        Run("含正上 0° 方向的角色包仍正常注视正上", () =>
        {
            var tracker = NewFullTracker();
            var r = tracker.Update(Vec(0, 100).Dx, Vec(0, 100).Dy, 100);
            True(r.IsLooking, "方向表含 0° 时禁区不应生效");
            Eq(0, r.DirectionIndex, "应锁定 0° 方向");
        });

        Run("topDeadConeHalfDeg=0 禁用禁区", () =>
        {
            var tracker = NewTracker(topCone: 0.0);
            var r = tracker.Update(Vec(0, 100).Dx, Vec(0, 100).Dy, 100);
            True(r.IsLooking, "禁用禁区后正上方应注视");
            Eq(0, r.DirectionIndex, "0° 距 45°/315° 等距，平局取较小下标 0");
        });

        Run("顺滑步进：90°→270° 每次只迈 1 格，绝不抄顶部 90° 缺口近路", () =>
        {
            var tracker = NewTracker();
            var start = tracker.Update(Vec(90, 100).Dx, Vec(90, 100).Dy, 200);
            Eq(2, start.DirectionIndex, "先锁定 90°（下标 2）");

            // 目标 270°（下标 10）：前进 8 格全部为 22.5° 小角距；后退 5 格需穿越 45°↔315° 的 90° 缺口，禁止。
            int[] expected = { 3, 4, 5, 6, 7, 8, 9, 10 };
            foreach (int idx in expected)
            {
                var r = tracker.Update(Vec(270, 100).Dx, Vec(270, 100).Dy, 130);
                Eq(idx, r.DirectionIndex, $"顺滑步进应到达下标 {idx}（{45 + idx * 22.5}°）");
                Eq(dirs[idx].ToCoord(), r.Frame, $"下标 {idx} 帧坐标");
            }
            var stay = tracker.Update(Vec(270, 100).Dx, Vec(270, 100).Dy, 130);
            Eq(10, stay.DirectionIndex, "到达目标后应保持锁定");
        });

        Run("顺滑步进受 minHoldMs 约束：保持期满才迈下一步", () =>
        {
            var tracker = NewTracker();
            tracker.Update(Vec(90, 100).Dx, Vec(90, 100).Dy, 200); // 锁定 90°
            var step1 = tracker.Update(Vec(270, 100).Dx, Vec(270, 100).Dy, 200);
            Eq(3, step1.DirectionIndex, "第一步迈到 112.5°");
            var held = tracker.Update(Vec(270, 100).Dx, Vec(270, 100).Dy, 129);
            Eq(3, held.DirectionIndex, "129ms<130ms 保持期内不应迈第二步");
            var step2 = tracker.Update(Vec(270, 100).Dx, Vec(270, 100).Dy, 1);
            Eq(4, step2.DirectionIndex, "累计满 130ms 应迈第二步到 135°");
        });

        Run("maxStepPerUpdate=2 每次迈 2 格", () =>
        {
            var tracker = NewTracker(maxStep: 2);
            tracker.Update(Vec(90, 100).Dx, Vec(90, 100).Dy, 200);
            var r1 = tracker.Update(Vec(270, 100).Dx, Vec(270, 100).Dy, 200);
            Eq(4, r1.DirectionIndex, "首次切换应迈 2 格到 135°（下标 4）");
            var r2 = tracker.Update(Vec(270, 100).Dx, Vec(270, 100).Dy, 130);
            Eq(6, r2.DirectionIndex, "第二次应再迈 2 格到 180°（下标 6）");
        });

        Run("maxStepPerUpdate=0 回退直接切换（旧行为兼容）", () =>
        {
            var tracker = NewTracker(maxStep: 0);
            tracker.Update(Vec(90, 100).Dx, Vec(90, 100).Dy, 200);
            var r = tracker.Update(Vec(270, 100).Dx, Vec(270, 100).Dy, 200);
            Eq(10, r.DirectionIndex, "禁用步进时应直接切换到 270°（下标 10）");
        });

        Run("闭环方向表步进走最短路径且可跨零点", () =>
        {
            // 337.5°→22.5°：前进 2 格（跨 0°）比后退 14 格短，应前进
            var t1 = NewFullTracker();
            t1.Update(Vec(337.5, 100).Dx, Vec(337.5, 100).Dy, 200); // 锁定下标 15
            var r1 = t1.Update(Vec(22.5, 100).Dx, Vec(22.5, 100).Dy, 200);
            Eq(0, r1.DirectionIndex, "闭环跨零点应前进到 0°（下标 0）");
            var r2 = t1.Update(Vec(22.5, 100).Dx, Vec(22.5, 100).Dy, 130);
            Eq(1, r2.DirectionIndex, "第二步到达 22.5°（下标 1）");

            // 0°→90°：前进 4 格比后退 12 格短
            var t2 = NewFullTracker();
            t2.Update(Vec(0, 100).Dx, Vec(0, 100).Dy, 200);
            var r3 = t2.Update(Vec(90, 100).Dx, Vec(90, 100).Dy, 200);
            Eq(1, r3.DirectionIndex, "最短路径应前进到 22.5°（下标 1）而非后退");
        });

        Run("滞回防抖：带内维持、带外切换、回摆不抖", () =>
        {
            var tracker = NewTracker();
            tracker.Update(Vec(90, 100).Dx, Vec(90, 100).Dy, 200); // 锁定 90°（下标 2）
            var within = tracker.Update(Vec(105, 100).Dx, Vec(105, 100).Dy, 200);
            Eq(2, within.DirectionIndex, "105° 在滞回带内（距 90° 为 15°<11.25°+8°）应维持");
            var outside = tracker.Update(Vec(110, 100).Dx, Vec(110, 100).Dy, 200);
            Eq(3, outside.DirectionIndex, "110° 超出滞回带应步进切换到 112.5°（下标 3）");
            var back = tracker.Update(Vec(105, 100).Dx, Vec(105, 100).Dy, 200);
            Eq(3, back.DirectionIndex, "回摆到 105° 在新方向滞回带内应维持，不抖动");
        });

        Run("minHoldMs 防抖：保持期内不切换、期满后步进切换", () =>
        {
            var tracker = NewTracker();
            tracker.Update(Vec(90, 100).Dx, Vec(90, 100).Dy, 0); // 锁定 90°，计时清零
            var h1 = tracker.Update(Vec(180, 100).Dx, Vec(180, 100).Dy, 50);
            Eq(2, h1.DirectionIndex, "保持期 50ms<130ms 应维持 90°");
            var h2 = tracker.Update(Vec(180, 100).Dx, Vec(180, 100).Dy, 79);
            Eq(2, h2.DirectionIndex, "累计 129ms 仍应维持 90°");
            var h3 = tracker.Update(Vec(180, 100).Dx, Vec(180, 100).Dy, 1);
            Eq(3, h3.DirectionIndex, "累计 130ms 期满应步进到 112.5°（下标 3），而非瞬移到 180°");
        });

        Run("死区内不注视并回退中性帧（含边界）", () =>
        {
            var tracker = NewTracker();
            var off = tracker.Update(Vec(90, 35.9).Dx, Vec(90, 35.9).Dy, 100);
            True(!off.IsLooking, "距离 35.9<36 死区应不注视");
            Eq(neutral, off.Frame, "死区帧应为中性帧");
            Eq(-1, off.DirectionIndex, "死区方向下标");
            True(off.AngleDeg is null, "死区角度应为 null");
            var on = tracker.Update(Vec(90, 36).Dx, Vec(90, 36).Dy, 100);
            True(on.IsLooking, "距离恰等于死区半径应注视");
            Eq(2, on.DirectionIndex, "36px 处 90° 应锁定下标 2");
        });

        Run("超距不注视（默认上限 540px，含边界）", () =>
        {
            var tracker = NewTracker();
            var edge = tracker.Update(Vec(90, 540).Dx, Vec(90, 540).Dy, 100);
            True(edge.IsLooking, "距离恰等于上限应注视");
            var over = tracker.Update(Vec(90, 540.1).Dx, Vec(90, 540.1).Dy, 100);
            True(!over.IsLooking, "距离略超上限应不注视");
            Eq(neutral, over.Frame, "超距帧应为中性帧");
            var far = tracker.Update(Vec(90, 10000).Dx, Vec(90, 10000).Dy, 100);
            True(!far.IsLooking, "远超上限应不注视");
        });

        Run("自定义 maxLookDistance 边界生效", () =>
        {
            var tracker = NewTracker(maxLook: 200);
            var far = tracker.Update(Vec(90, 300).Dx, Vec(90, 300).Dy, 100);
            True(!far.IsLooking, "距离 300>200 应不注视");
            var edge = tracker.Update(Vec(90, 200).Dx, Vec(90, 200).Dy, 100);
            True(edge.IsLooking, "距离恰等于上限应注视");
            var over = tracker.Update(Vec(90, 200.1).Dx, Vec(90, 200.1).Dy, 100);
            True(!over.IsLooking, "距离略超上限应不注视");
        });

        Run("空方向表始终不注视", () =>
        {
            var tracker = new GazeTracker(new List<LookDirectionSpec>(), neutral);
            var r = tracker.Update(0, -100, 100);
            True(!r.IsLooking, "空方向表应不注视");
            Eq(neutral, r.Frame, "空方向表帧应为中性帧");
            Eq(-1, r.DirectionIndex, "空方向表下标");
        });

        Run("Reset 清空锁定与保持计时", () =>
        {
            var tracker = NewTracker();
            tracker.Update(Vec(90, 100).Dx, Vec(90, 100).Dy, 200); // 锁定 90°
            tracker.Reset();
            var r = tracker.Update(Vec(270, 100).Dx, Vec(270, 100).Dy, 0);
            Eq(10, r.DirectionIndex, "Reset 后应立即按最近方向 270°（下标 10）锁定，无需步进");
        });

        Run("进入死区会重置锁定", () =>
        {
            var tracker = NewTracker();
            tracker.Update(Vec(90, 100).Dx, Vec(90, 100).Dy, 200); // 锁定 90°
            var dead = tracker.Update(Vec(90, 10).Dx, Vec(90, 10).Dy, 100);
            True(!dead.IsLooking, "进入死区应不注视");
            var r = tracker.Update(Vec(270, 100).Dx, Vec(270, 100).Dy, 0);
            Eq(10, r.DirectionIndex, "死区重置后应重新按最近方向直接锁定");
        });

        Run("进入正上禁区会重置锁定（离开后就近重新锁定）", () =>
        {
            var tracker = NewTracker();
            tracker.Update(Vec(315, 100).Dx, Vec(315, 100).Dy, 200); // 锁定 315°
            var top = tracker.Update(Vec(5, 100).Dx, Vec(5, 100).Dy, 200);
            True(!top.IsLooking, "正上禁区应不注视");
            var r = tracker.Update(Vec(270, 100).Dx, Vec(270, 100).Dy, 0);
            Eq(10, r.DirectionIndex, "禁区重置后应直接锁定 270°，不从 315° 逐格绕远");
        });

        Run("NaN/Infinity 坐标安全回退中性帧", () =>
        {
            var tracker = NewTracker();
            var cases = new (double Dx, double Dy)[]
            {
                (double.NaN, 100), (100, double.NaN), (double.NaN, double.NaN),
                (double.PositiveInfinity, 0), (0, double.NegativeInfinity)
            };
            foreach (var (dx, dy) in cases)
            {
                var r = tracker.Update(dx, dy, 100);
                True(!r.IsLooking, $"非法坐标 ({dx},{dy}) 应不注视");
                Eq(neutral, r.Frame, $"非法坐标 ({dx},{dy}) 应回退中性帧");
                Eq(-1, r.DirectionIndex, $"非法坐标 ({dx},{dy}) 下标应为 -1");
            }
        });

        Run("NaN/负数 elapsedMs 不累计保持计时，Infinity 视为期满", () =>
        {
            var tracker = NewTracker();
            tracker.Update(Vec(90, 100).Dx, Vec(90, 100).Dy, 0); // 锁定 90°，计时清零
            var h1 = tracker.Update(Vec(180, 100).Dx, Vec(180, 100).Dy, double.NaN);
            Eq(2, h1.DirectionIndex, "NaN elapsedMs 不应累计保持计时");
            var h2 = tracker.Update(Vec(180, 100).Dx, Vec(180, 100).Dy, -5);
            Eq(2, h2.DirectionIndex, "负数 elapsedMs 不应累计保持计时");
            var h3 = tracker.Update(Vec(180, 100).Dx, Vec(180, 100).Dy, 129);
            Eq(2, h3.DirectionIndex, "累计 129ms 仍应保持");
            var h4 = tracker.Update(Vec(180, 100).Dx, Vec(180, 100).Dy, double.PositiveInfinity);
            Eq(3, h4.DirectionIndex, "Infinity elapsedMs 应视为保持期满并步进一格");
        });

        Run("跨 0°/360° 滞回防抖（闭环表 359° <-> 1°）", () =>
        {
            var tracker = NewFullTracker();
            var a = tracker.Update(Vec(1, 100).Dx, Vec(1, 100).Dy, 200);
            Eq(0, a.DirectionIndex, "1° 应锁定方向 0");
            var b = tracker.Update(Vec(359, 100).Dx, Vec(359, 100).Dy, 200);
            Eq(0, b.DirectionIndex, "359° 应维持方向 0（跨零点不抖）");
            var c = tracker.Update(Vec(1, 100).Dx, Vec(1, 100).Dy, 200);
            Eq(0, c.DirectionIndex, "回到 1° 仍维持方向 0");
            var d = tracker.Update(Vec(350, 100).Dx, Vec(350, 100).Dy, 200);
            Eq(0, d.DirectionIndex, "350° 仍在滞回带内维持方向 0");
        });
    }

    // ---------- SpriteTimelinePlayer 测试 ----------

    private static void RunPlayerTests(CharacterManifest manifest)
    {
        Console.WriteLine("[SpriteTimelinePlayer]");

        Run("视频散步先原地转身，按脚下距离循环，到达目标后站稳回正", () =>
        {
            var set = AnimSet(PetActionState.Idle, PetActionState.RunLeft, PetActionState.RunRight);
            var world = MakeSingleWorld(out var floor, out _);
            foreach (double height in new[] { 115.0, 230.0, 345.0 })
            foreach (int dt in new[] { 16, 33, 100 })
            {
                var b = new AutonomousPetBrain(100, 100, height * .9, height, new ScriptedRandom())
                    { RecordedWalkEnabled = true };
                LandOn(b, floor, world, true, 900);
                b.SetFrequency(ActivityFrequency.VeryEnergetic);
                void Tick() => b.Step(dt, world, CompanionMode.Lively, true, false, set);
                for (int i = 0; i < 400 && b.Phase != PetBehaviorPhase.Walk; i++) Tick();
                Eq(64, b.RecordedWalkFrame ?? -1, "左转从正面开始");
                bool entered = false, returned = false;
                int cycles = 0, previous = -1;
                for (int ms = 0; ms < 9000 && b.Phase == PetBehaviorPhase.Walk; ms += dt)
                {
                    int index = b.RecordedWalkFrame ?? -1;
                    True(index is >= 64 and < 128, "左行只使用左侧半张图集");
                    if (index < 96)
                    {
                        Near(entered ? 740 : 900, b.Body.CenterX, .01, "转身不滑步");
                        if (entered) returned = true;
                    }
                    else
                    {
                        True(!returned, "回正时不重启步态");
                        if (previous > index + 16) cycles++;
                        entered = true;
                    }
                    previous = index;
                    Tick();
                }
                True(entered && returned && cycles > 0, "完整转身、迈步循环和回正");
                Eq(PetBehaviorPhase.Idle, b.Phase, "回到待机");
                True(b.RecordedWalkFrame == null, "结束后不残留步态");
                Near(740, b.Body.CenterX, .01, "目标准确");
            }
        });

        Run("左向收步启用真实转身图集时走完 128 格节奏表，匀速 20ms 共 2.56 秒回到待机", () =>
        {
            var set = AnimSet(PetActionState.Idle, PetActionState.RunLeft, PetActionState.RunRight);
            var world = MakeSingleWorld(out var floor, out _);
            var b = new AutonomousPetBrain(100, 100, 230 * .9, 230, new ScriptedRandom())
                { RecordedWalkEnabled = true, RecordedTurnLeftEnabled = true };
            LandOn(b, floor, world, true, 900);
            b.SetFrequency(ActivityFrequency.VeryEnergetic);
            void Tick(int ms) => b.Step(ms, world, CompanionMode.Lively, true, false, set);
            for (int i = 0; i < 400 && b.Phase != PetBehaviorPhase.Walk; i++) Tick(16);
            Eq(64, b.RecordedWalkFrame ?? -1, "左向从正面起步");
            var cells = new List<int>();
            int elapsed = 0, startMs = -1;
            while (elapsed < 9000 && b.Phase == PetBehaviorPhase.Walk)
            {
                if (b.RecordedTurnFrame is int cell)
                {
                    if (startMs < 0) startMs = elapsed;
                    if (cells.Count == 0 || cells[^1] != cell) cells.Add(cell);
                }
                Tick(5);
                elapsed += 5;
            }
            True(startMs >= 0, "左向收步应进入真实转身段");
            Eq(128, cells.Count, "转身图集 128 格全部走到");
            Eq(0, cells[0], "从停步姿势开始");
            Eq(127, cells[^1], "走到出场桥接末格");
            True(cells.Select((c, i) => c == i).All(ok => ok), "逐格递增不跳格");
            True(Math.Abs(elapsed - startMs - 2560) <= 10,
                $"转身段总时长应按匀速 20ms 共 2560ms（实测 {elapsed - startMs}ms）");
            Eq(PetBehaviorPhase.Idle, b.Phase, "结束后回到待机");
            True(b.RecordedTurnFrame == null, "结束后不残留转身帧");
        });

        Run("右向收步启用镜像转身图集时走完 128 格节奏表，匀速 20ms 共 2.56 秒回到待机", () =>
        {
            var set = AnimSet(PetActionState.Idle, PetActionState.RunLeft, PetActionState.RunRight);
            var world = MakeSingleWorld(out var floor, out _);
            var b = new AutonomousPetBrain(800, 500, 230.0 * 384 / 416, 230,
                new ScriptedRandom(0, 0, 0, 0, (185 - 160) / 400.0, .75))
                { RecordedWalkEnabled = true, RecordedTurnRightEnabled = true };
            LandOn(b, floor, world, true, 960);
            b.Personality.Update(new PetSettings(), 12, 1000);
            b.SetFrequency(ActivityFrequency.VeryEnergetic);
            void Tick(int ms) => b.Step(ms, world, CompanionMode.Lively, true, false, set);
            for (int i = 0; i < 400 && b.Phase != PetBehaviorPhase.Walk; i++) Tick(16);
            Eq(0, b.RecordedWalkFrame ?? -1, "右向从正面起步");
            var cells = new List<int>();
            int elapsed = 0, startMs = -1;
            while (elapsed < 9000 && b.Phase == PetBehaviorPhase.Walk)
            {
                if (b.RecordedTurnFrame is int cell)
                {
                    if (startMs < 0) startMs = elapsed;
                    if (cells.Count == 0 || cells[^1] != cell) cells.Add(cell);
                }
                Tick(5);
                elapsed += 5;
            }
            True(startMs >= 0, "右向收步应进入真实转身段");
            Eq(128, cells.Count, "镜像转身图集 128 格全部走到");
            Eq(0, cells[0], "从停步姿势开始");
            Eq(127, cells[^1], "走到出场桥接末格");
            True(cells.Select((c, i) => c == i).All(ok => ok), "逐格递增不跳格");
            True(Math.Abs(elapsed - startMs - 2560) <= 10,
                $"右向转身段总时长应按匀速 20ms 共 2560ms（实测 {elapsed - startMs}ms）");
            Eq(PetBehaviorPhase.Idle, b.Phase, "结束后回到待机");
            True(b.RecordedTurnFrame == null, "结束后不残留转身帧");
        });

        // 与 motions.gif 同身高，185px 走五步，208px 走六步。格号统一为方向内的 0～63。
        static (List<int> Steps, List<int> Return) RecordWalkEnd(int direction, int distance, int dt, CompanionMood mood)
        {
            var world = MakeSingleWorld(out var floor, out _);
            var set = AnimSet(PetActionState.Idle, PetActionState.RunLeft, PetActionState.RunRight);
            var random = new ScriptedRandom(0, 0, 0, 0, (distance - 160) / 400.0, direction < 0 ? 0 : .75);
            var b = new AutonomousPetBrain(800, 500, 230.0 * 384 / 416, 230, random) { RecordedWalkEnabled = true };
            LandOn(b, floor, world, true, 960);
            b.Personality.Update(new PetSettings(), mood == CompanionMood.Sleepy ? 1 : 12, 1000);
            if (mood == CompanionMood.Content) b.Personality.Pat(1000);
            b.SetFrequency(ActivityFrequency.VeryEnergetic);
            void Tick(int ms) => b.Step(ms, world, CompanionMode.Lively, true, false, set);
            for (int i = 0; i < 400 && b.Phase != PetBehaviorPhase.Walk; i++) Tick(16);
            int start = direction < 0 ? 64 : 0;
            Eq(start, b.RecordedWalkFrame ?? -1, "从对应方向的正面起步");
            Near(distance, b.WalkRemaining, .01, "散步路程");

            var steps = new List<int>();
            var turn = new List<int>();
            for (int ms = 0; ms < 9000 && b.Phase == PetBehaviorPhase.Walk; ms += dt)
            {
                int frame = (b.RecordedWalkFrame ?? -1) - start;
                if (frame >= 32)
                {
                    if (steps.Count == 0 || steps[^1] != frame) steps.Add(frame);
                }
                else if (steps.Count > 0)
                {
                    Near(960 + direction * distance, b.Body.CenterX, .01, "回正时脚下不再移动");
                    turn.Add(frame);
                }
                Tick(dt);
            }
            Eq(PetBehaviorPhase.Idle, b.Phase, "回正后恢复待机");
            return (steps, turn);
        }

        Run("视频散步左右奇偶步都以循环首格接回正，途中仍交替换脚", () =>
        {
            foreach (int direction in new[] { -1, 1 })
            foreach (int distance in new[] { 185, 208 })
            foreach (int dt in new[] { 5, 16, 33, 100 })
            foreach (var mood in new[] { CompanionMood.Calm, CompanionMood.Content, CompanionMood.Sleepy })
            {
                var (steps, turn) = RecordWalkEnd(direction, distance, dt, mood);
                string label = $"方向 {direction}，路程 {distance}，{dt}ms，{mood}";
                // 匀减速停稳后末段不再拖长：33ms 以上粗采样可能跳过末格，60Hz 实际播放仍以循环首格接回正。
                if (dt <= 16) Eq(32, steps[^1], $"回正前落脚 {label}");
                else True(steps[^1] >= 32, $"回正前落脚 {label}");
                Eq(31, turn[0], $"回正从衔接格开始 {label}");
                if (dt <= 16)
                {
                    True(steps.Contains(48), $"途中保留另一只支撑脚 {label}");
                    Eq(distance == 185 ? 47 : 63, steps[^2], $"两种收步脚都走到交叠处 {label}");
                }
            }
        });

        Run("视频回正先站稳，分区换向不抢帧，收尾停在正面", () =>
        {
            foreach (int direction in new[] { -1, 1 })
            {
                var mood = direction < 0 ? CompanionMood.Calm : CompanionMood.Content;
                var (_, turn) = RecordWalkEnd(direction, 185, 5, mood);
                // 左行到达后 35ms 才有下一张 GIF 采样，不能直接略过衔接格。
                Eq(31, turn[35 / 5], "停步时先稳住侧身");
                True(turn.Count * 5 is >= 600 and <= 700, "回正在 600～700ms 内完成");
                True(turn.TakeLast(6).All(f => f == 0), "接待机前至少 30ms 保持正面");
                for (int i = 10; i < turn.Count; i++)
                {
                    int previous = turn[i - 10];
                    if (previous is >= 13 and <= 20 or <= 5)
                        True(previous - turn[i] <= 2, $"换向和收尾 50ms 内最多推进两格，实际 {previous} → {turn[i]}");
                }

                var (_, live) = RecordWalkEnd(direction, 185, 17, mood);
                Eq(0, live[^1], "日常帧率完整回到正面");
                for (int i = 1; i < live.Count; i++)
                    True(live[i - 1] - live[i] is 0 or 1, "约 60Hz 不跳格、不反向");
            }
        });

        Run("转身、迈步和回正都允许直接托起，不残留散步画面", () =>
        {
            var set = AnimSet(PetActionState.Idle, PetActionState.RunLeft, PetActionState.RunRight, PetActionState.Fly);
            var world = MakeSingleWorld(out var floor, out _);
            for (int stage = 0; stage < 3; stage++)
            {
                var b = new AutonomousPetBrain(100, 100, 192, 208, new ScriptedRandom())
                    { RecordedWalkEnabled = true };
                LandOn(b, floor, world, true, 900);
                b.SetFrequency(ActivityFrequency.VeryEnergetic);
                bool reached = false;
                for (int i = 0; i < 750; i++)
                {
                    b.Step(16, world, CompanionMode.Lively, true, false, set);
                    if (b.RecordedWalkFrame is not int frame) continue;
                    reached = stage switch
                    {
                        0 => frame is >= 70 and < 90 && b.WalkRemaining > 150,
                        1 => frame >= 96 && b.WalkRemaining < 120,
                        _ => frame is >= 70 and < 90 && b.WalkRemaining < .01
                    };
                    if (reached) break;
                }
                True(reached, $"到达拖拽测试阶段 {stage}");
                b.BeginDrag(500, 180);
                True(b.RecordedWalkFrame == null, "立即释放散步画面");
                var step = b.Step(16, world, CompanionMode.Lively, true, false, set);
                Eq(PetBehaviorPhase.Dragged, step.Phase, "保持托起");
                True(b.RecordedWalkFrame == null, "托起期间不再走路");
            }
        });

        Run("三种步态按起步心情锁定，慵懒停留一次且双脚有支撑，掉帧仍到点", () =>
        {
            var set = AnimSet(PetActionState.Idle, PetActionState.RunLeft, PetActionState.RunRight);
            var world = MakeSingleWorld(out var floor, out _);
            foreach (var mood in new[] { CompanionMood.Content, CompanionMood.Calm, CompanionMood.Sleepy })
            foreach (double height in new[] { 115, 230, 345 })
            foreach (int dt in new[] { 16, 33, 100 })
            {
                var b = new AutonomousPetBrain(100, 100, height * .9, height, new ScriptedRandom());
                LandOn(b, floor, world, true, 900);
                b.Personality.Update(new PetSettings(), mood == CompanionMood.Sleepy ? 1 : 12, 1000);
                if (mood == CompanionMood.Content) b.Personality.Pat(1000);
                b.SetFrequency(ActivityFrequency.VeryEnergetic);
                for (int i = 0; i < 400 && b.Phase != PetBehaviorPhase.Walk; i++)
                    b.Step(16, world, CompanionMode.Lively, true, false, set);
                Near(160, b.WalkRemaining, .01, "初始路程");
                b.Personality.Pat(2000); // 行走途中改变心情不能让速度突变
                var p = new SpriteTimelinePlayer(manifest);
                p.Play(PetActionState.RunLeft);
                p.AlignLastStep(b.WalkRemaining, height);
                int stops = 0, elapsed = 0;
                bool stopped = false;
                double peak = 0;
                while (b.Phase == PetBehaviorPhase.Walk && elapsed < 4000)
                {
                    double previous = b.Body.CenterX;
                    var result = b.Step(dt, world, CompanionMode.Lively, true, false, set);
                    elapsed += dt;
                    if (b.Phase != PetBehaviorPhase.Walk) break;
                    if (elapsed is >= 200 and < 300) True(b.TurnProgress is < 1, "转身应包含完整中间姿势");
                    double speed = -result.VelocityX;
                    Near(previous - b.Body.CenterX, speed * dt / 1000, .001, "步伐与位移同步");
                    peak = Math.Max(speed, peak);
                    p.Advance(SpriteTimelinePlayer.StrideTime(speed * dt / 1000, height));
                    if (speed == 0)
                    {
                        if (!stopped) stops++;
                        True(b.TurnProgress == null && p.CurrentFrameIndex is 2 or 6, "停顿时收住脚");
                    }
                    stopped = speed == 0;
                }
                double expected = mood == CompanionMood.Content ? 175 : mood == CompanionMood.Calm ? 132 : 104;
                Near(expected, peak, .01, "步态速度");
                Eq(mood == CompanionMood.Sleepy ? 1 : 0, stops, "中途停留次数");
                Eq(PetBehaviorPhase.Idle, b.Phase, "按时结束");
                Near(740, b.Body.CenterX, .01, "精确落点");
            }
        });

        Run("困倦短窗沿不停步，长窗沿歇脚时窗口平移不改变剩余步数，切换安静立即停", () =>
        {
            var set = AnimSet(PetActionState.Idle, PetActionState.RunLeft, PetActionState.RunRight);
            foreach (var (width, interrupt) in new[] { (78, false), (500, false), (500, true) })
            {
                var world = MakeSingleWorld(out var floor, out var window);
                WorldSnapshot At(double left) => new(world.WorkAreas,
                    [floor, new PerchSurface(window.SurfaceId, SurfaceKind.WindowTop, left, left + width, 500)]);
                var initial = At(400);
                var b = NewBrain(new ScriptedRandom());
                LandOn(b, initial.Surfaces[1], initial, true, 408);
                b.Personality.Update(new PetSettings(), 2, 0);
                b.SetFrequency(ActivityFrequency.VeryEnergetic);
                for (int i = 0; i < 400 && b.Phase != PetBehaviorPhase.Walk; i++)
                    b.Step(16, initial, CompanionMode.Lively, true, false, set);
                Eq(PetBehaviorPhase.Walk, b.Phase, "开始向右散步");
                bool moved = false;
                int[] intervals = [7, 23, 16, 38, 125];
                var current = initial;
                for (int i = 0; i < 300 && b.Phase == PetBehaviorPhase.Walk; i++)
                {
                    var s = b.Step(intervals[i % intervals.Length], current, CompanionMode.Lively, true, false, set);
                    if (moved || s.Phase != PetBehaviorPhase.Walk || s.VelocityX != 0) continue;
                    True(width > 78, "短路程不安排停留");
                    double distance = b.WalkRemaining;
                    current = At(442);
                    b.Step(16, current, CompanionMode.Lively, true, false, set);
                    Near(distance, b.WalkRemaining, .001, "停留时目标与窗沿同步");
                    moved = true;
                    if (interrupt)
                    {
                        b.Step(16, current, CompanionMode.Quiet, true, false, set);
                        Eq(PetBehaviorPhase.Idle, b.Phase, "中止停留");
                    }
                }
                Eq(width == 500, moved, "停留条件");
                Eq(PetBehaviorPhase.Idle, b.Phase, "退出散步");
                if (!interrupt) Near(moved ? 610 : 476, b.Body.CenterX, .001, "到达窗口相对落点");
            }
        });

        Run("左右散步在不同路程、缩放和掉帧下均从支撑脚收步", () =>
        {
            foreach (var action in new[] { PetActionState.RunLeft, PetActionState.RunRight })
            foreach (double height in new[] { 115, 230, 345, 460, 690 })
            foreach (double distance in new[] { 40, 55.75, 128, 185, 300.25, 889 })
            foreach (double dt in new[] { 16, 33, 100 })
            {
                var p = new SpriteTimelinePlayer(manifest);
                p.Play(action);
                p.AlignLastStep(distance, height);
                double left = distance - AutonomousPetBrain.TurnBackDistance;
                while (left > 0)
                {
                    double moved = Math.Min(left, 175 * dt / 1000);
                    p.Advance(SpriteTimelinePlayer.StrideTime(moved, height));
                    left -= moved;
                }
                True(p.CurrentFrameIndex is 2 or 6, $"{action} 高 {height} 路程 {distance} 未站稳");
                Near(.5, p.FrameProgress, .001, "接地帧中段开始回正");
            }
        });

        Run("初始状态为 Idle 第 0 帧", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            Eq(PetActionState.Idle, p.CurrentState, "初始状态");
            Eq(0, p.CurrentFrameIndex, "初始帧下标");
            Eq(new GridCoord(0, 0), p.CurrentFrame, "初始帧坐标");
            True(!p.IsPlayingOneShot, "Idle 循环不应是一次性");
        });

        Run("循环动画按帧时长精确推进（Idle 620/520/620）", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            p.Advance(619); // Idle 第 0 帧时长 620，未到边界
            Eq(0, p.CurrentFrameIndex, "619ms 仍在第 0 帧");
            p.Advance(1); // 累计 620，进入第 1 帧
            Eq(1, p.CurrentFrameIndex, "620ms 应进入第 1 帧");
            Eq(new GridCoord(0, 4), p.CurrentFrame, "第 1 帧坐标");
            p.Advance(519); // 第 1 帧时长 520，未到边界
            Eq(1, p.CurrentFrameIndex, "再 519ms 仍在第 1 帧");
            p.Advance(1); // 进入第 2 帧
            Eq(2, p.CurrentFrameIndex, "再 1ms 应进入第 2 帧");
            Eq(new GridCoord(0, 5), p.CurrentFrame, "第 2 帧坐标");
        });

        Run("循环动画大 deltaMs 正确取模不卡死（Idle 周期 1760）", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            p.Advance(1_760_000 + 1200); // 1000 个整周期 + 1200ms
            Eq(2, p.CurrentFrameIndex, "整周期取模后 1200ms 应落在第 2 帧");
            Eq(new GridCoord(0, 5), p.CurrentFrame, "第 2 帧坐标");

            var p2 = new SpriteTimelinePlayer(manifest);
            p2.Advance(880_000_000); // 50 万个整周期
            Eq(0, p2.CurrentFrameIndex, "整周期数应回到第 0 帧");
        });

        Run("循环动画跨末帧回绕到首帧", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            p.Advance(1759); // Idle 周期 1760，落在末帧
            Eq(2, p.CurrentFrameIndex, "1759ms 应在末帧（下标 2）");
            p.Advance(1); // 达到整周期，回绕
            Eq(0, p.CurrentFrameIndex, "回绕后应回到第 0 帧");
        });

        Run("分步推进与整段推进结果一致", () =>
        {
            var a = new SpriteTimelinePlayer(manifest);
            a.Advance(600);
            a.Advance(700);
            var b = new SpriteTimelinePlayer(manifest);
            b.Advance(1300);
            Eq(b.CurrentFrameIndex, a.CurrentFrameIndex, "分步与整段帧下标应一致");
            Eq(b.CurrentFrame, a.CurrentFrame, "分步与整段帧坐标应一致");
        });

        Run("一次性动作播完自动回 Idle 并触发事件（Blink 3 帧）", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            var completed = new List<PetActionState>();
            p.OneShotCompleted += s => completed.Add(s);

            p.Play(PetActionState.Blink);
            Eq(PetActionState.Blink, p.CurrentState, "播放状态");
            True(p.IsPlayingOneShot, "Blink 应为一次性");
            Eq(new GridCoord(0, 1), p.CurrentFrame, "Blink 首帧坐标");

            p.Advance(249); // Blink 总时长 75+95+80=250，末帧尚未播完
            Eq(2, p.CurrentFrameIndex, "249ms 应停留在末帧（下标 2）");
            Eq(0, completed.Count, "末帧未播完不应触发事件");

            p.Advance(1); // 末帧播完
            Eq(PetActionState.Idle, p.CurrentState, "播完应切回 Idle");
            True(!p.IsPlayingOneShot, "切回 Idle 后不再是一次性");
            Eq(0, p.CurrentFrameIndex, "Idle 帧下标归零");
            Eq(new GridCoord(0, 0), p.CurrentFrame, "Idle 首帧坐标");
            Eq(1, completed.Count, "应触发一次 OneShotCompleted");
            Eq(PetActionState.Blink, completed[0], "事件参数应为刚播完的 Blink");
        });

        Run("一次性动作播完自动回 Idle 并触发事件（Wave 7 帧）", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            var completed = new List<PetActionState>();
            p.OneShotCompleted += s => completed.Add(s);

            p.Play(PetActionState.Wave);
            Eq(PetActionState.Wave, p.CurrentState, "播放状态");
            True(p.IsPlayingOneShot, "Wave 应为一次性");
            Eq(new GridCoord(3, 0), p.CurrentFrame, "Wave 首帧坐标");

            p.Advance(1179); // Wave 总时长 1180，末帧尚未播完
            Eq(6, p.CurrentFrameIndex, "1179ms 应停留在末帧（下标 6）");
            Eq(0, completed.Count, "末帧未播完不应触发事件");

            p.Advance(1); // 末帧播完
            Eq(PetActionState.Idle, p.CurrentState, "播完应切回 Idle");
            Eq(1, completed.Count, "应触发一次 OneShotCompleted");
            Eq(PetActionState.Wave, completed[0], "事件参数应为刚播完的 Wave");
        });

        Run("一次性动作大 deltaMs 立即播完回 Idle", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            var completed = new List<PetActionState>();
            p.OneShotCompleted += s => completed.Add(s);
            p.Play(PetActionState.Jump);
            p.Advance(100_000); // 远超 Jump 总时长
            Eq(PetActionState.Idle, p.CurrentState, "应切回 Idle");
            Eq(1, completed.Count, "应触发一次事件");
            Eq(PetActionState.Jump, completed[0], "事件参数应为 Jump");
        });

        Run("循环动画不触发 OneShotCompleted", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            int count = 0;
            p.OneShotCompleted += _ => count++;
            p.Advance(5000); // Idle 循环
            Eq(0, count, "循环动画不应触发一次性完成事件");
        });

        Run("未知状态回退 Idle", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            p.Play((PetActionState)999);
            Eq(PetActionState.Idle, p.CurrentState, "未知状态应回退 Idle");
            Eq(0, p.CurrentFrameIndex, "回退后帧下标归零");
            Eq(new GridCoord(0, 0), p.CurrentFrame, "回退后帧坐标");
        });

        Run("相同状态默认保持进度、restartIfSame 重置", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            p.Advance(620); // Idle 进入第 1 帧
            Eq(1, p.CurrentFrameIndex, "前置推进");
            p.Play(PetActionState.Idle, restartIfSame: false);
            Eq(1, p.CurrentFrameIndex, "相同状态默认应保持进度");
            p.Play(PetActionState.Idle, restartIfSame: true);
            Eq(0, p.CurrentFrameIndex, "restartIfSame=true 应重置到第 0 帧");

            p.Play(PetActionState.Wave);
            p.Advance(140); // Wave 进入第 1 帧
            Eq(1, p.CurrentFrameIndex, "Wave 前置推进");
            p.Play(PetActionState.Wave, restartIfSame: false);
            Eq(1, p.CurrentFrameIndex, "一次性相同状态默认保持进度");
            p.Play(PetActionState.Wave, restartIfSame: true);
            Eq(0, p.CurrentFrameIndex, "一次性 restartIfSame=true 应重置");
            True(p.IsPlayingOneShot, "重置后仍为一次性");
        });

        Run("Advance 对 NaN/Infinity/非正增量安全返回当前帧", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            p.Advance(620); // 进入第 1 帧
            var before = p.CurrentFrame;
            Eq(before, p.Advance(double.NaN), "NaN 应返回当前帧");
            Eq(before, p.Advance(double.PositiveInfinity), "正无穷应返回当前帧");
            Eq(before, p.Advance(double.NegativeInfinity), "负无穷应返回当前帧");
            Eq(before, p.Advance(-5), "负增量应返回当前帧");
            Eq(before, p.Advance(0), "零增量应返回当前帧");
            Eq(1, p.CurrentFrameIndex, "非法增量不应改变帧下标");
        });
    }

    // ---------- SettingsStore 测试 ----------

    private static void RunSettingsTests()
    {
        Console.WriteLine("[SettingsStore]");
        string root = Path.Combine(Path.GetTempPath(), "AnimaDeskTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Run("默认路径指向 %APPDATA%/AnimaDesk/settings.json", () =>
            {
                var store = new SettingsStore();
                string expected = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "AnimaDesk", "settings.json");
                Eq(expected, store.FilePath, "默认 FilePath");
            });

            Run("文件不存在时加载归一化默认设置", () =>
            {
                var store = new SettingsStore(Path.Combine(root, "missing", "settings.json"));
                var s = store.Load();
                Eq(1.0, s.Scale, "默认 Scale");
                Eq(CompanionMode.Lively, s.Mode, "默认 Mode");
                True(s.GazeFollowEnabled, "默认 GazeFollowEnabled");
                True(s.WindowPerchEnabled, "默认 WindowPerchEnabled");
                True(!s.ClickThroughEnabled, "默认 ClickThroughEnabled");
                Eq("https://chatgpt.com/", s.ChatUrl, "默认 ChatUrl");
                True(s.LastLeft is null, "默认 LastLeft");
                True(s.LastTop is null, "默认 LastTop");
            });

            Run("损坏 JSON 容错返回默认设置", () =>
            {
                string path = Path.Combine(root, "corrupt.json");
                File.WriteAllText(path, "{{{ 这不是合法 JSON !!!");
                var store = new SettingsStore(path);
                var s = store.Load(); // 不应抛异常
                Eq(1.0, s.Scale, "损坏文件回退默认 Scale");
                Eq(CompanionMode.Lively, s.Mode, "损坏文件回退默认 Mode");
            });

            Run("保存后重新加载字段一致（原子保存）", () =>
            {
                string path = Path.Combine(root, "settings.json");
                var store = new SettingsStore(path);
                var s = new PetSettings
                {
                    Scale = 1.5,
                    Mode = CompanionMode.Quiet,
                    Frequency = ActivityFrequency.Relaxed,
                    GazeFollowEnabled = false,
                    WindowPerchEnabled = false,
                    ClickThroughEnabled = true,
                    ChatUrl = "https://example.com/",
                    LastLeft = 10.5,
                    LastTop = 20.25
                };
                store.Save(s);
                True(File.Exists(path), "保存后文件应存在");

                var loaded = store.Load();
                Eq(1.5, loaded.Scale, "重载 Scale");
                Eq(ActivityFrequency.Relaxed, loaded.Frequency, "重载频率档位");
                Eq(CompanionMode.Quiet, loaded.Mode, "重载 Mode");
                True(!loaded.GazeFollowEnabled, "重载 GazeFollowEnabled");
                True(!loaded.WindowPerchEnabled, "重载 WindowPerchEnabled");
                True(loaded.ClickThroughEnabled, "重载 ClickThroughEnabled");
                Eq("https://example.com/", loaded.ChatUrl, "重载 ChatUrl");
                Eq(10.5, loaded.LastLeft, "重载 LastLeft");
                Eq(20.25, loaded.LastTop, "重载 LastTop");

                string text = File.ReadAllText(path);
                True(text.Contains("\"Quiet\""), "枚举应序列化为字符串");
                True(text.Contains('\n'), "JSON 应格式化缩进");
                Eq(0, Directory.GetFiles(root, "*.tmp").Length, "不应残留临时文件");
            });

            Run("只保留有界点播偏好，关闭记忆时清零", () =>
            {
                var habits = new SettingsStore(Path.Combine(root, "habits.json"));
                var pref = new PetSettings { RememberStudy = true, BubblesEnabled = true };
                for (int i = 0; i < 15; i++) pref.RememberSelection(PetActionState.ReadBook);
                pref.RememberSelection(PetActionState.Wave);
                habits.Save(pref);
                Eq(3, habits.Load().StudyBalance, "偏好封顶");
                pref.RememberStudy = false;
                habits.Save(pref);
                True(habits.Load().StudyBalance == 0 && habits.Load().BubblesEnabled, "关闭时清除偏好并保留气泡开关");
            });

            Run("自定义待机秒数保存、校验上下限，旧档位继续生效", () =>
            {
                var path = Path.Combine(root, "custom-frequency.json");
                var store = new SettingsStore(path);
                File.WriteAllText(path, """{"Frequency":"Custom","CustomIdleMinSeconds":7,"CustomIdleMaxSeconds":7}""");
                var settings = store.Load();
                Eq("Custom", settings.Frequency.ToString(), "识别自定义频率");
                store.Save(settings);
                using var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                Eq(7, saved.RootElement.GetProperty("CustomIdleMinSeconds").GetInt32(), "相等值可保存");
                Eq(7, saved.RootElement.GetProperty("CustomIdleMaxSeconds").GetInt32(), "固定时长可保存");
                True(PetSettings.ValidIdleRange(2, 120), "两端可取");
                True(!PetSettings.ValidIdleRange(1, 12) && !PetSettings.ValidIdleRange(2, 121) &&
                    !PetSettings.ValidIdleRange(8, 3), "拒绝越界和倒置");
                settings.CustomIdleMaxSeconds = 2;
                settings.Normalize();
                Eq(PetSettings.DefaultIdleMin, settings.CustomIdleMinSeconds, "错误输入成对恢复下界");
                Eq(PetSettings.DefaultIdleMax, settings.CustomIdleMaxSeconds, "错误输入成对恢复上界");
            });

            Run("停放模式随设置保存，升级旧文件保留频率、飞行和停靠偏好", () =>
            {
                string path = Path.Combine(root, "parking.json");
                var store = new SettingsStore(path);
                File.WriteAllText(path, """{"Frequency":"Energetic","AllowRandomFlight":true,"WindowPerchEnabled":true}""");
                var settings = store.Load();
                Eq(ParkingMode.FreeHover, settings.Parking, "旧配置默认自由悬停");
                settings.Parking = ParkingMode.StandInPlace;
                True(!settings.ActiveFlightPreference, "旧设置默认不从站立点飞走");
                settings.ActiveFlightPreference = true;
                store.Save(settings);
                var loaded = store.Load();
                Eq(ParkingMode.StandInPlace, loaded.Parking, "记住原地站立");
                True(loaded.ActiveFlightPreference, "站立时主动飞行偏好已保存");
                loaded.ActiveFlightPreference = false;
                loaded.Parking = (ParkingMode)99;
                loaded.Normalize();
                Eq(ParkingMode.FreeHover, loaded.Parking, "异常枚举安全回退");
                Eq(ActivityFrequency.Energetic, loaded.Frequency, "频率不变");
                True(loaded.AllowRandomFlight && loaded.WindowPerchEnabled, "原有偏好不被覆盖");
            });

            Run("重复保存原子覆盖旧文件", () =>
            {
                string path = Path.Combine(root, "overwrite.json");
                var store = new SettingsStore(path);
                store.Save(new PetSettings { Scale = 1.25, Mode = CompanionMode.Quiet });
                store.Save(new PetSettings { Scale = 1.75, Mode = CompanionMode.Lively });
                var loaded = store.Load();
                Eq(1.75, loaded.Scale, "覆盖后 Scale");
                Eq(CompanionMode.Lively, loaded.Mode, "覆盖后 Mode");
                Eq(0, Directory.GetFiles(root, "*.tmp").Length, "覆盖后不应残留临时文件");
            });

            Run("保存时归一化越界参数（就地钳制）", () =>
            {
                string path = Path.Combine(root, "normalize.json");
                var store = new SettingsStore(path);

                var big = new PetSettings { Scale = 99 };
                store.Save(big);
                Eq(2.0, big.Scale, "Scale 上限钳制（就地）");
                Eq(2.0, store.Load().Scale, "Scale 上限钳制（重载）");

                var small = new PetSettings { Scale = 0.1 };
                store.Save(small);
                Eq(0.5, small.Scale, "Scale 下限钳制");

                var nan = new PetSettings { Scale = double.NaN };
                store.Save(nan);
                Eq(1.0, nan.Scale, "NaN Scale 回退 1.0");

                var badUrl = new PetSettings { ChatUrl = "ftp://bad.example" };
                store.Save(badUrl);
                Eq("https://chatgpt.com/", badUrl.ChatUrl, "非法 ChatUrl 回退默认");
            });

            Run("加载时归一化手改的越界参数", () =>
            {
                string path = Path.Combine(root, "loadnorm.json");
                File.WriteAllText(path, "{\"Scale\":50,\"Mode\":\"Quiet\",\"ChatUrl\":\"https://x.com/\"}");
                var store = new SettingsStore(path);
                var s = store.Load();
                Eq(2.0, s.Scale, "加载时 Scale 应钳制到上限");
                Eq(CompanionMode.Quiet, s.Mode, "加载时 Mode 应正确解析");
            });

            Run("保存自动创建多级父目录", () =>
            {
                string path = Path.Combine(root, "a", "b", "c", "settings.json");
                var store = new SettingsStore(path);
                store.Save(new PetSettings { Scale = 1.1 });
                True(File.Exists(path), "应自动创建父目录并写入");
                Eq(1.1, store.Load().Scale, "新建目录下重载 Scale");
            });
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 清理失败不影响测试结果 */ }
        }
    }

    // ---------- AutonomousPetBrain 测试 ----------

    // 单屏世界：一块任务栏地面 + 一个可见窗口上沿。
    private static WorldSnapshot MakeSingleWorld(out PerchSurface floor, out PerchSurface window)
    {
        floor = new PerchSurface(-1, SurfaceKind.TaskbarFloor, 0, 1920, 1040);
        window = new PerchSurface(100, SurfaceKind.WindowTop, 400, 900, 500);
        return new WorldSnapshot(
            new[] { new ScreenRect(0, 0, 1920, 1040) },
            new[] { floor, window });
    }

    private static AutonomousPetBrain NewBrain(Random? random = null)
        => new(100, 100, 192, 208, random);

    // 用 ForceFlyTo 把桌宠稳稳落到指定平台（落定后回 Idle 并绑定该平台）。
    private static void LandOn(
        AutonomousPetBrain brain, PerchSurface surface, WorldSnapshot world,
        bool windowPerchEnabled, double centerX, CompanionMode mode = CompanionMode.Quiet)
    {
        brain.ForceFlyTo(surface, centerX);
        for (int i = 0; i < 4000; i++)
        {
            brain.Step(16, world, mode, windowPerchEnabled);
            if (brain.Phase == PetBehaviorPhase.Idle && brain.Body.PerchedSurfaceId == surface.SurfaceId)
                return;
        }
        throw new Exception($"未能落到目标平台 {surface.SurfaceId}");
    }

    // 在近缝处落脚后推进 Lively，观察是否发生指定方向的跨屏散步；一旦飞走则放弃本轮。
    private static bool WatchWalkCross(
        AutonomousPetBrain brain, WorldSnapshot world, long fromId, long toId)
    {
        long? prev = brain.Body.PerchedSurfaceId;
        for (int i = 0; i < 2500; i++) // 覆盖适中档最长 35 秒等待及跨屏时间
        {
            brain.Step(16, world, CompanionMode.Lively, true);
            var now = brain.Body.PerchedSurfaceId;
            if (brain.Phase == PetBehaviorPhase.Walk && prev == fromId && now == toId)
                return true;
            prev = now;
            if (brain.Phase == PetBehaviorPhase.Fly)
                return false;
        }
        return false;
    }

    private static void RunBrainTests()
    {
        Console.WriteLine("[AutonomousPetBrain]");

        Run("落地对齐：脚底 FootY 精确等于平台 TopY（地面与窗口上沿）", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain(new Random(1));
            LandOn(b, floor, world, true, 700);
            Eq(PetBehaviorPhase.Idle, b.Phase, "落地后阶段");
            Eq(floor.SurfaceId, b.Body.PerchedSurfaceId, "落地绑定地面");
            Near(floor.TopY, b.Body.FootY, 0.5, "地面脚底对齐");

            var b2 = NewBrain(new Random(2));
            LandOn(b2, window, world, true, 650);
            Eq(window.SurfaceId, b2.Body.PerchedSurfaceId, "落地绑定窗口");
            Near(window.TopY, b2.Body.FootY, 0.5, "窗口脚底对齐");
            Near(window.TopY - 208 * AutonomousPetBrain.FootRatio, b2.Body.Top, 0.5, "窗口 Top 对齐");
        });

        Run("窗口跟随：停靠 WindowTop 时窗口平移 (dx,dy) 桌宠同步跟随", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain(new Random(3));
            LandOn(b, window, world, true, 650);
            double beforeLeft = b.Body.Left, beforeTop = b.Body.Top;

            const double dx = 60, dy = -40;
            var movedWindow = new PerchSurface(window.SurfaceId, SurfaceKind.WindowTop,
                window.Left + dx, window.Right + dx, window.TopY + dy);
            var movedWorld = new WorldSnapshot(
                new[] { new ScreenRect(0, 0, 1920, 1040) },
                new[] { floor, movedWindow });

            var r = b.Step(16, movedWorld, CompanionMode.Quiet, true);
            Near(beforeLeft + dx, b.Body.Left, 0.5, "跟随水平位移");
            Near(beforeTop + dy, b.Body.Top, 0.5, "跟随竖直位移");
            Near(movedWindow.TopY, b.Body.FootY, 0.5, "跟随后脚底仍紧贴新 TopY");
            Eq(window.SurfaceId, r.PerchedSurfaceId, "跟随不解除绑定");
        });

        Run("窗口消失自动扑翅接住：Fall -> WingCatch(DragHover) -> 稳落地面回 Idle", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain(new Random(4));
            LandOn(b, window, world, true, 650);

            var floorOnly = new WorldSnapshot(
                new[] { new ScreenRect(0, 0, 1920, 1040) },
                new[] { floor });

            bool sawFall = false, sawWingCatch = false, wingRequestedHover = false;
            double maxFoot = double.MinValue;
            bool landed = false;
            for (int i = 0; i < 2000; i++)
            {
                var r = b.Step(16, floorOnly, CompanionMode.Quiet, true);
                maxFoot = Math.Max(maxFoot, b.Body.FootY);
                if (r.Phase == PetBehaviorPhase.Fall) sawFall = true;
                if (r.Phase == PetBehaviorPhase.WingCatch)
                {
                    sawWingCatch = true;
                    if (r.RequestedAnimation == PetActionState.DragHover) wingRequestedHover = true;
                }
                if (r.Phase == PetBehaviorPhase.Idle && r.PerchedSurfaceId == floor.SurfaceId)
                {
                    landed = true;
                    break;
                }
            }
            True(sawFall, "窗口消失应先解除停靠进入 Fall");
            True(sawWingCatch, "持续下落应自动转入 WingCatch");
            True(wingRequestedHover, "WingCatch 应请求 DragHover 展开龙翼");
            True(landed, "最终应稳稳落到地面回 Idle");
            Near(floor.TopY, b.Body.FootY, 0.5, "落地脚底对齐地面");
            True(maxFoot <= floor.TopY + 0.5, $"绝不掉出地面（最大脚底 {maxFoot}）");
        });

        Run("关闭 windowPerchEnabled：停在窗口的桌宠立即离窗扑翅安全落到地面", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain(new Random(5));
            LandOn(b, window, world, true, 650);
            Eq(window.SurfaceId, b.Body.PerchedSurfaceId, "前置停靠在窗口");

            bool landedFloor = false;
            double maxFoot = double.MinValue;
            for (int i = 0; i < 2000; i++)
            {
                var r = b.Step(16, world, CompanionMode.Quiet, false); // 开关关闭
                maxFoot = Math.Max(maxFoot, b.Body.FootY);
                if (r.Phase == PetBehaviorPhase.Idle && r.PerchedSurfaceId == floor.SurfaceId)
                {
                    landedFloor = true;
                    break;
                }
            }
            True(landedFloor, "关闭开关后应安全落到地面");
            Eq(floor.SurfaceId, b.Body.PerchedSurfaceId, "最终绑定地面而非窗口");
            Near(floor.TopY, b.Body.FootY, 0.5, "落地脚底对齐");
            True(maxFoot <= floor.TopY + 0.5, "绝不掉出地面");
        });

        Run("拖拽与松手：BeginDrag->Dragged，高空甩出 EndDrag->Fall->WingCatch 安全落地", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain(new Random(6));
            b.BeginDrag(300, 200);
            Eq(PetBehaviorPhase.Dragged, b.Phase, "BeginDrag 进入 Dragged");
            True(b.Body.PerchedSurfaceId is null, "拖拽清空平台绑定");
            Near(0, b.Body.VelocityX, 1e-9, "拖拽清空水平速度");
            Near(0, b.Body.VelocityY, 1e-9, "拖拽清空竖直速度");

            // 松手点选在地面正上方且不在窗口水平范围内（中心 1500），确保一路落到地面。
            b.UpdateDrag(1500 - 96, 100, 500, 0); // 高空甩出，footY≈300 远离任何平台
            b.EndDrag(world, true);
            Eq(PetBehaviorPhase.Fall, b.Phase, "高空松手进入 Fall");

            double maxFoot = double.MinValue;
            bool landed = false, sawFall = false, sawWingCatch = false;
            for (int i = 0; i < 2000; i++)
            {
                var r = b.Step(16, world, CompanionMode.Quiet, true);
                maxFoot = Math.Max(maxFoot, b.Body.FootY);
                if (r.Phase == PetBehaviorPhase.Fall) sawFall = true;
                if (r.Phase == PetBehaviorPhase.WingCatch) sawWingCatch = true;
                if (r.Phase == PetBehaviorPhase.Idle && r.PerchedSurfaceId == floor.SurfaceId)
                {
                    landed = true;
                    break;
                }
            }
            True(sawFall, "高空松手应先经历 Fall");
            True(sawWingCatch, "持续下落应自动扑翅转入 WingCatch");
            True(landed, "高空甩手后应扑翅安全落到地面");
            True(maxFoot <= floor.TopY + 0.5, "绝不掉出屏幕");
            Near(floor.TopY, b.Body.FootY, 0.5, "落地脚底对齐");
        });

        Run("桌面空白处轻放保持原位，长时间活泼模式、点击和睡醒后仍不掉落", () =>
        {
            var world = MakeSingleWorld(out _, out _);
            var b = NewBrain(new Random(47));
            b.BeginDrag(100, 100);
            b.UpdateDrag(1050, 245, 15, -17);
            b.EndDrag(world, true);
            Eq(PetBehaviorPhase.Idle, b.Phase, "轻放应原地待机");
            b.EnterSleep();
            b.Step(40, world, CompanionMode.Lively, true);
            Eq(PetBehaviorPhase.Sleep, b.Phase, "睡眠不掉落");
            b.WakeUp();
            b.NotifyOneShotStarted(PetActionState.Wave);
            b.NotifyOneShotCompleted();
            for (int i = 0; i < 3000; i++)
            {
                var r = b.Step(50, world, CompanionMode.Lively, true);
                Near(1050, r.Left, 0.001, "横坐标");
                Near(245, r.Top, 0.001, "纵坐标");
                True(r.PerchedSurfaceId is null && !r.JustLanded, "不假冒落台");
            }
        });

        Run("副屏空白区轻放靠近屏幕顶部时露出全身", () =>
        {
            var world = new WorldSnapshot([new ScreenRect(-1600, 210, 0, 1100)], []);
            var b = NewBrain();
            b.BeginDrag(-800, 143);
            b.EndDrag(world, true);
            Near(210, b.Body.Top, 0.01, "以副屏顶部为界");
            Near(-800, b.Body.Left, 0.01, "保留 x");
        });

        Run("副屏窗顶净空按实际身高过滤，缩放后不再停靠过高窗沿", () =>
        {
            var edge = new PerchSurface(9, SurfaceKind.WindowTop, -1200, -200, 420);
            var floor = new PerchSurface(-1, SurfaceKind.TaskbarFloor, -1400, 0, 1200);
            var world = new WorldSnapshot([new ScreenRect(-1400, 200, 0, 1200)], [floor, edge]);
            var b = NewBrain();
            b.BeginDrag(-900, 420 - 208 * AutonomousPetBrain.FootRatio);
            b.EndDrag(world, true);
            Eq(9L, b.Body.PerchedSurfaceId!.Value, "小尺寸可完整站立");
            b.SyncBodyGeometry(-900, 420 - 330 * AutonomousPetBrain.FootRatio, 280, 330, world, true);
            b.EndDrag(world, true);
            True(b.Body.PerchedSurfaceId is null && b.Body.Top >= 200, "放大后不再挡脸");
            b.ForceFlyTo(edge, -800);
            for (int i = 0; i < 200; i++) b.Step(20, world, CompanionMode.Quiet, true);
            Eq(-1L, b.Body.PerchedSurfaceId!.Value, "过高目的地不可落脚");
        });

        Run("净空只够坐时沿副屏顶边飞入、坐下、读书、互动、离开均不截头", () =>
        {
            var edge = new PerchSurface(18, SurfaceKind.WindowTop, -1100, -400, 380);
            var floor = new PerchSurface(-1, SurfaceKind.TaskbarFloor, -1400, 0, 1200);
            WorldSnapshot World(double y) => new([new ScreenRect(-1400, 200, 0, 1200), new ScreenRect(0, 0, 1400, 1000)],
                [floor, edge with { TopY = y }]);
            var b = NewBrain(new ScriptedRandom());
            var set = AnimSet(PetActionState.Fly, PetActionState.Idle, PetActionState.SitDangle,
                PetActionState.ReadBook, PetActionState.Wave, PetActionState.Land);
            var world = World(380);
            LandOn(b, floor, world, true, -700);
            BehaviorStepResult Tick()
            {
                var step = b.Step(16, world, CompanionMode.Quiet, true, true, set);
                True(step.Top >= 200, $"坐姿全程保留头顶，实际 {step.Top}");
                return step;
            }
            b.ForceFlyTo(edge, -700);
            for (int i = 0; i < 180 && b.Phase == PetBehaviorPhase.Fly; i++)
            {
                var step = Tick();
                if (!step.JustLanded) continue;
                Eq(PetActionState.SitDangle, step.RequestedAnimation, "直接坐下");
                break;
            }
            Eq(edge.SurfaceId, b.Body.PerchedSurfaceId, "允许坐在净空 180 的窗沿");
            var seated = Tick();
            True(!seated.AllowGaze && !seated.AllowBlink, "禁用站姿眼神和眨眼");
            b.NotifyOneShotStarted(PetActionState.ReadBook);
            for (int i = 0; i < 60; i++) Near(seated.Top, Tick().Top, .01, "阅读不重复下沉");
            b.NotifyOneShotCompleted();
            Eq(PetActionState.SitDangle, Tick().RequestedAnimation, "阅读结束仍坐姿");
            b.NotifyOneShotStarted(PetActionState.Wave);
            Tick();
            b.NotifyOneShotCompleted();
            Tick();
            world = World(372);
            Near(seated.Top - 8, Tick().Top, .01, "随窗移动");
            b.ForceFlyTo(floor, -700);
            for (int i = 0; i < 180; i++) Tick();
            Eq(floor.SurfaceId, b.Body.PerchedSurfaceId, "离开坐姿正常落地");
        });

        Run("缺坐姿素材、坐姿仍超高、角色放大三种情况不能挤进窗沿", () =>
        {
            var floor = new PerchSurface(-1, SurfaceKind.TaskbarFloor, 0, 1920, 1000);
            var edge = new PerchSurface(48, SurfaceKind.WindowTop, 300, 1100, 180);
            var b = NewBrain();
            var set = AnimSet(PetActionState.Idle, PetActionState.SitDangle, PetActionState.Fly);
            WorldSnapshot World(double y) => new([new ScreenRect(0, 0, 1920, 1000)], [floor, edge with { TopY = y }]);
            void TrySeat(double y, bool hasSeat)
            {
                b.Step(16, World(y), CompanionMode.Quiet, true, false, hasSeat ? set : null);
                b.BeginDrag(500, y - 208 * .785);
                b.EndDrag(World(y), true);
            }
            TrySeat(180, false);
            True(b.Body.PerchedSurfaceId == null, "旧角色需完整站立高度");
            TrySeat(150, true);
            True(b.Body.PerchedSurfaceId == null, "坐姿也会遮挡");
            TrySeat(180, true);
            Eq(edge.SurfaceId, b.Body.PerchedSurfaceId, "松手时按坐姿吸附");
            b.SyncBodyGeometry(500, -150, 360, 390, World(180), true);
            True(b.Body.PerchedSurfaceId == null && b.Body.Top >= 0, "放大后退出并留在可见区");
        });

        Run("重启时就识别坐姿窗沿，站立和悬停模式都能恢复跟随", () =>
        {
            foreach (var parking in Enum.GetValues<ParkingMode>())
            {
                var edge = new PerchSurface(82, SurfaceKind.WindowTop, 400, 1000, 180);
                var world = new WorldSnapshot([new ScreenRect(0, 0, 1920, 1000)], [edge]);
                var set = AnimSet(PetActionState.Idle, PetActionState.SitDangle, PetActionState.Fly);
                var b = new AutonomousPetBrain(500, 180 - 208 * .785, 192, 208);
                b.RestoreParking(new PetSettings { Parking = parking }, world, set);
                var step = b.Step(16, world, CompanionMode.Quiet, true, false, set);
                Eq(82L, step.PerchedSurfaceId, "启动时绑定");
                Eq(PetActionState.SitDangle, step.RequestedAnimation, "首帧坐姿");
                Near(180 - 208 * .785, step.Top, .01, "恢复位置不偏移");
            }
        });

        Run("窗沿上下移动跨过站姿高度时，平滑坐下起身，不能瞬移整段裙摆高度", () =>
        {
            var floor = new PerchSurface(-1, SurfaceKind.TaskbarFloor, 0, 1920, 1000);
            var b = NewBrain();
            var set = AnimSet(PetActionState.Idle, PetActionState.SitDangle, PetActionState.Fly);
            var edge = new PerchSurface(80, SurfaceKind.WindowTop, 400, 1000, 202);
            WorldSnapshot World(double y) => new([new ScreenRect(0, 0, 1920, 1000)], [floor, edge with { TopY = y }]);
            LandOn(b, edge, World(202), true, 650);
            double last = b.Body.Top;
            foreach (double y in new[] { 200, 202 })
            {
                for (int i = 0; i < 25; i++)
                {
                    var step = b.Step(16, World(y), CompanionMode.Quiet, true, false, set);
                    True(step.Top >= 0 && Math.Abs(step.Top - last) < 5, $"跨站姿临界高度 {last} → {step.Top}");
                    last = step.Top;
                }
                Near(y - 208 * (y == 200 ? .785 : .965), last, .02, "动作结束落在正确高度");
            }
        });

        Run("从高屏飞向错位副屏，跨边界前降低飞行高度给头部留足空间", () =>
        {
            var from = new PerchSurface(19, SurfaceKind.WindowTop, 100, 500, 210);
            var to = new PerchSurface(20, SurfaceKind.WindowTop, 1200, 1800, 480);
            var world = new WorldSnapshot([new ScreenRect(0, 0, 1000, 1080), new ScreenRect(1000, 300, 2000, 1380)], [from, to]);
            var b = NewBrain();
            LandOn(b, from, world, true, 300);
            b.ForceFlyTo(to, 1500);
            for (int i = 0; i < 180; i++)
            {
                var step = b.Step(16, world, CompanionMode.Quiet, true, false,
                    AnimSet(PetActionState.Fly, PetActionState.SitDangle));
                if (b.Body.CenterX >= 1000) True(step.Top >= 300, "进入副屏时不可截头");
            }
            Eq(20L, b.Body.PerchedSurfaceId, "进入副屏坐下");
        });

        Run("飞行过程中窗口移动，落点跟随最新的窗口坐标", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain();
            b.ForceFlyTo(window, 650);
            b.Step(50, world, CompanionMode.Quiet, true);
            var moved = window with { TopY = 610, Left = 1000, Right = 1500 };
            var changed = new WorldSnapshot(world.WorkAreas, [floor, moved]);
            for (int i = 0; i < 100 && b.Phase == PetBehaviorPhase.Fly; i++)
                b.Step(50, changed, CompanionMode.Quiet, true);
            Near(610, b.Body.FootY, .001, "按实际窗沿高度着陆");
            True(b.Body.CenterX >= 1000, "落在移动后的窗口");
        });

        Run("默认适中档等待 18 秒才首次决策", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain(new ScriptedRandom());
            LandOn(b, floor, world, true, 560);
            for (int i = 0; i < 179; i++)
                Eq(PetBehaviorPhase.Idle, b.Step(100, world, CompanionMode.Quiet, true).Phase, "不能提前触发");
            Eq(PetBehaviorPhase.Emote, b.Step(100, world, CompanionMode.Quiet, true).Phase, "按时触发");
        });

        Run("四档活跃频率在上下界内触发，切档重置当前倒计时", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            foreach (var (frequency, min, max) in new[]
            {
                (ActivityFrequency.Relaxed, 35, 70),
                (ActivityFrequency.Moderate, 18, 35),
                (ActivityFrequency.Energetic, 8, 15),
                (ActivityFrequency.VeryEnergetic, 3, 6)
            })
            foreach (var sample in new[] { 0.0, 0.999999 })
            {
                var b = NewBrain(new ScriptedRandom(0, 0, 0, sample));
                b.BeginDrag(400, floor.TopY - 208 * AutonomousPetBrain.FootRatio);
                b.EndDrag(world, true);
                b.SetFrequency(frequency == ActivityFrequency.Relaxed ? ActivityFrequency.Energetic : ActivityFrequency.Relaxed);
                b.Step(80, world, CompanionMode.Quiet, true);
                b.SetFrequency(frequency);
                int ticks = (sample == 0 ? min : max) * 10;
                for (int i = 1; i < ticks; i++)
                    Eq(PetBehaviorPhase.Idle, b.Step(100, world, CompanionMode.Quiet, true).Phase, "切档后不能提前");
                Eq(PetBehaviorPhase.Emote, b.Step(100, world, CompanionMode.Quiet, true).Phase, "触发安静动作");
            }
        });

        Run("自定义固定间隔在阅读结束后生效，重复同步或无效输入不重置", () =>
        {
            var world = MakeSingleWorld(out _, out _);
            var b = NewBrain(new ScriptedRandom());
            b.SetParkingMode(ParkingMode.StandInPlace, world, true);
            var set = AnimSet(PetActionState.Think, PetActionState.ReadBook);
            var settings = new PetSettings { Frequency = ActivityFrequency.Custom, CustomIdleMinSeconds = 2, CustomIdleMaxSeconds = 2 };
            BehaviorStepResult Tick() => b.Step(100, world, CompanionMode.Quiet, true, false, set);
            b.NotifyOneShotStarted(PetActionState.ReadBook);
            Tick();
            b.SetFrequency(settings);
            for (int i = 0; i < 60; i++) Eq(PetBehaviorPhase.Activity, Tick().Phase, "保留在读内容");
            b.NotifyOneShotCompleted();
            for (int i = 1; i < 20; i++)
            {
                if (i == 5) b.SetFrequency(settings);
                if (i == 10) { settings.CustomIdleMaxSeconds = 1; b.SetFrequency(settings); }
                Eq(PetBehaviorPhase.Idle, Tick().Phase, "不提前触发");
            }
            Eq(PetActionState.Think, Tick().RequestedAnimation, "2 秒准时触发");
        });

        Run("轻放后悬停沿用拖拽时的 Fly，触摸结束后返回 Fly，素材缺失则待机", () =>
        {
            var world = MakeSingleWorld(out _, out _);
            var b = NewBrain();
            var animations = new HashSet<PetActionState> { PetActionState.Idle, PetActionState.Fly };
            BehaviorStepResult Tick() => b.Step(16, world, CompanionMode.Lively, true, false, animations);
            b.BeginDrag(1200, 180);
            Eq(PetActionState.Fly, Tick().RequestedAnimation, "抓起时振翅");
            b.EndDrag(world, true);
            True(Tick().RequestedAnimation is null, "松手不重启振翅");
            b.NotifyOneShotStarted(PetActionState.Wave);
            Eq(PetActionState.Wave, Tick().RequestedAnimation, "互动");
            b.NotifyOneShotCompleted();
            Eq(PetActionState.Fly, Tick().RequestedAnimation, "恢复悬停");
            animations.Remove(PetActionState.Fly);
            Eq(PetActionState.Idle, Tick().RequestedAnimation, "未安装飞行图的角色回退待机");
        });

        Run("甩出时已展开的龙翼不断帧，缺飞行图时由大脑发出收翅和接住请求", () =>
        {
            var world = MakeSingleWorld(out _, out _);
            foreach (bool hasFly in new[] { true, false })
            {
                var animations = new HashSet<PetActionState> { PetActionState.Idle, PetActionState.DragHover };
                if (hasFly) animations.Add(PetActionState.Fly);
                var b = NewBrain();
                BehaviorStepResult Tick() => b.Step(16, world, CompanionMode.Lively, true, false, animations);
                b.BeginDrag(1200, 60);
                Eq(hasFly ? PetActionState.Fly : PetActionState.DragHover, Tick().RequestedAnimation, "拖拽");
                b.UpdateDrag(1210, 60, 500, 0);
                b.EndDrag(world, true);
                var step = Tick();
                Eq(PetBehaviorPhase.Fall, step.Phase, "甩出后先下落");
                Eq<PetActionState?>(hasFly ? null : PetActionState.Idle, step.RequestedAnimation, "下落时只收起旧图");
                for (int i = 0; i < 100 && step.Phase == PetBehaviorPhase.Fall; i++)
                {
                    step = Tick();
                    if (step.Phase == PetBehaviorPhase.Fall)
                        True(step.RequestedAnimation is null, "下落时不重播");
                }
                Eq(PetBehaviorPhase.WingCatch, step.Phase, "展开龙翼接住");
                Eq<PetActionState?>(hasFly ? null : PetActionState.DragHover, step.RequestedAnimation, "新图持续振翅，旧图重新展开");
            }
        });

        Run("同高飞行不再拱起，斜向滑翔全程无反向跳跃", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain();
            LandOn(b, floor, world, true, 320);
            foreach (var target in new[] { floor, window, floor })
            {
                double start = b.Body.FootY;
                b.ForceFlyTo(target, target == floor ? 1280 : 630);
                for (int i = 0; i < 200 && b.Phase == PetBehaviorPhase.Fly; i++)
                {
                    double prev = b.Body.FootY;
                    b.Step(20, world, CompanionMode.Quiet, true);
                    True(b.Body.FootY >= Math.Min(prev, target.TopY) - .001 &&
                         b.Body.FootY <= Math.Max(prev, target.TopY) + .001, $"从 {start} 单调滑到 {target.TopY}");
                }
                Near(target.TopY, b.Body.FootY, .001, "落点");
            }
        });

        Run("拖拽轻放：脚底贴近平台且速度不大时 EndDrag 直接吸附落台回 Idle", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain(new Random(7));
            b.BeginDrag(400, 300);
            double top = floor.TopY - 208 * AutonomousPetBrain.FootRatio; // 脚底恰在地面
            b.UpdateDrag(500 - 96, top, 0, 0);
            b.EndDrag(world, true);
            Eq(PetBehaviorPhase.Idle, b.Phase, "轻放直接回 Idle");
            Eq(floor.SurfaceId, b.Body.PerchedSurfaceId, "轻放绑定地面");
            Near(floor.TopY, b.Body.FootY, 0.5, "轻放脚底对齐");
        });

        Run("甩手速度柔和钳制到 |v|<=900 px/s", () =>
        {
            var world = MakeSingleWorld(out _, out _);
            var b = NewBrain(new Random(8));
            b.BeginDrag(300, 200);
            b.UpdateDrag(300, 200, 5000, -9999);
            Near(900, b.Body.VelocityX, 1e-9, "水平甩手速度上限");
            Near(-900, b.Body.VelocityY, 1e-9, "竖直甩手下限");
        });

        Run("双屏无缝跨屏散步：左右互跨 x=2560 边界并更新 PerchedSurfaceId", () =>
        {
            var left = new PerchSurface(-1, SurfaceKind.TaskbarFloor, 0, 2560, 1400);
            var right = new PerchSurface(-2, SurfaceKind.TaskbarFloor, 2560, 5120, 1400);
            var world = new WorldSnapshot(
                new[] { new ScreenRect(0, 0, 2560, 1400), new ScreenRect(2560, 0, 5120, 1400) },
                new[] { left, right });

            var rng = new Random(20261228);
            bool rightToLeft = false, leftToRight = false;
            for (int round = 0; round < 80 && (!rightToLeft || !leftToRight); round++)
            {
                if (!rightToLeft)
                {
                    var b = new AutonomousPetBrain(100, 100, 192, 208, rng);
                    LandOn(b, right, world, true, 2600, CompanionMode.Lively);
                    rightToLeft = WatchWalkCross(b, world, right.SurfaceId, left.SurfaceId);
                }
                if (!leftToRight)
                {
                    var b = new AutonomousPetBrain(100, 100, 192, 208, rng);
                    LandOn(b, left, world, true, 2520, CompanionMode.Lively);
                    leftToRight = WatchWalkCross(b, world, left.SurfaceId, right.SurfaceId);
                }
            }
            True(rightToLeft, "应能从右屏跨过 x=2560 无缝走到左屏");
            True(leftToRight, "应能从左屏跨过 x=2560 无缝走到右屏（反之亦然）");
        });

        Run("主动扑翅飞行：ForceFlyTo 请求 DragHover、向上滑翔、精准落台回 Idle", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain(new Random(9));
            LandOn(b, floor, world, true, 300);
            double startFoot = b.Body.FootY;

            b.ForceFlyTo(window, 650);
            Eq(PetBehaviorPhase.Fly, b.Phase, "ForceFlyTo 进入 Fly");

            bool sawHover = false;
            double minFoot = double.MaxValue;
            bool landed = false;
            for (int i = 0; i < 2000; i++)
            {
                var r = b.Step(16, world, CompanionMode.Quiet, true);
                if (r.RequestedAnimation == PetActionState.DragHover) sawHover = true;
                if (r.Phase == PetBehaviorPhase.Fly)
                    minFoot = Math.Min(minFoot, b.Body.FootY);
                if (r.Phase == PetBehaviorPhase.Idle && r.PerchedSurfaceId == window.SurfaceId)
                {
                    landed = true;
                    break;
                }
            }
            True(sawHover, "飞行应请求 DragHover");
            True(landed, "应精准落到目标窗口回 Idle");
            Near(window.TopY, b.Body.FootY, 0.5, "落台脚底对齐窗口 TopY");
            double midLine = (startFoot + window.TopY) * 0.5;
            True(minFoot < midLine - 20, $"滑翔应越过中点（最低脚底 {minFoot} < 直线中点 {midLine} - 20）");
        });

        Run("飞行中途目标窗口消失：自动重选安全地面落脚，绝不悬空或崩溃", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain(new Random(10));
            LandOn(b, floor, world, true, 300);
            b.ForceFlyTo(window, 650);

            // 先飞一小段，再让目标窗口消失。
            for (int i = 0; i < 20; i++)
                b.Step(16, world, CompanionMode.Quiet, true);
            var floorOnly = new WorldSnapshot(
                new[] { new ScreenRect(0, 0, 1920, 1040) },
                new[] { floor });

            bool landed = false;
            double maxFoot = double.MinValue;
            for (int i = 0; i < 3000; i++)
            {
                var r = b.Step(16, floorOnly, CompanionMode.Quiet, true);
                maxFoot = Math.Max(maxFoot, b.Body.FootY);
                if (r.Phase == PetBehaviorPhase.Idle && r.PerchedSurfaceId == floor.SurfaceId)
                {
                    landed = true;
                    break;
                }
            }
            True(landed, "目标消失后应重选地面并稳稳落地，绝不悬空");
            Near(floor.TopY, b.Body.FootY, 0.5, "重选落地脚底对齐");
            True(maxFoot <= floor.TopY + 0.5, "绝不掉出地面");
        });

        Run("Quiet 模式长时段推进绝不触发 Walk 或 Fly", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain(new Random(11));
            LandOn(b, floor, world, true, 700);
            for (int i = 0; i < 7500; i++) // 约 120 秒
            {
                var r = b.Step(16, world, CompanionMode.Quiet, true);
                True(r.Phase != PetBehaviorPhase.Walk && r.Phase != PetBehaviorPhase.Fly,
                    $"Quiet 模式第 {i} 帧出现禁止阶段 {r.Phase}");
            }
        });

        Run("Lively 模式长时段推进能触发 Walk / Emote / Fly", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain(new Random(12));
            LandOn(b, floor, world, true, 300, CompanionMode.Lively);
            bool sawWalk = false, sawEmote = false, sawFly = false;
            for (int i = 0; i < 60000 && !(sawWalk && sawEmote && sawFly); i++) // 适中档最长等待 35 秒，覆盖多轮决策
            {
                var r = b.Step(16, world, CompanionMode.Lively, true);
                if (r.Phase == PetBehaviorPhase.Walk) sawWalk = true;
                if (r.Phase == PetBehaviorPhase.Emote) sawEmote = true;
                if (r.Phase == PetBehaviorPhase.Fly) sawFly = true;
            }
            True(sawWalk, "Lively 应触发 Walk");
            True(sawEmote, "Lively 应触发 Emote");
            True(sawFly, "Lively 应触发 Fly");
        });

        Run("从 Walk 切入 Quiet 立即平滑停步回 Idle", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain(new ScriptedRandom());
            LandOn(b, floor, world, true, 300, CompanionMode.Lively);
            bool walking = false;
            for (int i = 0; i < 6000; i++)
            {
                b.Step(16, world, CompanionMode.Lively, true);
                if (b.Phase == PetBehaviorPhase.Walk) { walking = true; break; }
            }
            True(walking, "前置应先触发一次 Walk");
            var r = b.Step(16, world, CompanionMode.Quiet, true);
            Eq(PetBehaviorPhase.Idle, r.Phase, "切 Quiet 后应立即停步回 Idle");
        });

        Run("非法 deltaMs（NaN/Infinity/0/负数）安全防御不漂移不崩溃", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain(new Random(14));
            LandOn(b, floor, world, true, 700);
            double left = b.Body.Left, top = b.Body.Top;
            var phase = b.Phase;
            foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, 0.0, -10.0 })
            {
                var r = b.Step(bad, world, CompanionMode.Lively, true);
                Near(left, b.Body.Left, 1e-9, "非法增量不漂移 Left");
                Near(top, b.Body.Top, 1e-9, "非法增量不漂移 Top");
                Eq(phase, r.Phase, "非法增量不改变阶段");
                True(r.RequestedAnimation is null, "非法增量不应请求动画");
            }
        });

        Run("单帧步长钳制到 100ms：超大 deltaMs 不穿模", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain(new ScriptedRandom()); // 确定性选择散步，避免依赖随机等待次数
            LandOn(b, floor, world, true, 300, CompanionMode.Lively);
            // 等到进入 Walk
            bool walking = false;
            for (int i = 0; i < 6000; i++)
            {
                b.Step(16, world, CompanionMode.Lively, true);
                if (b.Phase == PetBehaviorPhase.Walk) { walking = true; break; }
            }
            True(walking, "前置应先触发一次 Walk");
            double before = b.Body.CenterX;
            b.Step(5000, world, CompanionMode.Lively, true); // 远超 100ms
            double moved = Math.Abs(b.Body.CenterX - before);
            True(moved <= 175 * 0.1 + 0.5, $"单帧位移 {moved} 应被钳制到约 17.5px 以内");
        });

        Run("AllowGaze/AllowBlink 仅在 Idle 为 true，其余阶段均为 false", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain(new Random(16));
            LandOn(b, floor, world, true, 700);
            var idle = b.Step(16, world, CompanionMode.Quiet, true);
            True(idle.AllowGaze && idle.AllowBlink, "Idle 应允许注视与眨眼");

            b.BeginDrag(300, 200);
            var dragged = b.Step(16, world, CompanionMode.Quiet, true);
            True(!dragged.AllowGaze && !dragged.AllowBlink, "Dragged 禁止注视与眨眼");

            b.UpdateDrag(400, 100, 0, 550);
            b.EndDrag(world, true); // 高空 -> Fall
            var fall = b.Step(16, world, CompanionMode.Quiet, true);
            True(!fall.AllowGaze && !fall.AllowBlink, "Fall 禁止注视与眨眼");

            var b2 = NewBrain(new Random(17));
            LandOn(b2, floor, world, true, 300);
            b2.ForceFlyTo(window, 650);
            var fly = b2.Step(16, world, CompanionMode.Quiet, true);
            True(!fly.AllowGaze && !fly.AllowBlink, "Fly 禁止注视与眨眼");
        });

        Run("RequestedAnimation 仅在切换时给出，持续同阶段不重复重启循环动画", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain(new Random(18));
            LandOn(b, floor, world, true, 700);
            // 落定后持续 Idle：首帧可能请求 Idle，其后应不再重复请求。
            b.Step(16, world, CompanionMode.Quiet, true);
            for (int i = 0; i < 50; i++)
            {
                var r = b.Step(16, world, CompanionMode.Quiet, true);
                True(r.RequestedAnimation is null, $"持续 Idle 第 {i} 帧不应重复请求动画");
                True(!r.RestartAnimation, "持续 Idle 不应要求重启动画");
            }
        });

        Run("NotifyOneShotStarted/Completed：切入 Emote 播完回 Idle，危险阶段忽略", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain(new Random(19));
            LandOn(b, floor, world, true, 700);
            b.NotifyOneShotStarted(PetActionState.Wave);
            Eq(PetBehaviorPhase.Emote, b.Phase, "一次性动作开始切入 Emote");
            var r = b.Step(16, world, CompanionMode.Quiet, true);
            Eq(PetActionState.Wave, r.RequestedAnimation, "Emote 请求对应动作");
            b.NotifyOneShotCompleted();
            Eq(PetBehaviorPhase.Idle, b.Phase, "播完回 Idle");

            // 拖拽中忽略一次性动作通知。
            b.BeginDrag(300, 200);
            b.NotifyOneShotStarted(PetActionState.Wave);
            Eq(PetBehaviorPhase.Dragged, b.Phase, "Dragged 期间忽略一次性动作");
        });

        Run("SyncBodyGeometry 缩放后仍保持脚底紧贴平台并钳制在平台内", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain(new Random(20));
            LandOn(b, floor, world, true, 700);
            // 模拟放大到 1.5 倍后重新对齐（尺寸变化，脚底应仍贴地）。
            b.SyncBodyGeometry(b.Body.Left, b.Body.Top, 192 * 1.5, 208 * 1.5, world, true);
            Near(floor.TopY, b.Body.FootY, 0.5, "缩放后脚底仍贴地");
            True(b.Body.CenterX >= floor.Left && b.Body.CenterX <= floor.Right, "中心钳制在平台内");

            // 把身体推到平台外再同步，应被钳回平台内。
            b.SyncBodyGeometry(-500, b.Body.Top, 192, 208, world, true);
            True(b.Body.CenterX >= floor.Left, "越界左缘应被钳回平台内");
        });
    }

    // ---------- MotionFeelEngine 测试 ----------

    // 断言变换有限且严格落在合法输出范围内。
    private static void AssertTransformSane(MotionTransform t, string label)
    {
        True(!double.IsNaN(t.OffsetX) && !double.IsInfinity(t.OffsetX), $"{label}: OffsetX 非法 {t.OffsetX}");
        True(!double.IsNaN(t.OffsetY) && !double.IsInfinity(t.OffsetY), $"{label}: OffsetY 非法 {t.OffsetY}");
        True(!double.IsNaN(t.ScaleX) && !double.IsInfinity(t.ScaleX), $"{label}: ScaleX 非法 {t.ScaleX}");
        True(!double.IsNaN(t.ScaleY) && !double.IsInfinity(t.ScaleY), $"{label}: ScaleY 非法 {t.ScaleY}");
        True(!double.IsNaN(t.RotationDeg) && !double.IsInfinity(t.RotationDeg), $"{label}: RotationDeg 非法 {t.RotationDeg}");
        True(t.ScaleX >= 0.82 && t.ScaleX <= 1.18, $"{label}: ScaleX 越界 {t.ScaleX}");
        True(t.ScaleY >= 0.82 && t.ScaleY <= 1.18, $"{label}: ScaleY 越界 {t.ScaleY}");
        True(t.RotationDeg >= -18 && t.RotationDeg <= 18, $"{label}: RotationDeg 越界 {t.RotationDeg}");
        True(t.OffsetX >= -20 && t.OffsetX <= 20, $"{label}: OffsetX 越界 {t.OffsetX}");
        True(t.OffsetY >= -20 && t.OffsetY <= 20, $"{label}: OffsetY 越界 {t.OffsetY}");
    }

    private static void RunMotionFeelTests()
    {
        Console.WriteLine("[MotionFeelEngine]");

        Run("待机呼吸带轻摇（ScaleY ±0.02 呼吸、旋转 ±0.9° 轻摇、横向微漂）", () =>
        {
            var e = new MotionFeelEngine();
            double minSy = double.MaxValue, maxSy = double.MinValue;
            double minSx = double.MaxValue, maxSx = double.MinValue;
            double minRot = double.MaxValue, maxRot = double.MinValue;
            double minOx = double.MaxValue, maxOx = double.MinValue;
            for (int i = 0; i < 500; i++) // 约 8 秒，覆盖一个多呼吸与轻摇周期
            {
                var t = e.Update(16, PetBehaviorPhase.Idle, 0, 0, false);
                AssertTransformSane(t, $"Idle 第 {i} 帧");
                minSy = Math.Min(minSy, t.ScaleY); maxSy = Math.Max(maxSy, t.ScaleY);
                minSx = Math.Min(minSx, t.ScaleX); maxSx = Math.Max(maxSx, t.ScaleX);
                minRot = Math.Min(minRot, t.RotationDeg); maxRot = Math.Max(maxRot, t.RotationDeg);
                minOx = Math.Min(minOx, t.OffsetX); maxOx = Math.Max(maxOx, t.OffsetX);
                True(Math.Abs(t.OffsetY) < 0.5, "Idle 不应上下跳动");
            }
            True(maxSy - minSy > 0.02, $"待机呼吸应有明显律动（幅值 {maxSy - minSy}）");
            True(minSy >= 0.975 && maxSy <= 1.025, $"ScaleY 呼吸幅值应在 ±0.025 内 [{minSy},{maxSy}]");
            True(minSx >= 0.983 && maxSx <= 1.017, $"ScaleX 呼吸幅值应在 ±0.017 内 [{minSx},{maxSx}]");
            True(maxRot - minRot > 0.8, $"待机应有轻摇（幅值 {maxRot - minRot}）");
            True(Math.Abs(minRot) < 1.3 && Math.Abs(maxRot) < 1.3, $"轻摇应在 ±1.3° 内 [{minRot},{maxRot}]");
            True(maxOx - minOx > 0.8 && Math.Abs(minOx) < 2.0 && Math.Abs(maxOx) < 2.0, $"横向漂移应微幅 [{minOx},{maxOx}]");
        });

        Run("睡觉深沉呼吸幅值更大（5 秒周期，ScaleY ±0.020 量级）", () =>
        {
            var e = new MotionFeelEngine();
            double minSy = double.MaxValue, maxSy = double.MinValue;
            for (int i = 0; i < 700; i++) // 约 11.2 秒，覆盖两个多周期
            {
                var t = e.Update(16, PetBehaviorPhase.Sleep, 0, 0, false);
                AssertTransformSane(t, $"Sleep 第 {i} 帧");
                minSy = Math.Min(minSy, t.ScaleY); maxSy = Math.Max(maxSy, t.ScaleY);
            }
            True(maxSy - minSy > 0.02, $"睡眠呼吸律动应更深沉（幅值 {maxSy - minSy}）");
            True(minSy >= 0.975 && maxSy <= 1.025, $"Sleep ScaleY 幅值应在 ±0.025 内 [{minSy},{maxSy}]");
        });

        Run("散步起伏由步伐画面控制，不叠加独立的上下弹跳", () =>
        {
            var engine = new MotionFeelEngine();
            for (int i = 0; i < 180; i++)
            {
                double vx = i < 60 ? i * 2.9 : i < 120 ? 175 : 175 - (i - 119) * 2.9;
                var motion = engine.Update(16, PetBehaviorPhase.Walk, vx, 0, false);
                Near(0, motion.OffsetY, .01, "行走没有额外的竖直振荡");
            }
        });

        Run("自带起伏的小翼飞行保持轻微前倾，高速接管不大幅甩头", () =>
        {
            var e = new MotionFeelEngine { FlightIncludesHover = true };
            MotionTransform pose = default;
            foreach (var phase in new[] { PetBehaviorPhase.Fly, PetBehaviorPhase.Dragged })
            {
                for (int i = 0; i < 100; i++)
                {
                    pose = e.Update(16, phase, 900, 0, false);
                    True(Math.Abs(pose.RotationDeg) < 10, "突然接管仍保持小幅摇摆");
                }
                True(phase == PetBehaviorPhase.Fly ? pose.RotationDeg > 3 : pose.RotationDeg < -3, "前倾和反向轻摆");
            }
        });

        Run("飞行随水平速度前倾且钳制在 ±11°，上下柔和飘浮", () =>
        {
            var e = new MotionFeelEngine();
            for (int i = 0; i < 120; i++)
                e.Update(16, PetBehaviorPhase.Fly, 420, 0, false);
            var right = e.Update(16, PetBehaviorPhase.Fly, 420, 0, false);
            True(right.RotationDeg > 5 && right.RotationDeg <= 11.5, $"右飞应前倾且受限（{right.RotationDeg}°）");

            for (int i = 0; i < 200; i++)
                e.Update(16, PetBehaviorPhase.Fly, -420, 0, false);
            var left = e.Update(16, PetBehaviorPhase.Fly, -420, 0, false);
            True(left.RotationDeg < -5 && left.RotationDeg >= -11.5, $"左飞应反向前倾且受限（{left.RotationDeg}°）");

            // 极端速度仍被钳制，绝不发散。
            for (int i = 0; i < 200; i++)
            {
                var t = e.Update(16, PetBehaviorPhase.Fly, 50000, 0, false);
                AssertTransformSane(t, $"极端速度第 {i} 帧");
                True(Math.Abs(t.RotationDeg) <= 18, "极端速度旋转仍受全局钳制");
            }
            var extreme = e.Update(16, PetBehaviorPhase.Fly, 50000, 0, false);
            True(Math.Abs(extreme.RotationDeg) <= 11.5, $"稳态前倾应钳制在 ±11°（{extreme.RotationDeg}°）");

            // 飘浮 OffsetY 在 ±6px 量级律动。
            var e2 = new MotionFeelEngine();
            double minOy = double.MaxValue, maxOy = double.MinValue;
            for (int i = 0; i < 250; i++)
            {
                var t = e2.Update(16, PetBehaviorPhase.Fly, 0, 0, false);
                minOy = Math.Min(minOy, t.OffsetY); maxOy = Math.Max(maxOy, t.OffsetY);
            }
            True(maxOy - minOy > 6, $"飞行应有上下飘浮律动（幅值 {maxOy - minOy}）");
            True(minOy >= -7 && maxOy <= 7, $"飘浮幅度应约 ±6px [{minOy},{maxOy}]");
        });

        Run("水平飞抵和鼠标轻放时不应整个人突然压矮", () =>
        {
            foreach (double speed in new[] { 0, 5, 20, -20 })
            {
                var motion = new MotionFeelEngine();
                var before = motion.Update(16, PetBehaviorPhase.Fly, 0, speed, false);
                var after = motion.Update(16, PetBehaviorPhase.Emote, 0, speed, true);
                True(Math.Abs(before.ScaleY - after.ScaleY) < .01, $"落地速度 {speed}，高度突变 {after.ScaleY:F3}");
                True(Math.Abs(before.ScaleX - after.ScaleX) < .01, "轻放时不应突然横向膨胀");
            }
        });

        Run("落地 Q 弹压扁后平滑回正（带过冲），冲击越大压扁越深", () =>
        {
            var e = new MotionFeelEngine();
            e.TriggerLandingSquash(450);
            var first = e.Update(16, PetBehaviorPhase.Idle, 0, 0, false);
            True(first.ScaleY < 0.94, $"落地瞬间应压扁 ScaleY（{first.ScaleY}）");
            True(first.ScaleX > 1.04, $"落地瞬间应横向胀大 ScaleX（{first.ScaleX}）");

            double maxSy = double.MinValue;
            for (int i = 0; i < 120; i++) // 约 1.9 秒回正
            {
                var t = e.Update(16, PetBehaviorPhase.Idle, 0, 0, false);
                AssertTransformSane(t, $"回正第 {i} 帧");
                maxSy = Math.Max(maxSy, t.ScaleY);
            }
            var settled = e.Update(16, PetBehaviorPhase.Idle, 0, 0, false);
            Near(1.0, settled.ScaleY, 0.02, "回正后 ScaleY 应归 1");
            Near(1.0, settled.ScaleX, 0.02, "回正后 ScaleX 应归 1");
            True(maxSy > 1.005, $"欠阻尼弹簧回正应有轻微过冲（峰值 {maxSy}）");

            // 冲击越大压扁越深。
            var light = new MotionFeelEngine();
            light.TriggerLandingSquash(120);
            var l = light.Update(16, PetBehaviorPhase.Idle, 0, 0, false);
            var heavy = new MotionFeelEngine();
            heavy.TriggerLandingSquash(900);
            var h = heavy.Update(16, PetBehaviorPhase.Idle, 0, 0, false);
            True(h.ScaleY < l.ScaleY, $"重落地应压得更扁（重 {h.ScaleY} < 轻 {l.ScaleY}）");
            True(h.ScaleY >= 0.88 && l.ScaleY <= 0.93, "压扁幅度应落在 0.88~0.93 区间");
        });

        Run("摸头弹跳：轻压 ScaleY~0.93 微抬回弹后归位", () =>
        {
            var e = new MotionFeelEngine();
            e.TriggerPatBounce();
            var first = e.Update(16, PetBehaviorPhase.Idle, 0, 0, false);
            Near(0.93, first.ScaleY, 0.02, "摸头瞬间轻压 ScaleY");
            bool lifted = false;
            for (int i = 0; i < 100; i++)
            {
                var t = e.Update(16, PetBehaviorPhase.Idle, 0, 0, false);
                AssertTransformSane(t, $"摸头回弹第 {i} 帧");
                if (t.OffsetY < -0.3) lifted = true;
            }
            True(lifted, "摸头应有微抬回弹（OffsetY 上抬）");
            var settled = e.Update(16, PetBehaviorPhase.Idle, 0, 0, false);
            Near(1.0, settled.ScaleY, 0.02, "摸头回弹后 ScaleY 归 1");
            Near(0.0, settled.OffsetY, 0.5, "摸头回弹后位移归零");
        });

        Run("拖拽钟摆：随水平速度反向轻摆（±14° 内），停手弹簧自然回正", () =>
        {
            var e = new MotionFeelEngine();
            for (int i = 0; i < 60; i++)
            {
                var t = e.Update(16, PetBehaviorPhase.Dragged, 600, 0, false);
                AssertTransformSane(t, $"拖拽第 {i} 帧");
            }
            var swing = e.Update(16, PetBehaviorPhase.Dragged, 600, 0, false);
            True(swing.RotationDeg < -3, $"右拖应反向左摆（{swing.RotationDeg}°）");
            True(swing.RotationDeg >= -14.5, $"钟摆应钳制在 ±14°（{swing.RotationDeg}°）");

            for (int i = 0; i < 150; i++) // 停手约 2.4 秒
                e.Update(16, PetBehaviorPhase.Dragged, 0, 0, false);
            var rest = e.Update(16, PetBehaviorPhase.Dragged, 0, 0, false);
            True(Math.Abs(rest.RotationDeg) < 0.5, $"停手后应自然回正（{rest.RotationDeg}°）");
            True(Math.Abs(rest.OffsetX) < 0.5, "停手后水平滞后位移应归零");
        });

        Run("下落竖直拉伸，落地瞬间衔接 Q 弹压扁", () =>
        {
            var e = new MotionFeelEngine();
            for (int i = 0; i < 40; i++)
                e.Update(16, PetBehaviorPhase.Fall, 0, 300, false);
            var fall = e.Update(16, PetBehaviorPhase.Fall, 0, 300, false);
            True(fall.ScaleY > 1.02, $"下落应竖直拉伸 ScaleY（{fall.ScaleY}）");
            True(fall.ScaleX < 0.99, $"下落应横向收窄 ScaleX（{fall.ScaleX}）");

            var land = e.Update(16, PetBehaviorPhase.Idle, 0, 300, justLanded: true);
            True(land.ScaleY < 0.95, $"落地帧应立刻衔接压扁（{land.ScaleY}）");
        });

        Run("Reset 清空回默认 (0,0,1,1,0)，非法 deltaMs 安全返回当前变换", () =>
        {
            var e = new MotionFeelEngine();
            e.TriggerLandingSquash(600);
            e.Update(16, PetBehaviorPhase.Dragged, 500, 0, false);
            e.Reset();
            var def = e.Update(0, PetBehaviorPhase.Idle, 0, 0, false); // 非法增量返回当前快照
            Eq(new MotionTransform(0, 0, 1, 1, 0), def, "Reset 后应回默认变换");

            foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -10.0 })
            {
                var t = e.Update(bad, PetBehaviorPhase.Fly, 420, 0, false);
                AssertTransformSane(t, "非法增量");
                Eq(def, t, "非法增量应原样返回当前变换，不推进状态");
            }
        });

        Run("长时间极端 deltaMs 与极端速度绝不发散或产生 NaN", () =>
        {
            var e = new MotionFeelEngine();
            var phases = (PetBehaviorPhase[])Enum.GetValues(typeof(PetBehaviorPhase));
            var rng = new Random(2026);
            double[] deltas = { 16, 50, 5000, 1e9, double.NaN, double.PositiveInfinity, double.NegativeInfinity, 0, -100 };
            for (int i = 0; i < 20000; i++)
            {
                double d = deltas[rng.Next(deltas.Length)];
                var phase = phases[rng.Next(phases.Length)];
                double vx = (rng.NextDouble() - 0.5) * 1e6;
                double vy = (rng.NextDouble() - 0.5) * 1e6;
                bool landed = rng.Next(20) == 0;
                var t = e.Update(d, phase, vx, vy, landed);
                AssertTransformSane(t, $"极端压力第 {i} 帧");
            }
        });
    }

    // ---------- SpriteTimelinePlayer 升级测试 ----------

    // 构造一份仅含 Idle 的最小清单（用于验证无 DragHover 时 Fly 回退 Idle）。
    private static CharacterManifest MakeMinimalManifest()
    {
        var m = new CharacterManifest { Id = "mini", Columns = 8, Rows = 11 };
        m.Animations[PetActionState.Idle] = new SpriteAnimationSpec
        {
            Loop = true,
            Frames = { new SpriteFrameSpec { Row = 0, Column = 0, DurationMs = 200 } }
        };
        return m;
    }

    // 给清单外挂一条自定义 Rows/Columns 的 Fly 动作条带。
    private static void AddExternalFlyStrip(CharacterManifest m)
    {
        m.Animations[PetActionState.Fly] = new SpriteAnimationSpec
        {
            Loop = true,
            Sheet = "animations/fly.png",
            Rows = 2,
            Columns = 4,
            CellWidth = 256,
            CellHeight = 256,
            Frames =
            {
                new SpriteFrameSpec { Row = 0, Column = 0, DurationMs = 120 },
                new SpriteFrameSpec { Row = 0, Column = 3, DurationMs = 120 },
                new SpriteFrameSpec { Row = 1, Column = 2, DurationMs = 140 }
            }
        };
    }

    private static void RunSleepTimelineTests(CharacterManifest manifest)
    {
        Console.WriteLine("[蜷尾入睡与叫醒]");
        var world = MakeSingleWorld(out _, out _);
        Run("独立 CurlUp 按 12×8 顺序播放 96 格，3840ms 才进入熟睡", () =>
        {
            var curl = manifest.Animations[PetActionState.CurlUp];
            Eq("animations/curl-v2.png", curl.Sheet, "入睡图集");
            Eq(12, curl.Columns, "列数");
            Eq(8, curl.Rows, "行数");
            Eq(96, curl.Frames.Count, "帧数");
            True(!curl.Loop && curl.Frames.All(f => f.DurationMs == 40), "每格 40ms，只播一次");

            var (brain, player, tick) = StartCurl();
            for (int i = 0; i < 96; i++)
            {
                var frame = new SpriteFrameRef(curl.Sheet, i / 12, i % 12);
                Eq(frame, player.CurrentFrameRef, $"入睡第 {i} 格");
                tick(39);
                Eq(frame, player.CurrentFrameRef, $"第 {i} 格不能提前结束");
                tick(1);
            }
            Eq(PetBehaviorPhase.Sleep, brain.Phase, "安静陪伴下保持睡眠");
            Eq(PetActionState.Sleep, player.CurrentState, "蜷尾结束直接接熟睡");
            Eq(new SpriteFrameRef("animations/nap.png", 0, 0), player.CurrentFrameRef, "熟睡第一格");
        });

        Run("熟睡叫醒倒放完整蜷尾图集 96 格（25fps 原速），结束后直接回待机", () =>
        {
            var (brain, player, tick) = StartCurl();
            tick(3840);
            tick(1234);
            Eq(PetActionState.Sleep, player.CurrentState, "已进入熟睡循环");
            var completed = new List<PetActionState>();
            player.OneShotCompleted += completed.Add;
            var curl = manifest.Animations[PetActionState.CurlUp];
            brain.WakeUp();
            tick(16);
            for (int i = 0; i < 96; i++)
            {
                int cell = 95 - i; // 从熟睡姿势原路倒放
                Eq(new SpriteFrameRef(curl.Sheet!, cell / 12, cell % 12), player.CurrentFrameRef,
                    $"熟睡叫醒逆向第 {i} 格");
                tick(39);
                Eq(i, player.CurrentFrameIndex, "不截短原帧（40ms/格）");
                tick(1);
            }
            True(completed.SequenceEqual([PetActionState.Wake]), "完整叫醒仅完成一次");
            Eq(PetActionState.Idle, player.CurrentState, "起身后直接回待机，不再接旧版挥手");
        });

        Run("缺少 CurlUp 时直接熟睡，保留完整叫醒入口", () =>
        {
            var available = manifest.Animations.Keys.ToHashSet();
            available.Remove(PetActionState.CurlUp);
            var brain = NewBrain(new Random(42));
            brain.SetParkingMode(ParkingMode.StandInPlace, world, true);
            BehaviorStepResult Step() => brain.Step(16, world, CompanionMode.Quiet, true, false, available);
            Step();
            brain.EnterSleep();
            Eq(PetActionState.Sleep, Step().RequestedAnimation, "跳过缺失的入睡过渡");
            brain.WakeUp();
            Eq(PetActionState.Wake, Step().RequestedAnimation, "旧 Wake 仍可用");
        });

        Run("蜷尾途中切换停放方式不重播，缺飞行图拖起用 DragHover", () =>
        {
            var (brain, player, tick) = StartCurl(hasFlight: false);
            tick(1900);
            brain.SetParkingMode(ParkingMode.FreeHover, world, true);
            tick(20);
            Eq(new SpriteFrameRef("animations/curl-v2.png", 4, 0), player.CurrentFrameRef, "继续第 48 格");
            brain.WakeUp();
            tick(16);
            tick(160);
            brain.BeginDrag(800, 175);
            tick(16);
            Eq(PetActionState.DragHover, player.CurrentState, "拖拽悬停接管倒放");
            brain.EndDrag(world, true);
            tick(16);
            Eq(PetActionState.Idle, player.CurrentState, "轻放后回到待机");
        });

        foreach (int index in new[] { 0, 5, 48, 90, 95 })
        Run($"蜷尾第 {index} 格叫醒，原姿倒放到站姿，只完成一次 Wake 再回待机", () =>
        {
            var (brain, player, tick) = StartCurl();
            tick(index * 40 + 15);
            var pose = player.CurrentFrameRef;
            var completed = new List<PetActionState>();
            player.OneShotCompleted += completed.Add;
            brain.WakeUp();
            tick(1);
            Eq(pose, player.CurrentFrameRef, "首格与点击时一致");
            Eq(PetActionState.Wake, player.CurrentState, "倒放仍是叫醒动作");
            True(player.IsPlayingOneShot, "叫醒只播一次");
            for (int i = index; i >= 0; i--)
            {
                var expected = new SpriteFrameRef("animations/curl-v2.png", i / 12, i % 12);
                Eq(expected, player.CurrentFrameRef, $"逆向第 {i} 格");
                tick(39);
                Eq(expected, player.CurrentFrameRef, "保留整格 40ms 时长");
                tick(1);
            }
            True(completed.SequenceEqual([PetActionState.Wake]), "超时前仅回调 Wake");
            Eq(PetActionState.Idle, player.CurrentState, "站稳后直接回待机");
            Eq(PetBehaviorPhase.Idle, brain.Phase, "起身结束回到待机");
            tick(1180);
            True(completed.SequenceEqual([PetActionState.Wake]), "不补发蜷尾或旧挥手事件");
        });

        Run("蜷尾只剩 1ms 时叫醒，慢一拍仍从屏幕末格倒放", () =>
        {
            var (brain, player, tick) = StartCurl();
            tick(3839);
            var pose = player.CurrentFrameRef;
            var completed = new List<PetActionState>();
            player.OneShotCompleted += completed.Add;
            brain.WakeUp();
            tick(100);
            Eq(pose, player.CurrentFrameRef, "不先推进到熟睡或 Idle");
            tick(3799);
            tick(1);
            Eq(new SpriteFrameRef("animations/curl-v2.png", 0, 0), player.CurrentFrameRef, "最后站姿");
            tick(39);
            Eq(new SpriteFrameRef("animations/curl-v2.png", 0, 0), player.CurrentFrameRef, "最后站姿保留整格时长");
            tick(1);
            True(completed.SequenceEqual([PetActionState.Wake]), "不补发 CurlUp，不触发安全超时");
            Eq(PetActionState.Idle, player.CurrentState, "起身结束回待机");
        });

        Run("蜷尾任意格拖起立即悬停，松手收翅，不补发睡眠事件", () =>
        {
            for (int index = 0; index < 96; index++)
            {
                var (brain, player, tick) = StartCurl();
                tick(index * 40 + 39);
                var completed = new List<PetActionState>();
                player.OneShotCompleted += completed.Add;
                brain.BeginDrag(800, 175);
                tick(16);
                Eq(PetBehaviorPhase.Dragged, brain.Phase, $"第 {index} 格拖起");
                Eq(PetActionState.Fly, player.CurrentState, "有飞行素材时直接悬停");
                tick(4000);
                Eq(0, completed.Count, "不结束已取消的蜷尾");
                brain.EndDrag(world, true);
                tick(16);
                Eq(PetActionState.Land, player.CurrentState, "原地收翅");
                tick(1000);
                Eq(PetActionState.Idle, player.CurrentState, "原地站立");
            }
        });

        foreach (bool drag in new[] { false, true })
        Run($"逆向叫醒中{(drag ? "拖起" : "再次哄睡")}，取消 Wake 且不误挥手", () =>
        {
            foreach (int elapsed in new[] { 300, 979 })
            {
                var (brain, player, tick) = StartCurl();
                tick(48 * 40);
                brain.WakeUp();
                tick(1);
                tick(elapsed);
                Eq(PetActionState.Wake, player.CurrentState, "正在倒放");
                var completed = new List<PetActionState>();
                player.OneShotCompleted += completed.Add;
                if (drag) brain.BeginDrag(800, 175);
                else brain.EnterSleep();
                tick(16);
                Eq(drag ? PetActionState.Fly : PetActionState.Yawn, player.CurrentState, "立即接管");
                tick(2500);
                Eq(drag ? PetActionState.Fly : PetActionState.CurlUp, player.CurrentState, "旧超时已失效");
                tick(3840);
                Eq(drag ? PetActionState.Fly : PetActionState.Sleep, player.CurrentState, "保持新状态");
                True(!completed.Contains(PetActionState.Wake) && !completed.Contains(PetActionState.Wave),
                    "中断后没有过期的叫醒或挥手事件");
            }
        });

        Run("单独点播蜷尾可接管叫醒，播完回待机", () =>
        {
            var (brain, player, tick) = StartCurl();
            tick(48 * 40);
            brain.WakeUp();
            tick(1);
            tick(979);
            var completed = new List<PetActionState>();
            player.OneShotCompleted += completed.Add;
            brain.NotifyOneShotStarted(PetActionState.CurlUp);
            tick(16);
            Eq(PetActionState.CurlUp, player.CurrentState, "点播接管");
            tick(3840);
            True(completed.SequenceEqual([PetActionState.CurlUp]), "只结束新点播的蜷尾");
            Eq(PetBehaviorPhase.Idle, brain.Phase, "单次点播不进入熟睡");
        });

        Run("旧图集叫醒仍从 Wake 最后一个匹配格续播原时长", () =>
        {
            var legacy = MakeMinimalManifest();
            legacy.Animations[PetActionState.CurlUp] = new SpriteAnimationSpec
            {
                Sheet = "same.png",
                Frames = { new() { Column = 0 }, new() { Column = 1 } }
            };
            legacy.Animations[PetActionState.Wake] = new SpriteAnimationSpec
            {
                Sheet = "same.png",
                Frames = { new() { Column = 1 }, new() { Column = 2 },
                    new() { Column = 1, DurationMs = 57 }, new() { Column = 0 } }
            };
            var player = new SpriteTimelinePlayer(legacy);
            player.Play(PetActionState.CurlUp);
            player.Advance(150);
            player.Play(PetActionState.Wake);
            Eq(2, player.CurrentFrameIndex, "按旧版同图集定位");
            player.Advance(56);
            Eq(1, player.CurrentFrame.Column, "匹配格时长不缩短");
            player.Advance(1);
            Eq(0, player.CurrentFrame.Column, "沿原版 Wake 继续");
        });

        Run("旧图集未匹配姿势时仍从 Wake 首格开始", () =>
        {
            var legacy = MakeMinimalManifest();
            legacy.Animations[PetActionState.CurlUp] = new SpriteAnimationSpec { Frames = { new() { Column = 3 } } };
            legacy.Animations[PetActionState.Wake] = new SpriteAnimationSpec { Frames = { new() { Column = 5 } } };
            var player = new SpriteTimelinePlayer(legacy);
            player.Play(PetActionState.CurlUp);
            player.Play(PetActionState.Wake);
            Eq(new SpriteFrameRef(null, 0, 5), player.CurrentFrameRef, "沿用主图集旧回退");
        });

        Run("更长的独立蜷尾图集也能在叫醒超时前完成", () =>
        {
            var pack = MakeMinimalManifest();
            pack.Animations[PetActionState.CurlUp] = new SpriteAnimationSpec
            {
                Sheet = "long.png",
                Frames = Enumerable.Range(0, 160).Select(i => new SpriteFrameSpec
                    { Row = i / 8, Column = i % 8, DurationMs = 30 }).ToList()
            };
            pack.Animations[PetActionState.Wake] = new SpriteAnimationSpec { Frames = { new() } };
            var player = new SpriteTimelinePlayer(pack);
            var completed = new List<PetActionState>();
            player.OneShotCompleted += completed.Add;
            player.Play(PetActionState.CurlUp);
            player.Advance(4799);
            player.Play(PetActionState.Wake);
            Eq(new SpriteFrameRef("long.png", 19, 7), player.CurrentFrameRef, "从最后一格起身");
            player.Advance(4099);
            True(completed.SequenceEqual([PetActionState.Wake]), "更长图集按预算兜底，在超时前完成");
        });

        (AutonomousPetBrain Brain, SpriteTimelinePlayer Player, Action<int> Tick) StartCurl(bool hasFlight = true)
        {
            var set = manifest.Animations.Keys.ToHashSet();
            if (!hasFlight) set.Remove(PetActionState.Fly);
            var brain = NewBrain(new Random(42));
            brain.SetParkingMode(ParkingMode.StandInPlace, world, true);
            var player = new SpriteTimelinePlayer(manifest);
            player.OneShotCompleted += _ => brain.NotifyOneShotCompleted();
            void Tick(int ms)
            {
                while (ms > 0)
                {
                    int dt = Math.Min(ms, 100);
                    if (brain.ShouldAdvanceTimeline(player.CurrentState)) player.Advance(dt);
                    var step = brain.Step(dt, world, CompanionMode.Quiet, true, false, set);
                    if (step.RequestedAnimation is { } action) player.Play(action, step.RestartAnimation);
                    ms -= dt;
                }
            }
            Tick(1);
            brain.EnterSleep();
            Tick(1);
            Eq(PetActionState.Yawn, player.CurrentState, "先打哈欠");
            Tick(2500);
            Eq(PetActionState.CurlUp, player.CurrentState, "哈欠结束进入蜷尾");
            return (brain, player, Tick);
        }
    }

    private static void RunPlayerUpgradeTests(string jsonPath, CharacterManifest manifest)
    {
        Console.WriteLine("[SpriteTimelinePlayer 升级 / 外挂条带]");

        Run("外挂动作条带清单校验：带 Sheet 的自定义 Rows/Columns 合法通过", () =>
        {
            var m = CharacterManifest.LoadFromFile(jsonPath);
            AddExternalFlyStrip(m);
            m.Validate(); // 不应抛出
            Eq("animations/fly.png", m.Animations[PetActionState.Fly].Sheet, "外挂 Sheet 路径");
            Eq(2, m.Animations[PetActionState.Fly].Rows, "自定义 Rows");
            Eq(4, m.Animations[PetActionState.Fly].Columns, "自定义 Columns");
        });

        Run("外挂动作条带越界拦截：列越界 / 行越界 / 非法网格均被校验拒绝", () =>
        {
            var colBad = CharacterManifest.LoadFromFile(jsonPath);
            AddExternalFlyStrip(colBad);
            colBad.Animations[PetActionState.Fly].Frames[1].Column = 4; // 越界（Columns=4，最大 3）
            Throws<InvalidDataException>(() => colBad.Validate(), "外挂列越界");

            var rowBad = CharacterManifest.LoadFromFile(jsonPath);
            AddExternalFlyStrip(rowBad);
            rowBad.Animations[PetActionState.Fly].Frames[2].Row = 2; // 越界（Rows=2，最大 1）
            Throws<InvalidDataException>(() => rowBad.Validate(), "外挂行越界");

            var gridBad = CharacterManifest.LoadFromFile(jsonPath);
            AddExternalFlyStrip(gridBad);
            gridBad.Animations[PetActionState.Fly].Columns = 0; // 非法网格
            Throws<InvalidDataException>(() => gridBad.Validate(), "外挂非法网格");
        });

        Run("CurrentFrameRef 主图集：Sheet 为 null 且坐标与 CurrentFrame 一致", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            var r0 = p.CurrentFrameRef;
            True(r0.Sheet is null, "主图集 Sheet 应为 null");
            Eq(new GridCoord(0, 0), r0.Coord, "初始帧坐标");
            Eq(p.CurrentFrame, r0.Coord, "CurrentFrameRef 与 CurrentFrame 坐标一致");

            p.Advance(620); // 进入 Idle 第 1 帧
            var r1 = p.CurrentFrameRef;
            True(r1.Sheet is null, "主图集 Sheet 仍为 null");
            Eq(new GridCoord(0, 4), r1.Coord, "第 1 帧坐标");
            Eq(p.CurrentFrame, r1.Coord, "推进后坐标仍一致");
        });

        Run("CurrentFrameRef 外挂条带：携带 Sheet 路径与正确 Row/Column", () =>
        {
            var m = CharacterManifest.LoadFromFile(jsonPath);
            AddExternalFlyStrip(m);
            var p = new SpriteTimelinePlayer(m);
            p.Play(PetActionState.Fly);
            Eq(PetActionState.Fly, p.CurrentState, "有专属飞行图应直接播放 Fly");
            var r0 = p.CurrentFrameRef;
            Eq("animations/fly.png", r0.Sheet, "外挂 Sheet 路径");
            Eq(new GridCoord(0, 0), r0.Coord, "外挂首帧坐标");

            p.Advance(120); // 进入第 1 帧
            var r1 = p.CurrentFrameRef;
            Eq("animations/fly.png", r1.Sheet, "外挂 Sheet 路径保持");
            Eq(new GridCoord(0, 3), r1.Coord, "外挂第 1 帧坐标");
            Eq(p.CurrentFrame, r1.Coord, "外挂坐标与 CurrentFrame 一致");
        });

        Run("Fly -> DragHover 回退链：无飞行图时平滑回退展翅滑翔", () =>
        {
            var noFly = CharacterManifest.LoadFromFile(jsonPath);
            noFly.Animations.Remove(PetActionState.Fly);
            var p = new SpriteTimelinePlayer(noFly);
            p.Play(PetActionState.Fly);
            Eq(PetActionState.DragHover, p.CurrentState, "Fly 缺失应回退 DragHover");
            Eq(new GridCoord(4, 1), p.CurrentFrame, "回退后应为 DragHover 首帧");
            True(p.CurrentFrameRef.Sheet is null, "回退帧仍来自主图集");

            // 既无 Fly 也无 DragHover 时回退 Idle。
            var min = new SpriteTimelinePlayer(MakeMinimalManifest());
            min.Play(PetActionState.Fly);
            Eq(PetActionState.Idle, min.CurrentState, "无 DragHover 时 Fly 应回退 Idle");
        });

        Run("睡觉完整流程按真实帧播放，醒来沿蜷尾原路起身并保持放置点", () =>
        {
            var curl = PetActionState.CurlUp;
            var wake = PetActionState.Wake;
            var world = MakeSingleWorld(out _, out _);
            var b = NewBrain();
            b.SetParkingMode(ParkingMode.StandInPlace, world, true);
            var set = manifest.Animations.Keys.ToHashSet();
            var player = new SpriteTimelinePlayer(manifest);
            player.OneShotCompleted += _ => b.NotifyOneShotCompleted();
            void Tick(int ms)
            {
                for (int elapsed = 0; elapsed < ms; elapsed += 10)
                {
                    player.Advance(10);
                    var step = b.Step(10, world, CompanionMode.Lively, true, true, set);
                    if (step.RequestedAnimation is { } anim) player.Play(anim, step.RestartAnimation);
                    Near(100, step.Left, .01, "睡觉横坐标");
                    Near(100, step.Top, .01, "睡觉纵坐标");
                }
            }
            Tick(10);
            b.EnterSleep();
            Tick(10);
            Eq(PetActionState.Yawn, player.CurrentState, "先打哈欠");
            Tick(2500);
            Eq(curl, player.CurrentState, "蜷尾");
            Tick(manifest.Animations[curl].Frames.Sum(f => f.DurationMs));
            Eq(PetActionState.Sleep, player.CurrentState, "趴好");
            Tick(15000);
            Eq(PetActionState.Sleep, player.CurrentState, "三次呼吸后仍熟睡");
            b.WakeUp();
            Tick(10);
            Eq(wake, player.CurrentState, "开始起身（倒放蜷尾图集）");
            Tick(3829);
            Eq(wake, player.CurrentState, "3840ms 原速起身内不提前结束");
            Tick(20);
            Eq(PetActionState.Idle, player.CurrentState, "起身结束直接回待机，不再接旧挥手");
        });

        Run("入睡中途叫醒按原路起身，拖动可立刻打断睡眠", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            var curl = PetActionState.CurlUp;
            var wake = PetActionState.Wake;
            p.Play(curl);
            p.Advance(625);
            var frame = p.CurrentFrameRef;
            p.Play(wake);
            Eq(frame, p.CurrentFrameRef, "不跳到熟睡第一帧");
            var world = MakeSingleWorld(out _, out _);
            var b = NewBrain();
            b.SetParkingMode(ParkingMode.StandInPlace, world, true);
            var set = manifest.Animations.Keys.ToHashSet();
            BehaviorStepResult Tick() => b.Step(16, world, CompanionMode.Quiet, true, false, set);
            Tick();
            b.EnterSleep();
            Tick();
            b.BeginDrag(800, 175);
            b.NotifyOneShotCompleted();
            Eq(PetActionState.Fly, Tick().RequestedAnimation, "拖起展翅");
            b.EndDrag(world, true);
            Eq(PetActionState.Land, Tick().RequestedAnimation, "松手收翅");
            b.NotifyOneShotCompleted();
            Eq(PetActionState.Idle, Tick().RequestedAnimation, "不再自动入睡");
        });

        Run("阅读和编程按整段时间播放，空中手动点播不掉落，能被拖动打断", () =>
        {
            foreach (var act in new[] { PetActionState.ReadBook, PetActionState.Coding })
            {
                var world = MakeSingleWorld(out _, out _);
                var b = NewBrain();
                b.EndDrag(world, true);
                var set = manifest.Animations.Keys.ToHashSet();
                var p = new SpriteTimelinePlayer(manifest);
                p.OneShotCompleted += _ => b.NotifyOneShotCompleted();
                void Tick()
                {
                    p.Advance(20);
                    var r = b.Step(20, world, CompanionMode.Quiet, true, false, set);
                    if (r.RequestedAnimation is { } a) p.Play(a, r.RestartAnimation);
                }
                Tick();
                b.NotifyOneShotStarted(act);
                Tick();
                Eq(PetBehaviorPhase.Activity, b.Phase, "要进入专注陪伴，不能按六秒小动作截断");
                Eq(act, p.CurrentState, "点播正确动作");
                int duration = manifest.Animations[act].Frames.Sum(f => f.DurationMs);
                True(duration >= 12000 && duration < 18000, "完整时长");
                for (int i = 20; i < duration; i += 20)
                {
                    Tick();
                    Eq(act, p.CurrentState, "收尾前不中断");
                    Near(100, b.Body.Top, .01, "空中保持位置");
                }
                Tick();
                Eq(PetActionState.Fly, p.CurrentState, "回到悬停");
                b.NotifyOneShotStarted(act);
                Tick();
                b.BeginDrag(615, 245);
                Tick();
                Eq(PetActionState.Fly, p.CurrentState, "收起道具并展翅");
            }
        });

        Run("窗沿学习收起道具后先空手收腿再站稳，窗口消失能脱离", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var set = manifest.Animations.Keys.ToHashSet();
            foreach (var act in new[] { PetActionState.ReadBook, PetActionState.Coding })
            {
                var b = NewBrain();
                LandOn(b, window, world, true, 630);
                double standing = b.Body.Top;
                BehaviorStepResult Tick() => b.Step(16, world, CompanionMode.Quiet, true, false, set);
                b.NotifyOneShotStarted(act);
                for (int i = 0; i < 30; i++) Tick();
                var seated = Tick();
                True(seated.Top > standing + 28, "双腿垂在窗沿下方");
                Near(window.TopY, b.Body.FootY, .01, "坐下保持窗沿锚点");
                b.NotifyOneShotCompleted();
                var rising = Tick();
                Eq(PetActionState.SitDangle, rising.RequestedAnimation, "脚未收回时保持空手坐姿");
                True(rising.Top > standing && rising.Top <= seated.Top, "起身缓入");
                for (int i = 0; i < 25; i++) Tick();
                Eq(PetBehaviorPhase.Idle, b.Phase, "收腿后恢复站立");
                Near(standing, Tick().Top, .01, "站回原处");
                b.NotifyOneShotStarted(act);
                for (int i = 0; i < 30; i++) Tick();
                var next = b.Step(16, new WorldSnapshot(world.WorkAreas, new[] { floor }),
                    CompanionMode.Quiet, true, false, set);
                Eq(PetBehaviorPhase.Fall, next.Phase, "窗口消失，停止学习");
                True(next.PerchedSurfaceId is null, "不再绑定旧窗口");
            }
        });

        Run("托腮两版共用权重，清醒偏思考、午后偏发呆，缺图时只选可用版本", () =>
        {
            var world = MakeSingleWorld(out _, out _);
            var settings = new PetSettings { Parking = ParkingMode.StandInPlace, Frequency = ActivityFrequency.Custom,
                CustomIdleMinSeconds = 2, CustomIdleMaxSeconds = 2 };
            var both = AnimSet(PetActionState.Think, PetActionState.Daydream);
            var three = AnimSet(PetActionState.Think, PetActionState.Daydream, PetActionState.Review);
            PetActionState? Choose(int hour, double roll, IReadOnlySet<PetActionState> clips, bool twice = false)
            {
                var b = NewBrain(new ScriptedRandom(Enumerable.Repeat(roll, 20).ToArray()));
                b.RestoreParking(settings, world, clips);
                b.UpdateClock(settings, new DateTime(2027, 1, 1, hour, 0, 0), 0);
                PetActionState? Next()
                {
                    BehaviorStepResult step = default;
                    for (int i = 0; i < 20; i++)
                        step = b.Step(100, world, CompanionMode.Quiet, false, false, clips);
                    return step.RequestedAnimation;
                }
                var first = Next();
                if (!twice) return first;
                b.NotifyOneShotCompleted();
                return Next();
            }
            Eq(PetActionState.Think, Choose(10, .5, both), "上午");
            Eq(PetActionState.Daydream, Choose(14, .5, both), "午后");
            Eq(PetActionState.Daydream, Choose(10, .5, AnimSet(PetActionState.Daydream)), "只有发呆");
            Eq(PetActionState.Think, Choose(14, .5, AnimSet(PetActionState.Think)), "只有思考");
            Eq(PetActionState.Review, Choose(10, .51, three), "合计权重与张望相同");
            Eq(PetActionState.Review, Choose(10, 0, three, twice: true), "不连播两种托腮");
        });

        Run("原地等待到点一定选到可用动作，连续不重复，只有一种也不空等", () =>
        {
            var world = MakeSingleWorld(out _, out _);
            foreach (bool one in new[] { false, true })
            {
                var b = NewBrain(new ScriptedRandom());
                b.SetParkingMode(ParkingMode.StandInPlace, world, true);
                b.SetFrequency(ActivityFrequency.Energetic);
                var options = one ? AnimSet(PetActionState.Think) : AnimSet(PetActionState.Think, PetActionState.Review);
                PetActionState? last = null;
                for (int round = 0; round < 6; round++)
                {
                    BehaviorStepResult step = default;
                    for (int i = 0; i < 80; i++) step = b.Step(100, world, CompanionMode.Lively, true, false, options);
                    True(step.RequestedAnimation is { } a && options.Contains(a), "满 8 秒就选中已加载的动作");
                    if (!one) True(last != step.RequestedAnimation, "不重复");
                    last = step.RequestedAnimation;
                    b.NotifyOneShotCompleted();
                }
            }
        });

        Run("读书与编程之间插入短动作，短动作不清空上次学习记录", () =>
        {
            var world = MakeSingleWorld(out _, out _);
            var b = NewBrain(new ScriptedRandom());
            b.SetParkingMode(ParkingMode.StandInPlace, world, true);
            var set = AnimSet(PetActionState.Think, PetActionState.ReadBook, PetActionState.Coding);
            var selected = new List<PetActionState>();
            for (int i = 0; i < 1200 && selected.Count < 3; i++)
            {
                var r = b.Step(100, world, CompanionMode.Quiet, true, false, set);
                if (r.Phase == PetBehaviorPhase.Idle || r.RequestedAnimation is not { } a) continue;
                selected.Add(a);
                b.NotifyOneShotCompleted();
            }
            Eq(3, selected.Count, "能自主选择三轮");
            Eq(PetActionState.ReadBook, selected[0], "先阅读");
            Eq(PetActionState.Think, selected[1], "中间思考");
            Eq(PetActionState.Coding, selected[2], "保留前次阅读记录");
        });

        Run("散步和飞行都无路可走时，同一轮回退到可用原地动作", () =>
        {
            var edge = new PerchSurface(49, SurfaceKind.WindowTop, 400, 430, 500);
            var world = new WorldSnapshot(new[] { new ScreenRect(0, 0, 1200, 960) }, new[] { edge });
            var b = NewBrain(new ScriptedRandom());
            LandOn(b, edge, world, true, 415);
            var set = AnimSet(PetActionState.Think, PetActionState.RunLeft, PetActionState.RunRight, PetActionState.Fly);
            BehaviorStepResult step = default;
            for (int i = 0; i < 180; i++) step = b.Step(100, world, CompanionMode.Lively, true, true, set);
            Eq(PetActionState.Think, step.RequestedAnimation, "不抽不存在的动画也不重新等待");
        });

        Run("原地站立能按陪伴模式选择阅读或编程，连续两次不重复", () =>
        {
            var world = MakeSingleWorld(out _, out _);
            var set = AnimSet(PetActionState.Idle, PetActionState.ReadBook, PetActionState.Coding);
            foreach (var mode in new[] { CompanionMode.Quiet, CompanionMode.Lively })
            {
                var b = NewBrain(new ScriptedRandom());
                b.SetParkingMode(ParkingMode.StandInPlace, world, true);
                var selected = new List<PetActionState>();
                for (int i = 0; i < 1500 && selected.Count < 2; i++)
                {
                    var r = b.Step(100, world, mode, true, false, set);
                    if (r.Phase == PetBehaviorPhase.Activity && r.RequestedAnimation is { } act)
                        selected.Add(act);
                    Near(100, r.Top, .01, "原地站立不会下坠");
                }
                Eq(2, selected.Count, "能自主播放");
                Eq(mode == CompanionMode.Quiet ? PetActionState.ReadBook : PetActionState.Coding, selected[0], "符合模式偏好");
                True(selected[0] != selected[1], "避免重复");
            }
        });

        Run("Sleep/SitDangle/ReadBook/Coding 缺失均回退 Idle，未知状态仍回退 Idle", () =>
        {
            var p = new SpriteTimelinePlayer(MakeMinimalManifest());
            foreach (var state in new[] { PetActionState.Sleep, PetActionState.SitDangle, PetActionState.ReadBook, PetActionState.Coding })
            {
                p.Play(state, restartIfSame: true);
                Eq(PetActionState.Idle, p.CurrentState, $"{state} 缺失应回退 Idle");
                Eq(new GridCoord(0, 0), p.CurrentFrame, $"{state} 回退后帧坐标");
            }
            p.Play((PetActionState)999, restartIfSame: true);
            Eq(PetActionState.Idle, p.CurrentState, "未知状态应回退 Idle");
        });
    }

    // ---------- AutonomousPetBrain 升级测试 ----------

    private static IReadOnlySet<PetActionState> AnimSet(params PetActionState[] states)
        => new HashSet<PetActionState>(states);

    private static void RunBrainUpgradeTests()
    {
        Console.WriteLine("[AutonomousPetBrain 升级]");

        Run("allowRandomFlight=false 长时段绝不主动乱飞，但仍正常 Walk/Emote", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain(new Random(101));
            LandOn(b, floor, world, true, 300, CompanionMode.Lively);
            bool sawWalk = false, sawEmote = false;
            for (int i = 0; i < 12000; i++) // 约 192 秒
            {
                var r = b.Step(16, world, CompanionMode.Lively, true, allowRandomFlight: false);
                True(r.Phase != PetBehaviorPhase.Fly, $"关闭乱飞第 {i} 帧出现主动 Fly");
                if (r.Phase == PetBehaviorPhase.Walk) sawWalk = true;
                if (r.Phase == PetBehaviorPhase.Emote) sawEmote = true;
            }
            True(sawWalk, "关闭乱飞后原 Fly 概率应分配给 Walk");
            True(sawEmote, "关闭乱飞后仍应有 Emote");
        });

        Run("allowRandomFlight=false 窗口消失仍扑翅救场：Fall -> WingCatch 稳落地面", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain(new Random(102));
            LandOn(b, window, world, true, 650);
            var floorOnly = new WorldSnapshot(
                new[] { new ScreenRect(0, 0, 1920, 1040) },
                new[] { floor });
            bool sawFall = false, sawWingCatch = false, landed = false;
            for (int i = 0; i < 2000; i++)
            {
                var r = b.Step(16, floorOnly, CompanionMode.Lively, true, allowRandomFlight: false);
                if (r.Phase == PetBehaviorPhase.Fall) sawFall = true;
                if (r.Phase == PetBehaviorPhase.WingCatch) sawWingCatch = true;
                if (r.Phase == PetBehaviorPhase.Idle && r.PerchedSurfaceId == floor.SurfaceId) { landed = true; break; }
            }
            True(sawFall, "关闭乱飞不影响失足 Fall");
            True(sawWingCatch, "关闭乱飞不影响扑翅救场 WingCatch");
            True(landed, "应安全落到地面");
        });

        Run("飞行中途关闭乱飞：当前这一程优雅飞完落地，之后不再主动乱飞", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain(new Random(103));
            LandOn(b, floor, world, true, 300);
            b.ForceFlyTo(window, 650);
            for (int i = 0; i < 10; i++)
                b.Step(16, world, CompanionMode.Lively, true, allowRandomFlight: true);
            Eq(PetBehaviorPhase.Fly, b.Phase, "前置应正在主动飞行");

            bool landed = false;
            for (int i = 0; i < 2000; i++)
            {
                var r = b.Step(16, world, CompanionMode.Lively, true, allowRandomFlight: false);
                if (r.Phase == PetBehaviorPhase.Idle && r.PerchedSurfaceId == window.SurfaceId) { landed = true; break; }
            }
            True(landed, "关闭乱飞后当前这一程应优雅飞完落到目标窗口");

            for (int i = 0; i < 4000; i++)
            {
                var r = b.Step(16, world, CompanionMode.Lively, true, allowRandomFlight: false);
                True(r.Phase != PetBehaviorPhase.Fly, "落地后不应再发起新的主动乱飞");
            }
        });

        Run("EnterSleep/WakeUp：入睡安静不自主动作，叫醒优雅回 Idle", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain(new Random(104));
            LandOn(b, floor, world, true, 700);
            b.EnterSleep();
            Eq(PetBehaviorPhase.Sleep, b.Phase, "EnterSleep 进入 Sleep");
            var first = b.Step(16, world, CompanionMode.Lively, true);
            Eq(PetActionState.Sleep, first.RequestedAnimation, "入睡应请求 Sleep 动画");
            True(!first.AllowGaze && !first.AllowBlink, "睡眠禁止注视与眨眼");

            for (int i = 0; i < 6000; i++) // 约 96 秒
            {
                var r = b.Step(16, world, CompanionMode.Lively, true);
                True(r.Phase == PetBehaviorPhase.Sleep, $"睡眠第 {i} 帧不应自主切换阶段（{r.Phase}）");
                True(!r.AllowGaze && !r.AllowBlink, "睡眠期间持续禁止注视与眨眼");
            }
            b.WakeUp();
            Eq(PetBehaviorPhase.Idle, b.Phase, "WakeUp 优雅回 Idle");
            var awake = b.Step(16, world, CompanionMode.Lively, true);
            True(awake.AllowGaze && awake.AllowBlink, "醒来恢复注视与眨眼");
        });

        Run("危险阶段 EnterSleep 被忽略（Dragged/Fly），非危险阶段可入睡", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain(new Random(105));
            LandOn(b, floor, world, true, 300);
            b.ForceFlyTo(window, 650);
            b.EnterSleep();
            Eq(PetBehaviorPhase.Fly, b.Phase, "Fly 期间 EnterSleep 应被忽略");

            b.BeginDrag(300, 200);
            b.EnterSleep();
            Eq(PetBehaviorPhase.Dragged, b.Phase, "Dragged 期间 EnterSleep 应被忽略");
        });

        Run("睡着时脚下窗口被关：解除停靠 Fall -> WingCatch 安全落地并自动醒来", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain(new Random(106));
            LandOn(b, window, world, true, 650);
            b.EnterSleep();
            Eq(PetBehaviorPhase.Sleep, b.Phase, "前置在窗口上入睡");

            var floorOnly = new WorldSnapshot(
                new[] { new ScreenRect(0, 0, 1920, 1040) },
                new[] { floor });
            bool sawFall = false, sawWingCatch = false, landed = false, landedPulse = false;
            double maxFoot = double.MinValue;
            for (int i = 0; i < 2000; i++)
            {
                var r = b.Step(16, floorOnly, CompanionMode.Lively, true);
                maxFoot = Math.Max(maxFoot, b.Body.FootY);
                if (r.Phase == PetBehaviorPhase.Fall) sawFall = true;
                if (r.Phase == PetBehaviorPhase.WingCatch) sawWingCatch = true;
                if (r.JustLanded) landedPulse = true;
                if (r.Phase == PetBehaviorPhase.Idle && r.PerchedSurfaceId == floor.SurfaceId) { landed = true; break; }
            }
            True(sawFall, "睡着关窗应先解除停靠进入 Fall");
            True(sawWingCatch, "应自动扑翅缓冲 WingCatch");
            True(landed, "应安全落到地面");
            True(landedPulse, "落地那一帧应有 JustLanded 脉冲");
            Eq(PetBehaviorPhase.Idle, b.Phase, "落地后应自动醒来回 Idle（而非继续 Sleep）");
            True(maxFoot <= floor.TopY + 0.5, "绝不掉出地面");
        });

        Run("睡着时关闭 windowPerchEnabled：同样扑翅安全落地并自动醒来", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain(new Random(107));
            LandOn(b, window, world, true, 650);
            b.EnterSleep();
            bool landed = false;
            for (int i = 0; i < 2000; i++)
            {
                var r = b.Step(16, world, CompanionMode.Lively, false, allowRandomFlight: false);
                if (r.Phase == PetBehaviorPhase.Idle && r.PerchedSurfaceId == floor.SurfaceId) { landed = true; break; }
            }
            True(landed, "关闭停靠开关后睡着的桌宠应安全落到地面");
            Eq(PetBehaviorPhase.Idle, b.Phase, "落地后自动醒来回 Idle");
        });

        Run("手动晃腿坐到窗沿，保持脚底锚点，起身和拖动没有坐姿偏移", () =>
        {
            var world = MakeSingleWorld(out _, out var window);
            var b = NewBrain();
            LandOn(b, window, world, true, 630);
            var set = AnimSet(PetActionState.SitDangle, PetActionState.Idle);
            BehaviorStepResult Tick() => b.Step(16, world, CompanionMode.Quiet, true, false, set);
            double standing = b.Body.Top;
            b.NotifyOneShotStarted(PetActionState.SitDangle);
            var first = Tick();
            Eq(PetBehaviorPhase.Sit, first.Phase, "菜单也进入坐姿");
            True(first.Top >= standing && first.Top < standing + 2, "坐下缓入");
            for (int i = 0; i < 30; i++) Tick();
            var seated = Tick();
            True(seated.Top > standing + 28, "鞋子垂到窗沿下方");
            Near(window.TopY, b.Body.FootY, .01, "保持原平台锚点");
            for (int i = 0; i < 450; i++) Tick();
            Eq(PetBehaviorPhase.Idle, b.Phase, "结束晃腿");
            Near(standing, Tick().Top, .01, "回到原位");
            b.NotifyOneShotStarted(PetActionState.SitDangle);
            for (int i = 0; i < 30; i++) Tick();
            b.BeginDrag(608, 150);
            Near(150, Tick().Top, .01, "拖拽无跳动");
        });

        Run("地面和空白处晃腿不会掉出屏幕或误触发下落", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            foreach (bool parked in new[] { true, false })
            {
                var b = NewBrain();
                if (parked) b.EndDrag(world, true);
                else LandOn(b, floor, world, true, 300);
                double top = b.Body.Top;
                b.NotifyOneShotStarted(PetActionState.SitDangle);
                for (int i = 0; i < 60; i++)
                {
                    var step = b.Step(16, world, CompanionMode.Lively, true);
                    Eq(PetBehaviorPhase.Sit, step.Phase, "安稳坐下");
                    Near(top, step.Top, .01, "不向下偏移");
                }
            }
        });

        Run("坐着时起飞和窗口消失都会从当前可见位置出发", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            foreach (bool fly in new[] { true, false })
            {
                var b = NewBrain();
                LandOn(b, window, world, true, 600);
                b.NotifyOneShotStarted(PetActionState.SitDangle);
                for (int i = 0; i < 30; i++) b.Step(16, world, CompanionMode.Lively, true);
                var seated = b.Step(16, world, CompanionMode.Lively, true);
                if (fly) b.ForceFlyTo(floor, 900);
                var next = b.Step(16, world, CompanionMode.Lively, false);
                Eq(fly ? PetBehaviorPhase.Fly : PetBehaviorPhase.Fall, next.Phase, "离开坐姿");
                Near(seated.Top, next.Top, 2, "第一帧不跳回站立高度");
            }
        });

        Run("空中悬停不会自动收翅打哈欠，安静或禁飞时始终留在原位", () =>
        {
            var world = MakeSingleWorld(out _, out _);
            var set = AnimSet(PetActionState.Idle, PetActionState.Fly, PetActionState.Yawn, PetActionState.Think);
            foreach (var mode in new[] { CompanionMode.Lively, CompanionMode.Quiet })
            {
                var b = NewBrain(new ScriptedRandom());
                b.EndDrag(world, true);
                for (int i = 0; i < 1600; i++)
                {
                    var r = b.Step(100, world, mode, true, mode == CompanionMode.Quiet, set);
                    Eq(PetBehaviorPhase.Idle, r.Phase, "不擅自移动或做站姿动作");
                    True(r.RequestedAnimation is null or PetActionState.Fly, "保持振翅");
                    Near(100, r.Left, .01, "留在原处");
                    Near(100, r.Top, .01, "保持悬停高度");
                }
            }
        });

        Run("空白处松手等足一轮再出发，能选中正上方的窗沿并连续振翅", () =>
        {
            var world = MakeSingleWorld(out _, out var window);
            var onlyWindow = new WorldSnapshot(world.WorkAreas, new[] { window });
            var set = AnimSet(PetActionState.Idle, PetActionState.Fly, PetActionState.Land, PetActionState.Yawn);
            var b = NewBrain(new ScriptedRandom());
            b.BeginDrag(554, 575);
            b.SetFrequency(ActivityFrequency.Energetic);
            BehaviorStepResult Tick() => b.Step(100, onlyWindow, CompanionMode.Lively, true, true, set);
            Eq(PetActionState.Fly, Tick().RequestedAnimation, "拖起振翅");
            b.EndDrag(onlyWindow, true);
            for (int i = 1; i < 80; i++) Eq(PetBehaviorPhase.Idle, Tick().Phase, "至少等待完整一轮");
            var fly = Tick();
            Eq(PetBehaviorPhase.Fly, fly.Phase, "能飞到同一横坐标的上方窗沿");
            True(fly.RequestedAnimation is null, "出发时延续当前飞行帧");
            for (int i = 0; i < 35 && b.Phase == PetBehaviorPhase.Fly; i++) Tick();
            Eq(window.SurfaceId, b.Body.PerchedSurfaceId, "实际落在窗沿");
            Near(window.TopY, b.Body.FootY, .01, "落点高度");
        });

        Run("自主飞行优先探索新窗沿，只剩上一站时允许折返，手动目标不受限", () =>
        {
            var desktop = MakeSingleWorld(out _, out var a);
            var b = new PerchSurface(101, SurfaceKind.WindowTop, 1100, 1500, 520);
            var c = new PerchSurface(102, SurfaceKind.WindowTop, 20, 340, 600);
            var all = new WorldSnapshot(desktop.WorkAreas, new[] { a, b, c });
            var pet = NewBrain(new ScriptedRandom());
            var set = AnimSet(PetActionState.Idle, PetActionState.Fly);
            pet.SetFrequency(ActivityFrequency.VeryEnergetic);
            void Explore(WorldSnapshot world, long expected)
            {
                for (int i = 0; i < 100; i++)
                {
                    var result = pet.Step(100, world, CompanionMode.Lively, true, true, set);
                    if (result.JustLanded) break;
                }
                Eq(expected, pet.Body.PerchedSurfaceId, "探索落点");
            }
            LandOn(pet, a, all, true, 650);
            LandOn(pet, b, all, true, 1300);
            Explore(all, c.SurfaceId);
            Explore(new WorldSnapshot(desktop.WorkAreas, new[] { b, c }), b.SurfaceId);
            LandOn(pet, c, all, true, 180);
        });

        Run("空中没有合法落点时继续悬停，恢复落点后再出发", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var empty = new WorldSnapshot(world.WorkAreas, Array.Empty<PerchSurface>());
            var b = new AutonomousPetBrain(864, 100, 192, 208, new ScriptedRandom());
            b.EndDrag(empty, true);
            var set = AnimSet(PetActionState.Idle, PetActionState.Fly);
            for (int i = 0; i < 360; i++)
                Eq(PetBehaviorPhase.Idle, b.Step(100, empty, CompanionMode.Lively, false, true, set).Phase, "不凭空飞走");
            for (int i = 0; i < 215; i++)
                b.Step(100, world, CompanionMode.Lively, false, true, set);
            Eq(floor.SurfaceId, b.Body.PerchedSurfaceId, "能落到正下方的地面");
        });

        Run("空闲时原地打哈欠，保持轻放位置，至少间隔 90 秒，缺图不触发", () =>
        {
            var yawn = PetActionState.Yawn;
            var world = MakeSingleWorld(out _, out _);
            foreach (bool installed in new[] { true, false })
            {
                var b = NewBrain(new ScriptedRandom());
                b.SetParkingMode(ParkingMode.StandInPlace, world, true);
                b.BeginDrag(935, 165);
                b.EndDrag(world, true);
                var set = installed ? AnimSet(PetActionState.Idle, yawn) : AnimSet(PetActionState.Idle);
                int last = -1000, count = 0;
                for (int i = 0; i < 1600; i++)
                {
                    var r = b.Step(100, world, CompanionMode.Lively, true, false, set);
                    Near(935, r.Left, .01, "原地");
                    Near(165, r.Top, .01, "不下坠");
                    if (r.RequestedAnimation != yawn) continue;
                    True(i - last >= 900, "不连续打哈欠");
                    last = i;
                    count++;
                }
                Eq(installed ? 2 : 0, count, "只播放已加载的哈欠");
            }
        });

        Run("原地站立关闭自主飞行和停靠后，甩出、靠近窗沿、贴地均原地收翅", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var animations = AnimSet(PetActionState.Idle, PetActionState.Fly, PetActionState.Land);
            var b = NewBrain(new Random(29));
            b.SetParkingMode(ParkingMode.StandInPlace, world, true);
            BehaviorStepResult Tick() => b.Step(16, world, CompanionMode.Lively, false, false, animations);
            True(Tick().RequestedAnimation is null, "启动不播放起落动画");
            foreach (var y in new[] { 190, window.TopY - 208 * AutonomousPetBrain.FootRatio + 9,
                         floor.TopY - 208 * AutonomousPetBrain.FootRatio - 6 })
            {
                b.BeginDrag(510, y);
                Eq(PetActionState.Fly, Tick().RequestedAnimation, "拖起飞行");
                b.UpdateDrag(565, y, 880, -710);
                b.EndDrag(world, false);
                var touch = Tick();
                Eq(PetActionState.Land, touch.RequestedAnimation, "松手收翅");
                True(touch.JustLanded && !Tick().JustLanded, "一次轻缓的着陆反馈");
                b.NotifyOneShotCompleted();
                Eq(PetActionState.Idle, Tick().RequestedAnimation, "收翅后站好");
                for (int i = 0; i < 3000; i++)
                {
                    var r = Tick();
                    Near(565, r.Left, .001, "禁止横移");
                    Near(y, r.Top, .001, "既不下坠也不吸附");
                    True(r.Phase is PetBehaviorPhase.Idle or PetBehaviorPhase.Emote, "只允许原地动作");
                    True(r.PerchedSurfaceId is null && r.RequestedAnimation != PetActionState.Fly, "原地无飞行");
                }
            }
        });

        Run("原地站立能贴窗跟随，窗口关闭时保留位置和睡眠", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain();
            b.SetParkingMode(ParkingMode.StandInPlace, world, true);
            var y = window.TopY - b.Body.Height * AutonomousPetBrain.FootRatio;
            b.BeginDrag(530, y + 7);
            b.EndDrag(world, true);
            Eq(window.SurfaceId, b.Body.PerchedSurfaceId, "贴近窗口上沿可停靠");
            Near(window.TopY, b.Body.FootY, .01, "脚底对齐");
            var moved = new PerchSurface(window.SurfaceId, SurfaceKind.WindowTop, 460, 960, 530);
            var changed = new WorldSnapshot(world.WorkAreas, new[] { floor, moved });
            var step = b.Step(16, changed, CompanionMode.Lively, true, false);
            Near(590, step.Left, .01, "横向跟随");
            Near(y + 30, step.Top, .01, "上下跟随");
            b.EnterSleep();
            var empty = new WorldSnapshot(world.WorkAreas, new[] { floor });
            step = b.Step(16, empty, CompanionMode.Lively, true, false);
            Eq(PetBehaviorPhase.Sleep, step.Phase, "窗沿消失不惊醒");
            True(step.PerchedSurfaceId is null, "解除绑定");
            Near(y + 30, step.Top, .01, "不掉落");
            b.BeginDrag(530, y + 7);
            b.EndDrag(world, false);
            True(b.Body.PerchedSurfaceId is null, "关停靠后不吸附");
            Near(y + 7, b.Body.Top, .01, "留在松手位置");
        });

        Run("原地站立只在允许时主动飞，手动飞行独立，落地不擅自散步", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var set = AnimSet(PetActionState.Idle, PetActionState.Fly, PetActionState.Land);
            // 从地面中心上方出发，窗口是唯一足够远的候选位置。
            var b = new AutonomousPetBrain(864, 100, 192, 208, new ScriptedRandom());
            b.SetParkingMode(ParkingMode.StandInPlace, world, true);
            for (int i = 0; i < 900; i++)
                Eq(PetBehaviorPhase.Idle, b.Step(100, world, CompanionMode.Quiet, true, true, set).Phase, "安静不飞");
            for (int i = 0; i < 600 && b.Phase != PetBehaviorPhase.Fly; i++)
                b.Step(100, world, CompanionMode.Lively, true, true, set);
            Eq(PetBehaviorPhase.Fly, b.Phase, "活泼并开启后可起飞");
            for (int i = 0; i < 900; i++)
                b.Step(100, world, CompanionMode.Lively, true, false, set);
            Eq(window.SurfaceId, b.Body.PerchedSurfaceId, "在途关闭仍会到达窗口");
            Near(650, b.Body.CenterX, .01, "不在窗沿擅自移动");
            b.ForceFlyTo(floor, 1250);
            Eq(PetBehaviorPhase.Fly, b.Phase, "关闭自主飞行仍允许手动飞行");
            for (int i = 0; i < 900; i++)
                b.Step(100, world, CompanionMode.Lively, true, false, set);
            Near(1250, b.Body.CenterX, .01, "到达后关闭自主出行就停住");
            for (int i = 0; i < 600 && b.Phase != PetBehaviorPhase.Fly; i++)
                b.Step(100, world, CompanionMode.Lively, false, true, set);
            Eq(PetBehaviorPhase.Fly, b.Phase, "单屏关掉窗口停靠也可以换个位置");
            for (int i = 0; i < 60; i++)
                b.Step(100, world, CompanionMode.Lively, false, false, set);
            Eq(floor.SurfaceId, b.Body.PerchedSurfaceId, "仍在桌面底边");
            True(b.Body.CenterX < 960, "到了桌面另一侧");
        });

        Run("空中切换站立立即停住，互动和睡醒回站姿，切回悬停能再飞", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain();
            var animations = AnimSet(PetActionState.Idle, PetActionState.Fly, PetActionState.Land, PetActionState.Wave);
            BehaviorStepResult Tick() => b.Step(16, world, CompanionMode.Quiet, true, false, animations);
            b.ForceFlyTo(window, 600);
            for (int i = 0; i < 20; i++) Tick();
            var anchor = b.Body;
            b.SetParkingMode(ParkingMode.StandInPlace, world, true);
            Eq(PetActionState.Land, Tick().RequestedAnimation, "空中收翅");
            b.NotifyOneShotCompleted();
            Tick();
            b.NotifyOneShotStarted(PetActionState.Wave);
            Eq(PetActionState.Wave, Tick().RequestedAnimation, "仍可互动");
            b.NotifyOneShotCompleted();
            Eq(PetActionState.Idle, Tick().RequestedAnimation, "互动后站立");
            b.EnterSleep();
            Eq(PetBehaviorPhase.Sleep, Tick().Phase, "悬空入睡不跌落");
            b.WakeUp();
            Eq(PetActionState.Idle, Tick().RequestedAnimation, "醒来站立");
            Near(anchor.Left, b.Body.Left, .001, "停在切换位置");
            Near(anchor.Top, b.Body.Top, .001, "保持高度");
            b.SetParkingMode(ParkingMode.FreeHover, world, true);
            Eq(PetActionState.Fly, Tick().RequestedAnimation, "恢复悬停");
            b.ForceFlyTo(floor, 1300);
            Eq(PetBehaviorPhase.Fly, Tick().Phase, "恢复主动飞行");
        });

        Run("原地站立关闭停靠不失足，切回自由悬停后恢复吸附、失足和甩出", () =>
        {
            var world = MakeSingleWorld(out _, out var window);
            var b = NewBrain();
            LandOn(b, window, world, true, 625);
            b.SetParkingMode(ParkingMode.StandInPlace, world, true);
            var staying = b.Step(50, world, CompanionMode.Lively, false);
            Eq(PetBehaviorPhase.Idle, staying.Phase, "关闭停靠也不失足");
            b.SetParkingMode(ParkingMode.FreeHover, world, true);
            Eq(window.SurfaceId, b.Body.PerchedSurfaceId, "恢复吸附");
            Eq(PetBehaviorPhase.Fall, b.Step(16, world, CompanionMode.Lively, false).Phase, "恢复失足");
            b.BeginDrag(1010, 200);
            b.SetParkingMode(ParkingMode.StandInPlace, world, true);
            Eq(PetBehaviorPhase.Dragged, b.Phase, "切换不抢拖拽");
            b.UpdateDrag(1210, 210, 720, 0);
            b.EndDrag(world, true);
            Eq(PetBehaviorPhase.Idle, b.Phase, "没有收翅图也能站住");
            b.SetParkingMode(ParkingMode.FreeHover, world, true);
            b.BeginDrag(1010, 200);
            b.UpdateDrag(1210, 210, 720, 0);
            b.EndDrag(world, true);
            Eq(PetBehaviorPhase.Fall, b.Phase, "恢复甩出");
        });

        Run("停靠窗沿自动解锁 SitDangle：高概率进入 Sit 晃腿 8~16 秒后回 Idle", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain(new Random(108));
            LandOn(b, window, world, true, 650);
            var set = AnimSet(PetActionState.Idle, PetActionState.RunRight, PetActionState.RunLeft,
                PetActionState.Think, PetActionState.Review, PetActionState.DragHover, PetActionState.SitDangle);

            bool sawSit = false, requestedDangle = false;
            int sitFrames = 0;
            for (int i = 0; i < 15000; i++) // 约 240 秒，覆盖多次窗沿动作选择
            {
                var r = b.Step(16, world, CompanionMode.Lively, true, allowRandomFlight: false, availableAnimations: set);
                if (r.Phase == PetBehaviorPhase.Sit)
                {
                    sawSit = true;
                    sitFrames++;
                    Eq(window.SurfaceId, r.PerchedSurfaceId, "晃腿应停靠在窗沿");
                    if (r.RequestedAnimation == PetActionState.SitDangle) requestedDangle = true;
                    True(!r.AllowGaze && !r.AllowBlink, "晃腿期间不抢视线");
                }
                else if (sawSit)
                {
                    break; // 第一段晃腿结束
                }
            }
            True(sawSit, "停靠窗沿且解锁 SitDangle 应进入 Sit");
            True(requestedDangle, "Sit 应请求 SitDangle 动画");
            double sitMs = sitFrames * 16.0;
            True(sitMs >= 8000 - 32 && sitMs <= 16000 + 32, $"晃腿时长 {sitMs}ms 应在 8~16 秒");
            Eq(PetBehaviorPhase.Idle, b.Phase, "晃腿结束应回 Idle");
        });

        Run("安静模式解锁 ReadBook/Coding：进入 Activity 安静陪伴 10~18 秒，绝不 Walk/Fly", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain(new Random(109));
            LandOn(b, floor, world, true, 700);
            var set = AnimSet(PetActionState.Idle, PetActionState.Think, PetActionState.Review,
                PetActionState.ReadBook, PetActionState.Coding);

            bool sawActivity = false, requestedValid = false;
            int actFrames = 0;
            for (int i = 0; i < 40000; i++) // 约 640 秒
            {
                var r = b.Step(16, world, CompanionMode.Quiet, true, allowRandomFlight: false, availableAnimations: set);
                True(r.Phase != PetBehaviorPhase.Walk && r.Phase != PetBehaviorPhase.Fly, "安静模式绝不 Walk/Fly");
                if (r.Phase == PetBehaviorPhase.Activity)
                {
                    sawActivity = true;
                    actFrames++;
                    True(!r.AllowGaze && !r.AllowBlink, "活动期间不抢视线");
                    if (r.RequestedAnimation == PetActionState.ReadBook || r.RequestedAnimation == PetActionState.Coding)
                        requestedValid = true;
                }
                else if (sawActivity)
                {
                    break;
                }
            }
            True(sawActivity, "安静模式解锁看书/写代码应进入 Activity");
            True(requestedValid, "Activity 应请求 ReadBook 或 Coding");
            double actMs = actFrames * 16.0;
            True(actMs >= 10000 - 32 && actMs <= 18000 + 32, $"活动时长 {actMs}ms 应在 10~18 秒");
            Eq(PetBehaviorPhase.Idle, b.Phase, "活动结束应回 Idle");
        });

        Run("Fly/WingCatch 动画升级：清单含 Fly 请求真飞行，缺 Fly 仍回退 DragHover", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var withFly = AnimSet(PetActionState.Idle, PetActionState.DragHover, PetActionState.Fly, PetActionState.Sleep);
            var b = NewBrain(new Random(110));
            LandOn(b, floor, world, true, 300);
            b.ForceFlyTo(window, 650);
            var fly = b.Step(16, world, CompanionMode.Quiet, true, allowRandomFlight: true, availableAnimations: withFly);
            Eq(PetActionState.Fly, fly.RequestedAnimation, "有专属飞行图应请求 Fly");

            // 睡着关窗触发 WingCatch，同样升级为 Fly。
            var b2 = NewBrain(new Random(111));
            LandOn(b2, window, world, true, 650);
            b2.EnterSleep();
            var floorOnly = new WorldSnapshot(
                new[] { new ScreenRect(0, 0, 1920, 1040) },
                new[] { floor });
            bool wingRequestedFly = false;
            for (int i = 0; i < 2000; i++)
            {
                var r = b2.Step(16, floorOnly, CompanionMode.Quiet, true, allowRandomFlight: false, availableAnimations: withFly);
                if (r.Phase == PetBehaviorPhase.WingCatch && r.RequestedAnimation == PetActionState.Fly)
                    wingRequestedFly = true;
                if (r.Phase == PetBehaviorPhase.Idle && r.PerchedSurfaceId == floor.SurfaceId) break;
            }
            True(wingRequestedFly, "WingCatch 有飞行图也应请求 Fly");

            // 清单缺 Fly：回退 DragHover（没图不空播）。
            var noFly = AnimSet(PetActionState.Idle, PetActionState.DragHover);
            var b3 = NewBrain(new Random(112));
            LandOn(b3, floor, world, true, 300);
            b3.ForceFlyTo(window, 650);
            var fallback = b3.Step(16, world, CompanionMode.Quiet, true, allowRandomFlight: true, availableAnimations: noFly);
            Eq(PetActionState.DragHover, fallback.RequestedAnimation, "缺 Fly 应回退 DragHover");
        });

        Run("JustLanded 落地单帧脉冲：高空坠落恰一帧 true 且携带冲击速度，其余帧 false", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain(new Random(113));
            b.BeginDrag(300, 200);
            b.UpdateDrag(1500 - 96, 100, 0, 550); // 高空甩出，远离平台
            b.EndDrag(world, true);
            Eq(PetBehaviorPhase.Fall, b.Phase, "高空松手进入 Fall");

            int landedCount = 0;
            double impactVy = 0;
            bool landed = false;
            for (int i = 0; i < 2000; i++)
            {
                var r = b.Step(16, world, CompanionMode.Quiet, true);
                if (r.JustLanded)
                {
                    landedCount++;
                    impactVy = r.VelocityY;
                    Eq(PetBehaviorPhase.Idle, r.Phase, "落地帧应已回 Idle");
                    Eq(floor.SurfaceId, r.PerchedSurfaceId, "落地帧应绑定地面");
                }
                if (r.Phase == PetBehaviorPhase.Idle && r.PerchedSurfaceId == floor.SurfaceId) { landed = true; }
            }
            True(landed, "应安全落地");
            Eq(1, landedCount, "整个坠落过程 JustLanded 应恰好出现一帧");
            True(impactVy > 50, $"落地帧应携带正的竖直冲击速度（{impactVy}）");

            // 落地后持续 Idle 不应再有脉冲。
            for (int i = 0; i < 50; i++)
            {
                var r = b.Step(16, world, CompanionMode.Quiet, true);
                True(!r.JustLanded, "落地后持续 Idle 不应再有 JustLanded");
            }
        });

        Run("轻放吸附落台也输出 JustLanded 单帧脉冲", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain(new Random(114));
            b.BeginDrag(400, 300);
            double top = floor.TopY - 208 * AutonomousPetBrain.FootRatio;
            b.UpdateDrag(500 - 96, top, 0, 0);
            b.EndDrag(world, true);
            Eq(PetBehaviorPhase.Idle, b.Phase, "轻放直接回 Idle");
            var r = b.Step(16, world, CompanionMode.Quiet, true);
            True(r.JustLanded, "轻放落台后首帧应有 JustLanded");
            var r2 = b.Step(16, world, CompanionMode.Quiet, true);
            True(!r2.JustLanded, "脉冲仅一帧，次帧应消费完毕");
        });

        Run("开始散步先转头，停下前收步，途中拖起立即取消转身", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain(new ScriptedRandom());
            LandOn(b, floor, world, true, 930);
            var set = AnimSet(PetActionState.Idle, PetActionState.RunRight, PetActionState.RunLeft);
            b.SetFrequency(ActivityFrequency.VeryEnergetic);
            void Tick() => b.Step(16, world, CompanionMode.Lively, true, false, set);
            for (int i = 0; i < 400 && b.Phase != PetBehaviorPhase.Walk; i++) Tick();
            True(b.TurnProgress is <= .01, "起步先看向目标");
            bool running = false, braking = false;
            int glanceMs = 0;
            for (int i = 0; i < 300 && b.Phase == PetBehaviorPhase.Walk; i++)
            {
                Tick();
                if (b.TurnProgress == null && b.Phase == PetBehaviorPhase.Walk) running = true;
                if (!running && b.TurnProgress is >= .25 and < .65) glanceMs += 16;
                if (running && b.TurnProgress is < .7) braking = true;
            }
            True(running && braking && b.Phase == PetBehaviorPhase.Idle, "侧身移动后转正");
            True(glanceMs >= 64, $"视线先行的中间姿势只持续 {glanceMs} ms");
            True(b.TurnProgress == null, "结束没有残留");
            for (int i = 0; i < 400 && b.Phase != PetBehaviorPhase.Walk; i++) Tick();
            True(b.TurnProgress.HasValue, "第二次转身");
            b.BeginDrag(50, 90);
            True(b.TurnProgress == null, "拖起优先");
        });

        Run("散步步频与显示尺寸对应，窗口平移不计入脚下距离", () =>
        {
            Near(920, SpriteTimelinePlayer.StrideTime(128, 230), .01, "默认一圈");
            Near(920, SpriteTimelinePlayer.StrideTime(192, 345), .01, "150% 一圈");
            Near(0, SpriteTimelinePlayer.StrideTime(0, 345), .01, "原地跟窗");
        });

        Run("Walk 平滑加减速与速度输出：起步柔和、中段满速、末段减速、方向一致", () =>
        {
            var world = MakeSingleWorld(out var floor, out _);
            var b = NewBrain(new Random(115));
            LandOn(b, floor, world, true, 300, CompanionMode.Lively);
            // 等到进入 Walk。
            bool walking = false;
            for (int i = 0; i < 6000; i++)
            {
                b.Step(16, world, CompanionMode.Lively, true);
                if (b.Phase == PetBehaviorPhase.Walk) { walking = true; break; }
            }
            True(walking, "前置应先触发一次 Walk");

            var speeds = new List<double>();
            int dir = 0;
            double prevCx = b.Body.CenterX;
            for (int i = 0; i < 1000; i++)
            {
                var r = b.Step(16, world, CompanionMode.Lively, true);
                if (r.Phase != PetBehaviorPhase.Walk) break;
                True(!r.JustLanded, "散步不应触发落地脉冲");
                speeds.Add(r.VelocityX);
                double cx = b.Body.CenterX;
                if (Math.Abs(cx - prevCx) > 1e-6)
                    dir = cx > prevCx ? +1 : -1;
                prevCx = cx;
                Near(0, r.VelocityY, 1e-9, "散步竖直速度应为 0");
            }
            True(speeds.Count >= 20, $"散步应持续足够帧数（{speeds.Count}）");
            double first = Math.Abs(speeds[0]);
            True(first >= 175 * 0.30 && first <= 175 * 0.55, $"起步首帧应柔和加速（{first} px/s）");
            double peak = speeds.Max(Math.Abs);
            True(peak >= 175 * 0.95, $"中段应达到满速（峰值 {peak} px/s）");
            double last = Math.Abs(speeds[^1]);
            True(last < 175 * 0.6, $"末段应柔和减速（{last} px/s）");
            True(speeds.All(v => dir == 0 || Math.Sign(v) == dir || Math.Abs(v) < 1e-6), "速度方向应与行进方向一致");
        });

        Run("Fly 输出真实瞬时速度：水平前飞、斜向上飞时竖直速度为负", () =>
        {
            var world = MakeSingleWorld(out var floor, out var window);
            var b = NewBrain(new Random(116));
            LandOn(b, floor, world, true, 300);
            b.ForceFlyTo(window, 650); // 向右飞
            bool sawPositiveVx = false, sawNegativeVy = false;
            for (int i = 0; i < 2000; i++)
            {
                var r = b.Step(16, world, CompanionMode.Quiet, true);
                if (r.Phase == PetBehaviorPhase.Fly)
                {
                    if (r.VelocityX > 50) sawPositiveVx = true;
                    if (r.VelocityY < -10) sawNegativeVy = true;
                }
                if (r.Phase == PetBehaviorPhase.Idle && r.PerchedSurfaceId == window.SurfaceId) break;
            }
            True(sawPositiveVx, "右飞应输出正水平速度");
            True(sawNegativeVy, "向上飞应输出负竖直速度");
        });

        Run("Dragged 输出拖拽瞬时速度（UpdateDrag 注入的速度精准透传）", () =>
        {
            var world = MakeSingleWorld(out _, out _);
            var b = NewBrain(new Random(117));
            b.BeginDrag(300, 200);
            b.UpdateDrag(320, 180, 250, -120);
            var r = b.Step(16, world, CompanionMode.Quiet, true);
            Eq(PetBehaviorPhase.Dragged, r.Phase, "拖拽阶段");
            Near(250, r.VelocityX, 1e-9, "拖拽水平速度透传");
            Near(-120, r.VelocityY, 1e-9, "拖拽竖直速度透传");
            True(!r.JustLanded, "拖拽不应有落地脉冲");
        });
    }
}
