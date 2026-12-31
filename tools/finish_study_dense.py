#!/usr/bin/env python3
"""把 tools/render_study_dense.mjs 产出的 768×832 原始帧缩放并拼成 384×416 图集。
用法：python tools/finish_study_dense.py   （先运行 node tools/render_study_dense.mjs）"""
from pathlib import Path
from PIL import Image

WORK = Path("tools/study-work")
OUT = Path("characters/gpt-dragon/animations")
FW, FH, W, H, COLS = 768, 832, 384, 416, 8
FS = FW * FH * 4

for name in ("reading-v2", "coding-v2"):
    raw = (WORK / f"{name}.tiles").read_bytes()
    n = len(raw) // FS
    rows = n // COLS
    sheet = Image.new("RGBA", (COLS * W, rows * H), (0, 0, 0, 0))
    for i in range(n):
        frame = Image.frombytes("RGBA", (FW, FH), raw[i * FS:(i + 1) * FS]).resize((W, H), Image.LANCZOS)
        sheet.paste(frame, ((i % COLS) * W, (i // COLS) * H))
    dst = OUT / f"{name}.png"
    sheet.save(dst, compress_level=6)
    print(name, n, "帧 ->", dst)
