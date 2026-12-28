"""
只读读取第五版小白龙（GPT小姐）原厂未压缩高清母版（decoded/*.png），
沿用原连通域切帧与脚底基准对齐算法，按 2x 精度（单格 384x416，整图 3072x4576）
无损重建超清精灵图，解决高分屏（150% DPI）下 192x208 小图被拉大变糊的问题。
"""
from __future__ import annotations

import json
import sys
from pathlib import Path
from PIL import Image

CODEX_SCRIPTS = Path(r"C:/Users/顾c/.codex/plugins/cache/openai-curated-remote/work-pets/0.1.10/skills/create-pet/scripts")
SRC_WORK_DIR = Path(r"c:/Users/顾c/Documents/Codex/2026-12-28/pets-plugin-work-pets-openai-curated-2/work/Pets/GPT/fifth")
OUT_SHEET = Path(r"d:/Antigravity/animadesk-wpf/characters/gpt-dragon/spritesheet.png")
OLD_SHEET = Path(r"c:/Users/顾c/Documents/Codex/2026-12-28/pets-plugin-work-pets-openai-curated-2/outputs/GPT-spritesheet.png")
COMPARE_OUT = Path(r"C:/Users/顾c/.gemini/antigravity/brain/0ecb2ffd-075f-483f-a5e3-2dbda9d4df2a/scratch/hd_compare.png")

sys.path.insert(0, str(CODEX_SCRIPTS))
from extract_strip_frames import (  # type: ignore
    component_bounds,
    component_frame_groups,
    component_group_image,
    load_native_alpha_image,
)

SCALE_MULT = 2
CELL_W = 192 * SCALE_MULT   # 384
CELL_H = 208 * SCALE_MULT   # 416
COLS = 8
ROWS = 11
BASELINE = 201 * SCALE_MULT # 402
TOP_MARGIN = 4 * SCALE_MULT # 8
MAX_W = 182 * SCALE_MULT    # 364


