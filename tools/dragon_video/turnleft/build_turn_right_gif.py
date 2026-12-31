# -*- coding: utf-8 -*-
"""右转收势（镜像版）预览：右走循环语境 + turn-right-v1 全部 128 格，每格 20ms（2.56s）。"""
from pathlib import Path
from PIL import Image

TURN = Path(__file__).resolve().parent
ROOT = TURN.parents[2] / 'characters/gpt-dragon'
CELL = (384, 416)
COLS = 16
TH = (192, 208)
RIGHT = ROOT / 'animations' / 'turn-right-v1.png'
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
    for idx in [32, 36, 40, 44, 48, 52, 56, 60, 32]:
        frames.append(daily(load_cell(WALK, idx)))
        durs.append(80)
    for idx in range(128):
        frames.append(daily(load_cell(RIGHT, idx)))
        durs.append(FRAME_MS)
    out = '动作001-右转收势-镜像版-匀速20ms.gif'
    frames[0].save(TURN / out, save_all=True, append_images=frames[1:],
                   duration=durs, loop=0)
    print('saved', out, 'frames', len(frames), 'total', sum(durs), 'ms')


if __name__ == '__main__':
    main()
