#!/usr/bin/env python3
"""只读检查：对代码里「直接硬切」的动作切换点，比较前一动作末帧与后一动作首帧的
轮廓重合度、像素差、重心/底边偏移，用来定位哪些切换需要素材过渡帧。

需要 Pillow 与 NumPy。用法（用带 Pillow 的解释器）：
    python tools/transition_audit.py [--top 12]
"""
import argparse
import json
from pathlib import Path

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
CHAR = ROOT / "characters" / "gpt-dragon"
MANIFEST = json.loads((CHAR / "character.json").read_text(encoding="utf-8"))
W, H = MANIFEST["cellWidth"], MANIFEST["cellHeight"]

_sheets = {}


def sheet_image(rel):
    if rel not in _sheets:
        _sheets[rel] = Image.open(CHAR / rel).convert("RGBA")
    return _sheets[rel]


def cell(sheet, row, col):
    img = sheet_image(sheet)
    return np.asarray(img.crop((col * W, row * H, col * W + W, row * H + H)), dtype=np.int16)


def anim_frame(state, index, takeoff=False):
    """清单动画的某一格 → (sheet 相对路径, rgba ndarray)。index 支持 -1；takeoff 取起飞帧列表。"""
    spec = MANIFEST["animations"][state]
    fr = (spec.get("takeoffFrames") or spec["frames"])[index] if takeoff else spec["frames"][index]
    return spec.get("sheet") or MANIFEST["spritesheet"], cell(spec.get("sheet") or MANIFEST["spritesheet"], fr["row"], fr["column"])


def walk_frame(index):
    return "animations/walk-v1.png", cell("animations/walk-v1.png", index // 16, index % 16)


def metrics(a, b):
    ma, mb = a[..., 3] >= 128, b[..., 3] >= 128
    inter, union = (ma & mb).sum(), (ma | mb).sum()
    iou = inter / union if union else 1.0
    diff = np.abs(a - b).mean()
    ys, xs = np.nonzero(ma)
    yb, xb = np.nonzero(mb)
    cx, cy = xs.mean(), ys.mean()
    cxb, cyb = xb.mean(), yb.mean()
    return {
        "iou": float(iou),
        "diff": float(diff),
        "dx": float(cxb - cx),
        "dy": float(cyb - cy),
        "dbottom": float(yb.max() - ys.max()),
    }


def build_pairs():
    pairs = []
    idle = lambda: anim_frame("Idle", 0)

    def cut(label, a, b):
        pairs.append((label, a, b))

    cut("Idle[0] → Yawn[0]", idle(), anim_frame("Yawn", 0))
    cut("Yawn[末] → CurlUp[0]", anim_frame("Yawn", -1), anim_frame("CurlUp", 0))
    cut("CurlUp[末] → Sleep[0]", anim_frame("CurlUp", -1), anim_frame("Sleep", 0))
    cut("Sleep[0] → Wake[0]", anim_frame("Sleep", 0), anim_frame("Wake", 0))
    cut("Wake[末] → Wave[0]", anim_frame("Wake", -1), anim_frame("Wave", 0))
    cut("Idle[0] → ReadBook[0]", idle(), anim_frame("ReadBook", 0))
    cut("ReadBook[末] → Idle[0]", anim_frame("ReadBook", -1), idle())
    cut("Idle[0] → Coding[0]", idle(), anim_frame("Coding", 0))
    cut("Coding[末] → Idle[0]", anim_frame("Coding", -1), idle())
    cut("Idle[0] → CurlUp[0]（无哈欠直接入睡）", idle(), anim_frame("CurlUp", 0))
    cut("Idle[0] → Fly·起飞首帧", idle(), anim_frame("Fly", 0, takeoff=True))
    cut("Land[末] → Idle[0]", anim_frame("Land", -1), idle())
    cut("Idle[0] → 散步右·转身首格", idle(), walk_frame(0))
    cut("Idle[0] → 散步左·转身首格", idle(), walk_frame(64))
    cut("散步·回正末格 → Idle[0]", walk_frame(0), idle())
    for state, zh in [("Wave", "挥手"), ("Think", "思考"), ("Review", "审视"),
                      ("WaitConfirm", "等待"), ("Jump", "跳"), ("Notify", "提示")]:
        cut(f"Idle[0] → {zh}[0]", idle(), anim_frame(state, 0))
        cut(f"{zh}[末] → Idle[0]", anim_frame(state, -1), idle())
    return pairs


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--top", type=int, default=0, help="只显示最差的 N 对（默认全部）")
    ap.add_argument("--sheet-out", default=None, help="把最差若干对拼成对照图输出到该路径")
    args = ap.parse_args()

    rows = []
    for label, (_, a), (_, b) in build_pairs():
        m = metrics(a, b)
        rows.append((label, a, b, m))
    rows.sort(key=lambda r: r[3]["iou"])
    shown = rows[: args.top] if args.top else rows

    print(f"{'切换点':<36}{'轮廓IoU':>8}{'像素均差':>9}{'重心dx':>8}{'重心dy':>8}{'底边差':>7}  判定")
    print("-" * 96)
    for label, _, _, m in shown:
        verdict = "配准" if (m["iou"] >= 0.9 and abs(m["dy"]) <= 2 and abs(m["dbottom"]) <= 2) else (
            "轻微偏差" if m["iou"] >= 0.8 else "明显不配准")
        print(f"{label:<36}{m['iou']*100:>7.1f}%{m['diff']:>9.1f}{m['dx']:>+8.1f}{m['dy']:>+8.1f}{m['dbottom']:>+7.1f}  {verdict}")

    if args.sheet_out:
        k = min(len(rows), 8)
        out = Image.new("RGBA", (W * 4, H * ((k + 1) // 2)), (235, 235, 240, 255))
        for i, (label, a, b, _) in enumerate(rows[:k]):
            col, row = (i % 2) * 2, i // 2
            for j, arr in enumerate((a, b)):
                im = Image.fromarray(arr.astype(np.uint8), "RGBA")
                out.paste(im, ((col + j) * W, row * H), im)
        out.save(args.sheet_out)
        print(f"\n最差 {k} 对首末帧对照图（每对左=前末帧、右=后首帧；从左到右、从上到下）已写入 {args.sheet_out}")


if __name__ == "__main__":
    main()
