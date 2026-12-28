using System.Text;
using AnimaDesk.Core.Logic;
using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Tests;

/// <summary>
/// AnimaDesk.Core 纯逻辑单元测试入口：零外部 NuGet 依赖，自带断言与汇总。
/// 任一断言失败会输出明确原因并以非零退出码结束。
/// </summary>
public static class Program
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
        RunGazeTests(manifest);
        RunPlayerTests(manifest);
        RunSettingsTests();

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
            Eq(192, manifest.CellWidth, "CellWidth");
            Eq(208, manifest.CellHeight, "CellHeight");
            Eq(new GridCoord(0, 6), manifest.NeutralFrame.ToCoord(), "NeutralFrame");
            Eq(11, manifest.Animations.Count, "动画数量");
            Eq(16, manifest.LookDirections.Count, "注视方向数量");
            True(manifest.Animations[PetActionState.Idle].Loop, "Idle 应为循环动画");
            Eq(6, manifest.Animations[PetActionState.Idle].Frames.Count, "Idle 帧数");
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

    // ---------- GazeTracker 测试 ----------

    private static void RunGazeTests(CharacterManifest manifest)
    {
        Console.WriteLine("[GazeTracker]");
        var dirs = manifest.LookDirections;
        var neutral = manifest.NeutralFrame.ToCoord();
        GazeTracker NewTracker(double maxLook = double.PositiveInfinity) =>
            new(dirs, neutral, deadzoneRadius: 28.0, maxLookDistance: maxLook, hysteresisDeg: 6.0, minHoldMs: 45.0);

        Run("16 方向精确映射（逐方向）", () =>
        {
            for (int i = 0; i < 16; i++)
            {
                var tracker = NewTracker();
                var (dx, dy) = Vec(i * 22.5, 100);
                var r = tracker.Update(dx, dy, 100);
                True(r.IsLooking, $"方向 {i} 应注视");
                Eq(i, r.DirectionIndex, $"方向 {i} 下标");
                Eq(dirs[i].ToCoord(), r.Frame, $"方向 {i} 帧坐标");
                Near(i * 22.5, r.AngleDeg!.Value, 1e-6, $"方向 {i} 角度");
            }
        });

        Run("关键角度映射 0/45/90/180/270/337.5", () =>
        {
            var cases = new (double Angle, int Index)[]
            {
                (0, 0), (45, 2), (90, 4), (180, 8), (270, 12), (337.5, 15)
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

        Run("死区内不注视并回退中性帧", () =>
        {
            var tracker = NewTracker();
            var (dx, dy) = Vec(45, 10); // 距离 10 < 28
            var r = tracker.Update(dx, dy, 100);
            True(!r.IsLooking, "死区应不注视");
            Eq(neutral, r.Frame, "死区帧应为中性帧");
            Eq(-1, r.DirectionIndex, "死区方向下标");
            True(r.AngleDeg is null, "死区角度应为 null");
        });

        Run("死区边界：等于半径可注视，略小则不注视", () =>
        {
            var tracker = NewTracker();
            var on = tracker.Update(Vec(0, 28).Dx, Vec(0, 28).Dy, 100);
            True(on.IsLooking, "距离恰等于死区半径应注视");
            var off = tracker.Update(Vec(0, 27.9).Dx, Vec(0, 27.9).Dy, 100);
            True(!off.IsLooking, "距离略小于死区半径应不注视");
        });

        Run("超距不注视（有限 maxLookDistance）", () =>
        {
            var tracker = NewTracker(maxLook: 200);
            var far = tracker.Update(Vec(90, 300).Dx, Vec(90, 300).Dy, 100);
            True(!far.IsLooking, "距离 300 > 200 应不注视");
            Eq(neutral, far.Frame, "超距帧应为中性帧");
            var edge = tracker.Update(Vec(90, 200).Dx, Vec(90, 200).Dy, 100);
            True(edge.IsLooking, "距离恰等于上限应注视");
            var over = tracker.Update(Vec(90, 200.1).Dx, Vec(90, 200.1).Dy, 100);
            True(!over.IsLooking, "距离略超上限应不注视");
        });

        Run("默认无限上限时远距离仍注视", () =>
        {
            var tracker = NewTracker();
            var r = tracker.Update(Vec(0, 10000).Dx, Vec(0, 10000).Dy, 100);
            True(r.IsLooking, "默认无距离上限应注视");
        });

        Run("空方向表始终不注视", () =>
        {
            var tracker = new GazeTracker(new List<LookDirectionSpec>(), neutral);
            var r = tracker.Update(0, -100, 100);
            True(!r.IsLooking, "空方向表应不注视");
            Eq(neutral, r.Frame, "空方向表帧应为中性帧");
            Eq(-1, r.DirectionIndex, "空方向表下标");
        });

        Run("跨 0°/360° 滞回防抖（359° <-> 1°）", () =>
        {
            var tracker = NewTracker();
            var a = tracker.Update(Vec(1, 100).Dx, Vec(1, 100).Dy, 100);
            Eq(0, a.DirectionIndex, "1° 应锁定方向 0");
            var b = tracker.Update(Vec(359, 100).Dx, Vec(359, 100).Dy, 100);
            Eq(0, b.DirectionIndex, "359° 应维持方向 0（跨零点不抖）");
            var c = tracker.Update(Vec(1, 100).Dx, Vec(1, 100).Dy, 100);
            Eq(0, c.DirectionIndex, "回到 1° 仍维持方向 0");
            var d = tracker.Update(Vec(350, 100).Dx, Vec(350, 100).Dy, 100);
            Eq(0, d.DirectionIndex, "350° 仍在滞回带内维持方向 0");
        });

        Run("扇区边界滞回：带内维持、带外切换", () =>
        {
            var tracker = NewTracker();
            tracker.Update(Vec(0, 100).Dx, Vec(0, 100).Dy, 100); // 锁定方向 0
            var within = tracker.Update(Vec(15, 100).Dx, Vec(15, 100).Dy, 100);
            Eq(0, within.DirectionIndex, "15° 在滞回带内（<11.25+6）应维持方向 0");
            var outside = tracker.Update(Vec(18, 100).Dx, Vec(18, 100).Dy, 100);
            Eq(1, outside.DirectionIndex, "18° 超出滞回带应切换到最近方向 22.5（下标 1）");
        });

        Run("minHoldMs 防抖：保持期内不切换、期满后可切换", () =>
        {
            var tracker = NewTracker();
            tracker.Update(Vec(0, 100).Dx, Vec(0, 100).Dy, 0); // 锁定方向 0，计时清零
            var held = tracker.Update(Vec(20, 100).Dx, Vec(20, 100).Dy, 10);
            Eq(0, held.DirectionIndex, "20° 虽超滞回带，但保持期仅 10ms<45ms 应维持方向 0");
            var released = tracker.Update(Vec(20, 100).Dx, Vec(20, 100).Dy, 40);
            Eq(1, released.DirectionIndex, "累计 50ms≥45ms 后应切换到最近方向 22.5（下标 1）");
        });

        Run("Reset 清空锁定与保持计时", () =>
        {
            var tracker = NewTracker();
            tracker.Update(Vec(0, 100).Dx, Vec(0, 100).Dy, 100); // 锁定方向 0
            tracker.Reset();
            var r = tracker.Update(Vec(90, 100).Dx, Vec(90, 100).Dy, 0);
            Eq(4, r.DirectionIndex, "Reset 后应立即按最近方向 90（下标 4）锁定");
        });

        Run("进入死区会重置锁定", () =>
        {
            var tracker = NewTracker();
            tracker.Update(Vec(0, 100).Dx, Vec(0, 100).Dy, 100); // 锁定方向 0
            var dead = tracker.Update(Vec(0, 10).Dx, Vec(0, 10).Dy, 100);
            True(!dead.IsLooking, "进入死区应不注视");
            var r = tracker.Update(Vec(90, 100).Dx, Vec(90, 100).Dy, 0);
            Eq(4, r.DirectionIndex, "死区重置后应重新按最近方向锁定");
        });
    }

    // ---------- SpriteTimelinePlayer 测试 ----------

    private static void RunPlayerTests(CharacterManifest manifest)
    {
        Console.WriteLine("[SpriteTimelinePlayer]");

        Run("初始状态为 Idle 第 0 帧", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            Eq(PetActionState.Idle, p.CurrentState, "初始状态");
            Eq(0, p.CurrentFrameIndex, "初始帧下标");
            Eq(new GridCoord(0, 0), p.CurrentFrame, "初始帧坐标");
            True(!p.IsPlayingOneShot, "Idle 循环不应是一次性");
        });

        Run("循环动画按帧时长精确推进", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            p.Advance(279); // Idle 第 0 帧时长 280，未到边界
            Eq(0, p.CurrentFrameIndex, "279ms 仍在第 0 帧");
            p.Advance(1); // 累计 280，进入第 1 帧
            Eq(1, p.CurrentFrameIndex, "280ms 应进入第 1 帧");
            Eq(new GridCoord(0, 1), p.CurrentFrame, "第 1 帧坐标");
            p.Advance(110); // 第 1 帧时长 110，进入第 2 帧
            Eq(2, p.CurrentFrameIndex, "再 110ms 应进入第 2 帧");
        });

        Run("循环动画大 deltaMs 正确取模不卡死", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            p.Advance(1_100_000 + 390); // 1000 个整周期 + 390ms
            Eq(2, p.CurrentFrameIndex, "整周期取模后 390ms 应落在第 2 帧");
            Eq(new GridCoord(0, 2), p.CurrentFrame, "第 2 帧坐标");

            var p2 = new SpriteTimelinePlayer(manifest);
            p2.Advance(550_000_000); // 50 万个整周期
            Eq(0, p2.CurrentFrameIndex, "整周期数应回到第 0 帧");
        });

        Run("循环动画跨末帧回绕到首帧", () =>
        {
            var p = new SpriteTimelinePlayer(manifest);
            p.Advance(1099); // Idle 周期 1100，落在末帧
            Eq(5, p.CurrentFrameIndex, "1099ms 应在末帧（下标 5）");
            p.Advance(1); // 达到整周期，回绕
            Eq(0, p.CurrentFrameIndex, "回绕后应回到第 0 帧");
        });

        Run("分步推进与整段推进结果一致", () =>
        {
            var a = new SpriteTimelinePlayer(manifest);
            a.Advance(550);
            a.Advance(550);
            var b = new SpriteTimelinePlayer(manifest);
            b.Advance(1100);
            Eq(b.CurrentFrameIndex, a.CurrentFrameIndex, "分步与整段帧下标应一致");
            Eq(b.CurrentFrame, a.CurrentFrame, "分步与整段帧坐标应一致");
        });

        Run("一次性动作播完自动回 Idle 并触发事件", () =>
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
            True(!p.IsPlayingOneShot, "切回 Idle 后不再是一次性");
            Eq(0, p.CurrentFrameIndex, "Idle 帧下标归零");
            Eq(new GridCoord(0, 0), p.CurrentFrame, "Idle 首帧坐标");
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
            p.Advance(280); // Idle 进入第 1 帧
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
            p.Advance(280); // 进入第 1 帧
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
}
