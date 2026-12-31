# -*- coding: utf-8 -*-
"""左转收势「匀速 20ms」预览：左走循环语境 + turn-left-v1 全部 128 格，每格 20ms。

与 AnimaDesk.Core/AutonomousPetBrain.cs 的 TurnLeftReturnFrameMs = 20 一致：
128 格 × 20ms = 2560ms（与另一 AI 的 20ms 档同速，未做任何分档/压缩）。
前 9 帧（左走循环 96..124，每 4 格取 1，80ms）与另外四档匀速预览保持一致，方便对比。
"""
from pathlib import Path
from PIL import Image

TURN = Path(__file__).resolve().parent
ROOT = TURN.parents[2] / 'characters/gpt-dragon'
CELL = (384, 416)
COLS = 16
TH = (192, 208)
NEW = ROOT / 'animations' / 'turn-left-v1.png'
WALK = ROOT / 'animations' / 'walk-v1.png'
FRAME_MS = 20


def load_cell(path, index):
    im = Image.open(path).convert('RGBA')
    box = ((index % COLS) * CELL[0], (index // COLS) * CELL[1],
           (index % COLS + 1) * CELL[0], (index // COLS + 1) * CELL[1])
    return im.crop(box)


def daily(im):
    bg = Image.new('RGBA', TH, (246, 246, 252, 255))
    bg.alpha_composite(im.resize(TH, Image.Resampling.LANCZOS))
    return bg.convert('RGB')


def main():
    frames, durs = [], []
    for idx in [96, 100, 104, 108, 112, 116, 120, 124, 96]:
        frames.append(daily(load_cell(WALK, idx)))
        durs.append(80)
    for idx in range(128):
        frames.append(daily(load_cell(NEW, idx)))
        durs.append(FRAME_MS)
    out = '动作001-左转收势-匀速20ms-约2.6s.gif'
    frames[0].save(TURN / out, save_all=True, append_images=frames[1:],
                   duration=durs, loop=0)
    print('saved', out, 'frames', len(frames), 'total', sum(durs), 'ms',
          '| 实机 128×20 =', 128 * FRAME_MS, 'ms')


if __name__ == '__main__':
    main()
