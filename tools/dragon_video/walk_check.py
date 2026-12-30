#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""walk-v1.png 质检(只读, 不改原图)。用法: python walk_check.py walk-v1.png
16列x8行, 每格384x416透明RGBA; 格0起右向, 格64起左向; 各32帧站立转身+32帧步态循环, 每16帧一步。
格0/64为同一正面待机图, 必须原样相等(非镜像)。丢图/尺寸错/触边/正面不等/空格 → 退出码非零。"""
import json
import sys
import numpy as np
from PIL import Image

CW, CH, COLS, ROWS = 384, 416, 16, 8
EDGE_AT, SOLID = 16, 128        # 触边alpha阈值(敏感); 脚部/空格实体阈值
BAND, GAP, FW = 7, 8, (25, 40)  # 鞋底向上7行带; 分组大间隙阈值(经验); 完整足组宽度px

def premul(c):
    """预乘alpha, 消除透明区RGB噪声对差分的干扰。"""
    f = c.astype(np.float32)
    f[..., :3] *= f[..., 3:4] / 255.0
    return f

def pdiff(a, b):
    """两帧预乘RGBA平均绝对差(0~255)。"""
    return float(np.abs(premul(a) - premul(b)).mean())

def foot(c):
    """返回(脚底y, 支撑足组中心x): 底部向上BAND行alpha>=SOLID列投影,
    大间隙分组, 取宽FW内最右完整组(统一右行后落地支撑脚在右); 无有效组x=None。"""
    m = c[..., 3] >= SOLID
    ys = np.flatnonzero(m.any(axis=1))
    if ys.size == 0:
        return None, None
    y = int(ys[-1])
    cols = np.flatnonzero(m[max(0, y - BAND + 1):y + 1].any(axis=0))
    groups = np.split(cols, np.flatnonzero(np.diff(cols) >= GAP) + 1)
    cand = [g for g in groups if FW[0] <= g[-1] - g[0] + 1 <= FW[1]]
    cx = float((cand[-1][0] + cand[-1][-1]) / 2) if cand else None
    return y, cx

def adj_diffs(cells, lo, hi):
    return [pdiff(cells[i], cells[i + 1]) for i in range(lo, hi - 1)]

def check_dir(cells, off, right):
    turn = adj_diffs(cells, off, off + 32)          # 转身段31个相邻对
    cyc = adj_diffs(cells, off + 32, off + 64)      # 循环段31个相邻对
    seam = pdiff(cells[off + 63], cells[off + 32])  # 循环首尾预乘差
    ti, ci = int(np.argmax(turn)), int(np.argmax(cyc))
    cm = float(np.mean(cyc))
    cc = [cells[off + 32 + i] for i in range(32)]
    if not right:
        cc = [c[:, ::-1] for c in cc]  # 左向镜像, 统一按右行处理
    feet = [foot(c) for c in cc]
    ys = [y for y, _ in feet if y is not None]
    # 接触段窗口: 局部格38-47/54-63(循环内索引6-15/22-31)。支撑足中心逐帧
    # 后移斜率取中位数, 两窗均值×32估完整周期 —— 接触段速度估计, 非全程累计。
    wins, meds, ns = {}, [], []
    for lo, hi in ((6, 15), (22, 31)):
        pts = [(i, feet[i][1]) for i in range(lo, hi + 1) if feet[i][1] is not None]
        slopes = [(pts[j][1] - pts[j + 1][1]) / (pts[j + 1][0] - pts[j][0])
                  for j in range(len(pts) - 1)]
        med = float(np.median(slopes)) if slopes else None
        wins[f"{lo + 32}-{hi + 32}"] = {"samples": len(pts), "slope_med": round(med, 3) if med is not None else None}
        ns.append(len(pts))
        if med is not None and len(pts) >= 3:
            meds.append(med)
    if meds:
        v = float(np.mean(meds))
        stride = {"pixels_per_cycle": round(v * 32, 1), "per_frame_back": round(v, 3), "windows": wins,
                  "uncertain": bool(v <= 0 or len(meds) < 2 or min(ns) < 4),
                  "note": "接触段速度估计: 支撑足每帧后移中位数×32; 样本少/单窗/非后移则不确定"}
    else:
        stride = {"pixels_per_cycle": None, "windows": wins, "uncertain": True, "note": "接触段有效样本不足, 无法估计"}
    return {
        "turn_max_adj": {"diff": round(turn[ti], 3), "frames": [off + ti, off + ti + 1]},
        "turn_to_cycle": {"c0_vs31": round(pdiff(cells[off + 31], cells[off + 32]), 3),
                          "c16_vs31": round(pdiff(cells[off + 31], cells[off + 48]), 3)},
        "cycle_adj": {"mean": round(cm, 3), "max": round(cyc[ci], 3),
                      "max_frames": [off + 32 + ci, off + 33 + ci]},
        "loop_seam": {"diff": round(seam, 3), "ok": seam <= max(1.0, 2 * cm)},  # 经验阈值
        "foot_bottom_y": {"min": min(ys), "max": max(ys), "range": max(ys) - min(ys)} if ys else None,
        "stride": stride,
    }

def main():
    sys.stdout.reconfigure(encoding="utf-8")
    if len(sys.argv) != 2:
        print(json.dumps({"error": "用法: python walk_check.py walk-v1.png"}, ensure_ascii=False))
        sys.exit(2)
    try:
        img = Image.open(sys.argv[1]).convert("RGBA")  # 只读加载
    except OSError as e:
        print(json.dumps({"error": f"丢图/无法读取: {e}"}, ensure_ascii=False))
        sys.exit(1)
    w, h = img.size
    exp = [COLS * CW, ROWS * CH]
    out = {"file": sys.argv[1], "size": {"actual": [w, h], "expected": exp, "ok": [w, h] == exp}}
    if not out["size"]["ok"]:
        out["error"] = "尺寸错, 无法按16x8网格切分"
        print(json.dumps(out, ensure_ascii=False))
        sys.exit(1)
    a = np.asarray(img)
    cells = a.reshape(ROWS, CH, COLS, CW, 4).transpose(0, 2, 1, 3, 4).reshape(128, CH, CW, 4)
    fail = []
    empty = [int(i) for i in range(128) if not (cells[i, ..., 3] >= SOLID).any()]
    out["empty_cells"] = empty
    if empty:
        fail.append("空格")
    s = cells[..., 3] >= EDGE_AT
    clip = [int(i) for i in range(128)
            if s[i, 0].any() or s[i, -1].any() or s[i, :, 0].any() or s[i, :, -1].any()]
    out["edge_clip"] = {"count": len(clip), "cells": clip[:32]}
    if clip:
        fail.append("触边")
    eq = bool(np.array_equal(cells[0], cells[64]))  # 正面待机必须原样相等, 不做镜像
    out["front_idle_equal"] = {"equal": eq, "mean_premul_diff": 0.0 if eq else round(pdiff(cells[0], cells[64]), 3)}
    if not eq:
        fail.append("正面不等")
    out["right"] = check_dir(cells, 0, True)
    out["left"] = check_dir(cells, 64, False)
    out["fail"], out["pass"] = fail, not fail
    print(json.dumps(out, ensure_ascii=False, indent=1))
    sys.exit(1 if fail else 0)

if __name__ == "__main__":
    main()