def main() -> None:
    manifest = json.loads((SRC_WORK_DIR / "frames" / "frames-manifest.json").read_text(encoding="utf-8"))
    decoded_dir = SRC_WORK_DIR / "decoded"

    # 1. 读入前 9 行动作高清条带，按原 fit.py 同款公式以 2x 尺寸求统一身高基准
    row_data: dict[str, tuple[Image.Image, list, list]] = {}
    target_h = 190.0 * SCALE_MULT
    row_order = [
        ("idle", 0),
        ("running-right", 1),
        ("running-left", 2),
        ("waving", 3),
        ("jumping", 4),
        ("failed", 5),
        ("waiting", 6),
        ("running", 7),
        ("review", 8),
    ]
    manifest_counts = {r["state"]: len(r["frames"]) for r in manifest["rows"]}

    for state, _row_idx in row_order:
        img = load_native_alpha_image(decoded_dir / f"{state}.png")
        groups = component_frame_groups(img, manifest_counts[state])
        boxes = [component_bounds(g) for g in groups]
        h = max(b[3] - b[1] for b in boxes)
        w = max(b[2] - b[0] for b in boxes)
        envelope = max(b[3] for b in boxes) - min(b[1] for b in boxes)
        target_h = min(target_h, (195.0 * SCALE_MULT) * h / envelope, MAX_W * h / w)
        row_data[state] = (img, groups, boxes)

    print(f"2x 统一角色显示高度 target_h = {target_h:.2f}px (单格 {CELL_W}x{CELL_H})")
    atlas = Image.new("RGBA", (COLS * CELL_W, ROWS * CELL_H), (0, 0, 0, 0))

    # 2. 粘贴 0..8 行高清动作帧
    for state, row_idx in row_order:
        img, groups, boxes = row_data[state]
        h = max(b[3] - b[1] for b in boxes)
        bottom = max(b[3] for b in boxes)
        scale = target_h / h
        for col_idx, (g, b) in enumerate(zip(groups, boxes)):
            sprite = component_group_image(img, g, padding=0)
            rw = round(sprite.width * scale)
            rh = round(sprite.height * scale)
            y = BASELINE - rh - round((bottom - b[3]) * scale)
            x = (CELL_W - rw) // 2
            assert y >= TOP_MARGIN and rw <= CELL_W, f"{state}[{col_idx}] 越界: x={x}, y={y}, rw={rw}, rh={rh}"
            resized = sprite.resize((rw, rh), Image.Resampling.LANCZOS)
            atlas.paste(resized, (col_idx * CELL_W + x, row_idx * CELL_H + y), resized)
        print(f"Row {row_idx:02d} ({state:13s}): {len(boxes)} 帧, scale={scale:.3f}")

    # 3. 粘贴中性正面静止帧 (0, 6) —— 直接来自 1205x1305 原厂母版 base.png！
    base_img = load_native_alpha_image(decoded_dir / "base.png")
    base_groups = component_frame_groups(base_img, 1)
    base_sprite = component_group_image(base_img, base_groups[0], padding=0)
    base_scale = min(target_h / base_sprite.height, MAX_W / base_sprite.width)
    bw, bh = round(base_sprite.width * base_scale), round(base_sprite.height * base_scale)
    bx = (CELL_W - bw) // 2
    by = BASELINE - bh
    base_resized = base_sprite.resize((bw, bh), Image.Resampling.LANCZOS)
    atlas.paste(base_resized, (6 * CELL_W + bx, 0 * CELL_H + by), base_resized)
    print(f"Row 00 col 06 (neutral base): 1 帧 (源自 {base_sprite.width}x{base_sprite.height}), scale={base_scale:.3f}")

    # 4. 粘贴 Row 9 & Row 10 高清 16 方向注视帧
    for row_idx, fname in [(9, "look-row-9.png"), (10, "look-row-10.png")]:
        img = load_native_alpha_image(decoded_dir / fname)
        groups = component_frame_groups(img, 8)
        boxes = [component_bounds(g) for g in groups]
        h = max(b[3] - b[1] for b in boxes)
        w = max(b[2] - b[0] for b in boxes)
        scale = min(target_h / h, MAX_W / w)
        bottom = max(b[3] for b in boxes)
        for col_idx, (g, b) in enumerate(zip(groups, boxes)):
            sprite = component_group_image(img, g, padding=0)
            rw, rh = round(sprite.width * scale), round(sprite.height * scale)
            x = (CELL_W - rw) // 2
            y = BASELINE - rh - round((bottom - b[3]) * scale)
            y = max(TOP_MARGIN, y)
            resized = sprite.resize((rw, rh), Image.Resampling.LANCZOS)
            atlas.paste(resized, (col_idx * CELL_W + x, row_idx * CELL_H + y), resized)
        print(f"Row {row_idx:02d} ({fname:13s}): 8 帧, scale={scale:.3f}")

    OUT_SHEET.parent.mkdir(parents=True, exist_ok=True)
    atlas.save(OUT_SHEET, optimize=True)
    print(f"已输出 2x 真·原画高清图集: {OUT_SHEET} ({atlas.width}x{atlas.height}, {OUT_SHEET.stat().st_size / 1024:.1f} KB)")

    # 5. 生成新旧对比图（左：旧 192x208 拉大到 384x416；右：新原厂高清 384x416）供肉眼复核
    old_im = Image.open(OLD_SHEET).convert("RGBA")
    old_cell = old_im.crop((0, 0, 192, 208)).resize((CELL_W, CELL_H), Image.Resampling.BICUBIC)
    new_cell = atlas.crop((0, 0, CELL_W, CELL_H))
    old_neutral = old_im.crop((6 * 192, 0, 7 * 192, 208)).resize((CELL_W, CELL_H), Image.Resampling.BICUBIC)
    new_neutral = atlas.crop((6 * CELL_W, 0, 7 * CELL_W, CELL_H))

    cmp = Image.new("RGBA", (CELL_W * 2 + 24, CELL_H * 2 + 24), (36, 34, 48, 255))
    cmp.paste(old_cell, (8, 8), old_cell)
    cmp.paste(new_cell, (CELL_W + 16, 8), new_cell)
    cmp.paste(old_neutral, (8, CELL_H + 16), old_neutral)
    cmp.paste(new_neutral, (CELL_W + 16, CELL_H + 16), new_neutral)
    COMPARE_OUT.parent.mkdir(parents=True, exist_ok=True)
    cmp.save(COMPARE_OUT)
    print(f"已生成清晰度对比图: {COMPARE_OUT}")


if __name__ == "__main__":
    main()
