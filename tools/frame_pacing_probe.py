#!/usr/bin/env python3
"""只读测量：按当前 SpriteTimelinePlayer 的累加逻辑，估算 60Hz（或指定刷新率）下
每种动作的「每一格实际在屏幕上停留多久」。不改任何项目代码。

用法：python tools/frame_pacing_probe.py [--refresh 60]
"""
import argparse
import json
import statistics
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
MANIFEST = ROOT / "characters" / "gpt-dragon" / "character.json"

# 与 AutonomousPetBrain / SpriteTimelinePlayer 保持一致的常量
WALK_TURN_MS = 600.0          # 32 格原地转身
WALK_STEP_MS = {"活泼": 390.0, "适中": 495.0, "慵懒": 610.0}  # 每步 16 格
WAKE_REVERSE_MS = 20.0        # 96 格倒放被 WakePlaybackBudgetMs 压到 20ms/格


def walk_return_durations():
    """WalkReturnFrameMs：按回放顺序 31→0 列出每格时长。"""
    def ms(frame):
        if frame == 31: return 40
        if frame == 30: return 22
        if 11 <= frame <= 20 or 1 <= frame <= 4: return 25
        if frame == 0: return 33
        return 17
    return [ms(f) for f in range(31, -1, -1)]


def probes(manifest):
    out = {}
    for name, anim in manifest["animations"].items():
        durs = [f["durationMs"] for f in anim["frames"]]
        out[name] = durs
    # 合成序列：散步三段步速 + 转身 + 回正 + 叫醒倒放
    for label, step_ms in WALK_STEP_MS.items():
        out[f"Walk步态·{label}"] = [step_ms / 16.0] * 32
    out["Walk转身(原地)"] = [WALK_TURN_MS / 32.0] * 32
    out["Walk回正(含收步)"] = walk_return_durations()
    out["Wake倒放(跨图集)"] = [WAKE_REVERSE_MS] * 96
    return out


def simulate(durs, period_ms, loop, max_ticks=4000):
    """与 AdvanceFrames 相同的累加语义：每个 tick 推入 delta=period_ms。"""
    shown = []          # 每一 tick 显示的帧下标
    idx, elapsed = 0, 0.0
    cycles = 0
    for _ in range(max_ticks):
        if loop:
            cycle = sum(durs)
            pos = (sum(durs[:idx]) + elapsed + period_ms) % cycle
            acc = 0.0
            for i, d in enumerate(durs):
                if pos < acc + d:
                    idx, elapsed = i, pos - acc
                    break
                acc += d
        else:
            remaining = elapsed + period_ms
            while True:
                d = durs[idx]
                if remaining < d:
                    elapsed = remaining
                    break
                remaining -= d
                if idx >= len(durs) - 1:
                    idx, elapsed = len(durs) - 1, 0.0
                    break
                idx += 1
            if idx == len(durs) - 1 and elapsed == 0.0:
                shown.append(idx)
                break
        shown.append(idx)
        if not loop and len(shown) > max_ticks: break
    # 把 tick 序列折叠成每次「换帧」后的连续停留
    runs = []
    start = 0
    for i in range(1, len(shown) + 1):
        if i == len(shown) or shown[i] != shown[start]:
            runs.append((shown[start], i - start))  # (帧, 停留 tick 数)
            start = i
    return runs


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--refresh", type=float, default=60.0)
    args = ap.parse_args()
    period = 1000.0 / args.refresh
    manifest = json.loads(MANIFEST.read_text(encoding="utf-8"))
    loop_flags = {k: bool(v.get("loop")) for k, v in manifest["animations"].items()}

    print(f"刷新率 {args.refresh:g}Hz，刷新周期 {period:.2f}ms；按当前累加逻辑推算\n")
    header = f"{'动作':<14}{'帧数':>4}{'名义帧时长':>12}{'每帧停留(刷新数)':>16}{'偏差>25%占比':>14}{'单次最长':>10}"
    print(header)
    print("-" * len(header))
    for name, durs in probes(manifest).items():
        loop = loop_flags.get(name, True)
        runs = simulate(durs, period, loop)
        # 按名义时长给每一帧的停留做匹配（循环动画只取完整 1 个周期）
        if loop and name in manifest["animations"]:
            n = len(durs)
            runs = runs[:n]
            nominal = list(durs)
        elif loop:
            n = len(durs)
            runs = runs[:n]
            nominal = list(durs)
        else:
            nominal = list(durs)
            # 非循环：run[i] 对应第 i 帧（最后一帧之后结束），不足时用名义补齐
            runs = runs[:len(nominal)]
        actual = [t * period for _, t in runs]
        deviated = 0
        for a, nom in zip(actual, nominal):
            if nom > 0 and abs(a - nom) / nom > 0.25:
                deviated += 1
        ticks = Counter(t for _, t in runs)
        tick_desc = "/".join(f"{t}×{c}" for t, c in sorted(ticks.items()))
        mean_nom = statistics.fmean(nominal)
        print(f"{name:<14}{len(nominal):>4}{mean_nom:>10.1f}ms{tick_desc:>16}"
              f"{deviated / max(1, len(actual)):>13.0%}{max(ticks) if ticks else 0:>10}")


if __name__ == "__main__":
    main()
