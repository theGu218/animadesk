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
        RunBlinkTests();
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
            Eq(384, manifest.CellWidth, "CellWidth（高清素材像素）");
            Eq(416, manifest.CellHeight, "CellHeight（高清素材像素）");
            Eq(192, manifest.DisplayWidth, "DisplayWidth（逻辑基准宽）");
            Eq(208, manifest.DisplayHeight, "DisplayHeight（逻辑基准高）");
            Eq(new GridCoord(0, 6), manifest.NeutralFrame.ToCoord(), "NeutralFrame");
            Eq(12, manifest.Animations.Count, "动画数量");
            Eq(13, manifest.LookDirections.Count, "注视方向数量");
            True(manifest.Animations[PetActionState.Idle].Loop, "Idle 应为循环动画");
            Eq(3, manifest.Animations[PetActionState.Idle].Frames.Count, "Idle 帧数（纯睁眼呼吸微动）");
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
