# -*- coding: utf-8 -*-
"""左转收势「我的节奏」预览：左走循环语境 + turn-left-v1 全部 128 格，按格定时、不抽帧。

节奏表与 AnimaDesk.Core/AutonomousPetBrain.cs 的 TurnLeftReturnFrameMs 一致：
  0        => 40ms  停步姿势，先稳一拍（同旧 walk 回正第 31 格）
  1..103   => 20ms  主线：入场桥接 → 停步 → 转身 → 站定（连续帧匀速，同 20ms 档）
  104..125 => 12ms  视频结尾自带的静止段（相邻帧差 < 2），快速滑过不空站
  126..127 => 33ms  出场桥接回原画
实机合计 2430ms（比 20ms 档 2560ms 少 0.13s 空站）。

GIF 帧延迟以 10ms 为单位、浏览器对 <20ms 的帧会做补偿，所以预览里每格时长取
max(20, round10(ms))：40/20/20/30，合计 2630ms（略长于实机，观感一致）。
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


def cell_ms(c):
    if c == 0:
        return 40
    if c <= 103:
        return 20
    if c <= 125:
        return 12
    return 33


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
        ms = cell_ms(idx)
        durs.append(max(20, int(round(ms / 10.0)) * 10))
    out = '动作001-左转收势-我的节奏-约2.4s.gif'
    frames[0].save(TURN / out, save_all=True, append_images=frames[1:],
                   duration=durs, loop=0)
    print('saved', out, 'frames', len(frames), 'total', sum(durs), 'ms',
          '| 实机表合计', sum(cell_ms(i) for i in range(128)), 'ms')


if __name__ == '__main__':
    main()
