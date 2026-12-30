"""将两段 720p、24fps 绿幕素材的 Blender 输出打包成可选的桌宠图集。

先运行 decode.py，分别输出到 <batch>/stretch/raw 和 <batch>/walk/raw。
帧号从 1 开始。沿用主图集坐标，站姿鞋底 y=401，动作中不按外接框居中。
"""
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import argparse

import numpy as np
from PIL import Image
from flight_pose import X, Y, pixels, register, rgba, sample, smooth
from matte import key

ROOT = Path(__file__).resolve().parents[2] / 'characters/gpt-dragon'
CELL = (384, 416)


def convert(path):
    with Image.open(path) as im:
        if im.size != (1280, 720) or im.mode != 'RGB':
            raise ValueError(f'源图规格错误 {path}')
        cut = key(im.crop((292, 0, 988, 720)))
    out = Image.new('RGBA', CELL)
    out.paste(cut.resize((384, 396), Image.Resampling.LANCZOS), (0, 27))
    out.save(path.parents[1] / 'rgba' / path.name, compress_level=1)


def extract(directory):
    paths = sorted((directory / 'raw').glob('*.png'))
    if [p.stem for p in paths] != [f'{i:04}' for i in range(1, 241)]:
        raise ValueError('需要从 0001 到 0240 的连续帧')
    (directory / 'rgba').mkdir(exist_ok=True)
    with ThreadPoolExecutor(4) as pool:
        list(pool.map(convert, paths))


def prepare(directory, n, side=0):
    with Image.open(directory / 'rgba' / f'{n:04}.png') as image:
        src = pixels(image)
    # 原片头身偏小。以角尖、眼线、裙腰和鞋底分别标定纵向比例，尾巴外侧留足空间。
    head = smooth((Y - 53) / 144) * (1 - smooth((Y - 244) / 129))
    leg = smooth((Y - 244) / 136)
    spread = 1 + (.105 - .055 * side) * (1 - .40 * leg) * smooth((188 - abs(X - 189)) / 76)
    x = 191.5 + (X - 186 - 5.5 * leg + 10 * side) / spread
    y = Y - (18 - 8 * side) * head
    data = sample(src, x, y)
    alpha = data[:, :, 3:4]
    data[:, :, :3] = np.clip(data[:, :, :3] * 1.07 - alpha * [.091, .097, .061], 0, alpha)
    return rgba(data)


def bridge(first, last, t):
    if t <= 0:
        return first
    if t >= 1:
        return last
    a, b = pixels(first), pixels(last)
    u, v = register(a, b)
    return rgba(sample(a, X - t*u, Y - t*v) * (1-t)
                + sample(b, X + (1-t)*u, Y + (1-t)*v) * t)


def save(images, columns, name):
    if len(images) % columns:
        raise ValueError('图集必须填满')
    sheet = Image.new('RGBA', (384 * columns, 416 * (len(images) // columns)))
    for i, image in enumerate(images):
        x0, y0, x1, y1 = image.getbbox()
        if min(x0, y0, 384 - x1, 416 - y1) <= 0:
            raise ValueError(f'第 {i} 格轮廓越界')
        sheet.paste(image, (i % columns * 384, i // columns * 416))
    sheet.save(ROOT / 'animations' / name, compress_level=3)
    print(name, len(images), sheet.size, flush=True)


def stretch(directory, idle):
    # 去掉长时间静止段，抬臂与收势多留帧，仍沿用 3650 ms 的日常动作节奏。
    marks = [1, 24, 41, 64, 84, 126, 137, 156, 172, 188, 212]
    timing = [0, 7, 17, 32, 42, 54, 60, 75, 84, 91, 99]
    images = []
    for i, n in enumerate(np.interp(np.arange(100), timing, marks).round().astype(int)):
        pose = prepare(directory, n)
        t = float(smooth(min(i, 99-i) / 7))
        images.append(bridge(idle, pose, t))
    save(images, 10, 'stretch-v1.png')


def walk(directory, idle):
    from left_turn import facing
    # 112..143 为左右脚各一步。第 144 帧与 112 帧同相，避免重复停顿。
    turn = [1, 6, 10, 14, 17, 20, 22, *range(24, 43), 46, 50, 55, 61]
    raw = {n: prepare(directory, n, float(smooth((n - 21) / 24)))
           for n in turn + list(range(112, 144))}
    entry = [bridge(idle, raw[n], float(smooth(i / 6))) for i, n in enumerate(turn)]
    # 衔接时脚从并拢逐渐转为支撑，跨循环的瞬间校正高度差。
    loop = [raw[n] for n in range(112, 144)]
    ease = [bridge(entry[-1], loop[0], j/3) for j in range(1, 3)]
    assert len(entry) + len(ease) == len(loop) == 32
    right = entry + ease + loop
    left = [facing(a, n) for a, n in zip(entry, turn)]
    left.extend(a.transpose(Image.Transpose.FLIP_LEFT_RIGHT) for a in ease + loop)
    save(right + left, 16, 'walk-v1.png')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('batch', type=Path)
    parser.add_argument('--clip', choices=('stretch', 'walk', 'both'), default='both')
    parser.add_argument('--cached', action='store_true', help='复用已抠图的透明序列')
    args = parser.parse_args()
    with Image.open(ROOT / 'spritesheet.png') as master:
        idle = master.crop((0, 0, *CELL)).convert('RGBA')
    for name, build in [('stretch', stretch), ('walk', walk)]:
        if args.clip not in ('both', name):
            continue
        directory = args.batch / name
        if not args.cached:
            extract(directory)
        build(directory, idle)
