"""把「托腮」两套图生视频绿幕素材打包成 384x416 的 104 格图集。

两套素材都以同一张原画站姿绿幕首帧作首帧和尾帧生成（124 帧 768P），经
`turnleft/process_think_new.py decode/align` 解码、按首末站姿外接框拟合仿射映回原画
384x416 坐标、matte.key 抠绿幕、按原画人物均值和方差做色调校正后得到 rgba 帧：
- 认真思考（V6，夹下巴低头款，`turnleft/think_v6/rgba`）→ `animations/think-v3.png`（Think）
- 托腮发呆（V4，歪头托腮放空款，`turnleft/think_v4/rgba`）→ `animations/daydream-v1.png`（Daydream）
统一重建入口见 `turnleft/build_think_sheets.py`（含两套 marks / feather / 输出名）。

打包：首尾各 `feather` 格与原画站姿做预乘 alpha 线性混合（端点残差仅 1~4px，纯混合已平滑；
register 场与逐行校正等形变均实测否决——同姿势异渲染帧对上光流会发散撕裂出伪侧面），
中间格按 marks 线性取帧；104 格 × 30ms = 3.12 秒，首末格与原画逐像素一致。

`extract` 子命令为旧版（gemini_6d902cb2，in/v3 240 帧、站姿外接框固定映射）保留。
"""
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import sys

import numpy as np
from PIL import Image
from matte import key
from flight_pose import X, Y, pixels, rgba
from pack_gestures import save

HERE = Path(__file__).resolve().parent / 'in'
TURN = Path(__file__).resolve().parent / 'turnleft'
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


def mix(a_pix, b_pix, t):
    """预乘 alpha 空间的线性混合。不引入二次形变，避免半混合点凹陷。"""
    return rgba(a_pix * (1 - t) + b_pix * t)


def build(directory, count=104, columns=8, feather=10, mark_first=4, mark_last=123,
          out_name='think-v3.png', preview_name='托腮思考-图生视频-预览.gif'):
    """打包一套托腮图集（默认参数＝认真思考 V6：think_v6/rgba、marks 4..123、feather 10）。
    托腮发呆 V4 用 mark_first=2, mark_last=122, out_name='daydream-v1.png',
    preview_name='托腮发呆-预览.gif'（见 turnleft/build_think_sheets.py）。
    104 格 × 30ms = 3.12 秒；首末格与原画逐像素一致，进出段为 feather 格纯线性混合。"""
    idle = Image.open(ROOT / 'spritesheet.png').convert('RGBA').crop((0, 0, 384, 416))
    first = Image.open(directory / 'rgba' / '0001.png').convert('RGBA')
    idle_mean, idle_std = _stats(idle)
    src_mean, src_std = _stats(first)
    idle_pix = pixels(idle)

    def frame(n):
        with Image.open(directory / 'rgba' / f'{n:04}.png') as im:
            return match_tone(im.convert('RGBA'), src_mean, src_std, idle_mean, idle_std)

    timing = [feather, count - 1 - feather]
    images = []
    for i in range(count):
        d_in, d_out = i, count - 1 - i
        if d_in < feather:
            t = d_in / feather
            cell = idle.copy() if t <= 0 else mix(idle_pix, pixels(frame(mark_first)), t)
        elif d_out < feather:
            t = d_out / feather
            cell = idle.copy() if t <= 0 else mix(idle_pix, pixels(frame(mark_last)), t)
        else:
            cell = frame(int(round(np.interp(i, timing, (mark_first, mark_last)))))
        images.append(cell)
    save(images, columns, out_name)
    # 预览 GIF（白底）
    preview = []
    for im in images:
        bg = Image.new('RGBA', CELL, (246, 246, 252, 255))
        bg.alpha_composite(im)
        preview.append(bg.convert('RGB'))
    preview[0].save(ROOT / preview_name, save_all=True,
                    append_images=preview[1:], duration=30, loop=0)
    print('preview gif saved', count, 'frames ->', preview_name)


if __name__ == '__main__':
    if len(sys.argv) > 1 and sys.argv[1] == 'extract':
        extract(HERE / 'v3')
    elif len(sys.argv) > 1 and sys.argv[1] == 'build':
        build(TURN / 'think_v6')
