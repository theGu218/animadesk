# -*- coding: utf-8 -*-
"""镜像 turn-left-v1 生成右向收势图集 turn-right-v1.png（16×8 = 128 格，与左向完全同构）。

难点：镜像把玫瑰发饰、尾巴、呆毛等左右不对称的部件翻到了左边，而待机原画（idle）
这些都在右边 —— 因此不能把镜像帧直接桥接回 idle（试过 2 格 bridge：双脸重影、发饰两边都有）。

做法（与 turn-left 的出口对称）：
  cell 0..103   = mirror(turn-left cell 0..103)
                  （cell 0 == walk-v1 第 31 格逐像素相同：正好接右向步态的停步姿势）
  cell 104..125 = 在「已正面站定」的静止段里，做分区渐进换向：
                  用 left_turn._compose_opaque 把 五官→头→身体→发饰→尾巴 依次
                  从镜像帧（a=mirror(T[i])）换回原向帧（b=T[i]）
  cell 126/127  = 原 turn-left 的 126/127 出口桥接（125 已换回原向，可原样接回 idle）
"""
from pathlib import Path
import sys

import numpy as np
from PIL import Image

TURN = Path(__file__).resolve().parent
ROOT = TURN.parents[2] / 'characters/gpt-dragon'
CELL = (384, 416)
COLS = 16
CX = (CELL[0] - 1) * 0.5

sys.path.insert(0, str(TURN.parent))
from flight_pose import X, Y, pixels, rgba, smooth  # noqa: E402
from left_turn import _compose_opaque  # noqa: E402
from pack_gestures import save  # noqa: E402

MIX_FROM, MIX_TO = 104, 125   # 换向窗口（静止段内，共 22 格）


def _field(t):
    """t∈[0,1] 的分区换向权重场：0=镜像帧，1=原向帧。区域几何沿用 left_turn 的发饰/尾巴/五官分区。"""
    t_face = float(smooth(t / 0.30))
    t_head = float(smooth((t - 0.05) / 0.40))
    t_body = float(smooth((t - 0.15) / 0.50))
    t_orn = float(smooth((t - 0.45) / 0.50))
    t_tail = float(smooth((t - 0.50) / 0.45))

    is_body = smooth((Y - 198.0) / 38.0)

    face_y = smooth((Y - 135.0) / 20.0) * (1.0 - smooth((Y - 198.0) / 22.0))
    face_x = 1.0 - smooth((np.abs(X - CX) - 42.0) / 22.0)
    face_core = face_y * face_x

    orn_y = smooth((Y - 102.0) / 20.0) * (1.0 - smooth((Y - 192.0) / 24.0))
    orn_x = smooth((np.abs(X - CX) - 40.0) / 22.0)
    orn_zone = orn_y * orn_x

    tail_y = smooth((Y - 275.0) / 28.0)
    tail_x = smooth((np.abs(X - CX) - 52.0) / 26.0)
    tail_zone = tail_y * tail_x

    w_head = t_head * (1.0 - face_core) + t_face * face_core
    w_head = w_head * (1.0 - orn_zone) + t_orn * orn_zone
    w_body = t_body * (1.0 - tail_zone) + t_tail * tail_zone
    w = w_head * (1.0 - is_body) + w_body * is_body
    return np.clip(w, 0.0, 1.0).astype(np.float32)


def main():
    turn = Image.open(ROOT / 'animations' / 'turn-left-v1.png').convert('RGBA')
    cells = []
    for i in range(128):
        r, c = divmod(i, COLS)
        cells.append(turn.crop((c * CELL[0], r * CELL[1], c * CELL[0] + CELL[0], r * CELL[1] + CELL[1])))
    mirror = lambda im: im.transpose(Image.Transpose.FLIP_LEFT_RIGHT)

    out = [mirror(cells[i]) for i in range(MIX_FROM)]
    for i in range(MIX_FROM, MIX_TO + 1):
        t = (i - MIX_FROM) / (MIX_TO - MIX_FROM)
        out.append(rgba(_compose_opaque(pixels(mirror(cells[i])), pixels(cells[i]), _field(t))))
    out += [cells[126], cells[127]]
    assert len(out) == 128
    save(out, COLS, 'turn-right-v1.png')


if __name__ == '__main__':
    main()
