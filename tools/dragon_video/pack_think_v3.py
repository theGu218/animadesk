"""把用原画首帧图生视频得到的「托腮思考」绿幕素材（in/v3）提取成 384x416 透明帧并打包图集。

前置：decode.py 已把 in/gemini_6d902cb2.mp4 提帧到 in/v3/（240 张 1280x720 PNG，帧号 0001..0240）。
新视频是 image-to-video：模型以原画站姿为首帧重新取景（人物整体放大约 1.15 倍、略偏上、横向比原画窄约 4%），
这里用站姿帧（f1 与 f240）的实测外接框把视频帧重新映回原画 384x416 坐标（横纵非等比，恢复原画比例），
再用 matte.key 抠绿幕（预乘 alpha 双线性采样，避免边缘黑边）。
"""
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import sys

import numpy as np
from PIL import Image
from matte import key
from flight_pose import X, Y, rgba, smooth
from pack_gestures import bridge, save

HERE = Path(__file__).resolve().parent / 'in'
ROOT = Path(__file__).resolve().parents[2] / 'characters/gpt-dragon'
CELL = (384, 416)

# 视频站姿帧（f1/f240）人物外接框与裁剪左边界（视频像素）。
VID_X0, VID_X1 = 414.0, 878.0
VID_Y0, VID_Y1 = 50.0, 680.0
CROP_L = 315
CROP_R = 980
# 原画站姿（cell 0,0）外接框。
IDLE_X0, IDLE_X1 = 57.0, 326.0
IDLE_Y0, IDLE_Y1 = 54.0, 402.0


def sample_any(src, x, y):
    h, w = src.shape[:2]
    valid = (x >= 0) & (x <= w - 1.001) & (y >= 0) & (y <= h - 1.001)
    x = np.clip(x, 0, w - 1.001)
    y = np.clip(y, 0, h - 1.001)
    i, j = x.astype('int32'), y.astype('int32')
    u, v = (x - i)[:, :, None], (y - j)[:, :, None]
    a = src[j, i] * (1 - u) + src[j, i + 1] * u
    b = src[j + 1, i] * (1 - u) + src[j + 1, i + 1] * u
    out = a * (1 - v) + b * v
    out[~valid] = 0
    return out


def convert(job):
    source, target = job
    with Image.open(source) as im:
        cut = key(im.crop((CROP_L, 0, CROP_R, 720)))
    arr = np.asarray(cut.convert('RGBa'), dtype=np.float32)  # 预乘 alpha
    sx = (IDLE_X1 - IDLE_X0) / (VID_X1 - VID_X0)
    sy = (IDLE_Y1 - IDLE_Y0) / (VID_Y1 - VID_Y0)
    xv = VID_X0 + (X - IDLE_X0) / sx - CROP_L
    yv = VID_Y0 + (Y - IDLE_Y0) / sy
    rgba(sample_any(arr, xv, yv)).save(target, compress_level=1)


def extract(directory):
    raw = sorted((directory / 'raw').glob('*.png'))
    if [p.stem for p in raw] != [f'{i:04}' for i in range(240)]:
        raw = sorted((directory).glob('[0-9][0-9][0-9][0-9].png'))
        if [p.stem for p in raw] != [f'{i:04}' for i in range(1, 241)]:
            raise ValueError('需要 0001..0240 连续帧')
    dst = directory / 'rgba'
    dst.mkdir(exist_ok=True)
    with ThreadPoolExecutor(4) as pool:
        list(pool.map(convert, [(p, dst / p.name) for p in raw]))
    print('extracted', len(raw), 'frames to', dst)


def _stats(image):
    a = np.asarray(image, dtype=np.float32)
    m = a[:, :, 3] >= 128
    rgb = a[:, :, :3][m]
    return rgb.mean(0), rgb.std(0)


def match_tone(image, src_mean, src_std, dst_mean, dst_std, strength=.85):
    """把视频帧的亮度和对比度往原画站姿靠（视频整体偏亮约 5、对比度低约 10%）。"""
    a = np.asarray(image, dtype=np.float32).copy()
    scale = dst_std / src_std
    scale = 1 + (scale - 1) * strength
    shift = dst_mean - src_mean * scale
    a[:, :, :3] = np.clip(a[:, :, :3] * scale + shift, 0, 255)
    return Image.fromarray(np.clip(a + .5, 0, 255).astype(np.uint8), 'RGBA')


def build(directory, count=104, columns=8, feather=2):
    """托腮思考（v3，image-to-video）：f7 站姿 → 抬手抵下巴、托肘思考（中途慢眨两次）→ f108 收势站好。
    104 帧 × 30ms = 3.12 秒（小于自主 emote 的 3.2 秒安全超时；动作约 1.09× 提速，基本保留原速）。"""
    idle = Image.open(ROOT / 'spritesheet.png').convert('RGBA').crop((0, 0, 384, 416))
    first = Image.open(directory / 'rgba' / '0001.png').convert('RGBA')
    idle_mean, idle_std = _stats(idle)
    src_mean, src_std = _stats(first)

    def frame(n):
        with Image.open(directory / 'rgba' / f'{n:04}.png') as im:
            return match_tone(im.convert('RGBA'), src_mean, src_std, idle_mean, idle_std)

    marks, timing = [7, 108], [5, count - 1 - feather]
    images = []
    for i in range(count):
        t = float(smooth(min(i, count - 1 - i) / feather))
        if i < feather:
            n = marks[0]
        elif i > count - 1 - feather:
            n = marks[-1]
        else:
            n = int(round(np.interp(i, timing, marks)))
        p = frame(n)
        images.append(bridge(idle, p, t) if t < 1 else p)
    save(images, columns, 'think-v3.png')
    # 预览 GIF（白底）
    preview = []
    for im in images:
        bg = Image.new('RGBA', CELL, (246, 246, 252, 255))
        bg.alpha_composite(im)
        preview.append(bg.convert('RGB'))
    preview[0].save(ROOT / '托腮思考-图生视频-预览.gif', save_all=True,
                    append_images=preview[1:], duration=30, loop=0)
    print('preview gif saved', count, 'frames')


if __name__ == '__main__':
    if len(sys.argv) > 1 and sys.argv[1] == 'extract':
        extract(HERE / 'v3')
    elif len(sys.argv) > 1 and sys.argv[1] == 'build':
        build(HERE / 'v3')
