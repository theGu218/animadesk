#!/usr/bin/env python3
"""只读审计：给图集动作逐条量「丝滑度」——实际帧率、长保持帧占比、相邻帧跳变。
需要 Pillow + NumPy：
    python tools/smoothness_audit.py
"""
import json
from pathlib import Path

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
CHAR = ROOT / "characters" / "gpt-dragon"
M = json.loads((CHAR / "character.json").read_text(encoding="utf-8"))
W, H = M["cellWidth"], M["cellHeight"]
_cache = {}


def sheet(rel):
    if rel not in _cache:
        _cache[rel] = Image.open(CHAR / rel).convert("RGBA")
    return _cache[rel]


def frames_of(name):
    spec = M["animations"][name]
    rel = spec.get("sheet") or M["spritesheet"]
    img, out = sheet(rel), []
    for f in spec["frames"]:
        out.append(np.asarray(img.crop((f["column"] * W, f["row"] * H,
                                        f["column"] * W + W, f["row"] * H + H)), dtype=np.int16))
    # 起飞帧与着陆帧也纳入观感（Fly 的相位从 takeoff 进入，Land 有 landingFrames 映射）
    return out


def audit(name):
    spec = M["animations"][name]
    fr = frames_of(name)
    d = [f["durationMs"] for f in spec["frames"]]
    n = len(d)
    total = sum(d)
    diffs = [float(np.abs(fr[i + 1] - fr[i]).mean()) for i in range(n - 1)]
    long_share = sum(x for x in d if x >= 100) / total
    # 顿挫步：一帧停留≥100ms 且紧邻的跳变肉眼可见（均值差≥1.0 或最大差≥8）
    stutters = sum(1 for x, df in zip(d[:-1], diffs) if x >= 100 and df >= 1.0)
    return dict(name=name, n=n, total=total, fps=1000.0 * n / total, mean_ms=total / n,
                max_ms=max(d), long_share=long_share, dmean=float(np.mean(diffs)) if diffs else 0,
                dmax=float(np.max(diffs)) if diffs else 0,
                stutter_rate=stutters / (total / 1000.0), loop=bool(spec.get("loop")))


def main():
    rows = [audit(k) for k in M["animations"]]
    rows.sort(key=lambda r: -r["fps"])
    print(f"{'动作':<11}{'帧数':>4}{'总ms':>7}{'实际fps':>8}{'均帧ms':>7}{'最长ms':>7}"
          f"{'长停占比':>8}{'均跳变':>7}{'最大跳变':>8}{'顿挫步/秒':>9}  判定")
    print("-" * 100)
    for r in rows:
        if r["fps"] >= 22:
            verdict = "丝滑"
        elif r["fps"] >= 17 and r["dmean"] <= 3:
            verdict = "尚可"
        elif r["long_share"] >= .25 or r["dmean"] >= 3:
            verdict = "僵硬"
        else:
            verdict = "尚可"
        if r["long_share"] >= .15 and r["fps"] < 20:
            verdict = "僵硬"
        print(f"{r['name']:<11}{r['n']:>4}{r['total']:>7.0f}{r['fps']:>8.1f}{r['mean_ms']:>7.0f}"
              f"{r['max_ms']:>7.0f}{r['long_share']*100:>7.0f}%{r['dmean']:>7.2f}{r['dmax']:>8.1f}"
              f"{r['stutter_rate']:>9.1f}  {verdict}")


if __name__ == "__main__":
    main()
