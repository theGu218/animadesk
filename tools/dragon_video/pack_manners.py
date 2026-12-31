"""把两段绿幕视频（n79 托腮思考 / bea 侧身张望）打包成可选桌宠图集。

前置：in/<tag>/raw 下已有 decode.py 导出的 240 张 1280x720 PNG；
且已用 pack_gestures.extract 生成 in/<tag>/rgba 下 384x416 透明帧（extract 内部 crop 292..988、缩到 384x396、下移 27）。
两段视频的人物身高、鞋底与眼位贴近原画（347 vs 346px、y=400），但轮廓偏瘦约一成，
用 prepare() 做一次横向非均匀撑开；首尾各 5 帧用 bridge 把原画站姿与视频站姿融接
（羽化期间源帧固定为站姿帧，动作从融接完成后才开始）。
"""
from pathlib import Path

import numpy as np
from PIL import Image

from flight_pose import X, Y, pixels, rgba, sample, smooth
from pack_gestures import bridge, save

ROOT = Path(__file__).resolve().parents[2] / 'characters/gpt-dragon'
HERE = Path(__file__).resolve().parent / 'in'


def load_idle():
    with Image.open(ROOT / 'spritesheet.png') as master:
        return master.crop((0, 0, 384, 416)).convert('RGBA')


def pose(directory, n):
    with Image.open(directory / 'rgba' / f'{n:04}.png') as im:
        return im.convert('RGBA').copy()


def prepare(image):
    """按原画体型把视频人物撑回原大小。

    两段视频里的人物身高与鞋底都和原画一致（347 vs 346px、y=400），但整体偏瘦：
    头宽 172 vs 原画 191、裙宽 251 vs 265、轮廓面积小 11%。这里只做横向非均匀撑开
    （头部/肩发区域 +20%，下摆 +11%，腰身基本不动），以 x=191 为中心，纵向不变。
    """
    src = pixels(image)
    head = smooth((185 - Y) / 70)       # y<=115 满，y>=185 零
    skirt = smooth((Y - 250) / 60)      # y>=310 满
    spread = 1 + .20 * head + .11 * skirt
    return rgba(sample(src, 191 + (X - 191) / spread, Y))


def build(directory, idle, marks, timing, count, name, columns=8, feather=5):
    images = []
    for i in range(count):
        t = float(smooth(min(i, count - 1 - i) / feather))
        if i < feather:
            n = marks[0]
        elif i > count - 1 - feather:
            n = marks[-1]
        else:
            n = int(round(np.interp(i, timing, marks)))
        p = prepare(pose(directory, n))
        images.append(bridge(idle, p, t) if t < 1 else p)
    save(images, columns, name)


if __name__ == '__main__':
    idle = load_idle()
    # 托腮思考（n79）：f20 站姿 → f56 双手抬到胸前/下巴 → f94 停留结束（中途闭眼）
    # → f108 闭眼换单手 → f132 放下 → f137 收稳；72 帧 × 42ms ≈ 3.0 秒（动作约 1.9× 提速）。
    build(HERE / 'n79', idle,
          marks=[20, 56, 94, 108, 132, 137], timing=[5, 23, 44, 51, 63, 66],
          count=72, name='think-v2.png')
    # 侧身张望（bea）：f20 站姿 → f112 转到侧面 → f137 侧望结束 → f196 转回站好；
    # 120 帧 × 42ms ≈ 5.0 秒（转身约 1.6×，回正约 1.3×）。
    build(HERE / 'bea', idle,
          marks=[20, 112, 137, 196], timing=[5, 60, 69, 114],
          count=120, name='review-v2.png')
