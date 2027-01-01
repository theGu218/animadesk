# -*- coding: utf-8 -*-
"""Process the re-gacha'd think clip (first=last=原画绿幕首帧) into cell-space frames.

Pipeline: decode → measure endpoint figure boxes → fit video→cell affine (both
endpoints target the idle bbox 57..326 × 54..402) → matte.key → tone match →
rgba/0001..00NN (384x416). Then deltas help pick the motion marks.
"""
import sys
from pathlib import Path

import numpy as np
from PIL import Image

TURN = Path(__file__).resolve().parent
DEFAULT_FOLDER = TURN / 'think_v6'     # 默认处理 think_v6（认真思考 V6）；托腮发呆 V4 用 think_v4
CELL = (384, 416)
IDLE_BBOX = (57.0, 54.0, 326.0, 402.0)   # 原画站姿 cell 空间外接框


def _dirs(folder=None):
    """素材目录：folder 下分 raw/（视频原始帧）与 rgba/（对齐后 384x416 透明帧）。"""
    base = Path(folder) if folder else DEFAULT_FOLDER
    if not base.is_absolute():
        base = TURN / base
    return base / 'raw', base / 'rgba'


def decode(video, folder=None):
    import imageio.v3 as iio
    raw, _ = _dirs(folder)
    raw.mkdir(parents=True, exist_ok=True)
    frames = iio.imread(video, plugin='FFMPEG')
    print('video shape per frame:', frames.shape[1:], 'count:', len(frames))
    for i, frame in enumerate(frames, start=1):
        Image.fromarray(frame).save(raw / f'{i:04}.png')
    print('saved', len(frames), 'raw frames to', raw)


def _fig_bbox(rgb):
    a = rgb.astype(np.int16)
    r, g, b = a[:, :, 0], a[:, :, 1], a[:, :, 2]
    mask = ~((g > np.maximum(r, b) + 40) & (g > 140))
    yy, xx = np.nonzero(mask)
    return int(xx.min()), int(yy.min()), int(xx.max()) + 1, int(yy.max()) + 1


def align(folder=None):
    if str(TURN.parent) not in sys.path:
        sys.path.insert(0, str(TURN.parent))
    from matte import key
    from pack_think_v3 import match_tone, sample_any
    from flight_pose import rgba

    raw_dir, rgba_dir = _dirs(folder)
    raws = sorted(raw_dir.glob('*.png'))
    if not raws:
        raise SystemExit('run decode first')
    first = np.asarray(Image.open(raws[0]).convert('RGB'))
    last = np.asarray(Image.open(raws[-1]).convert('RGB'))
    f_bbox = _fig_bbox(first)
    l_bbox = _fig_bbox(last)
    print('video first fig bbox:', f_bbox, 'last fig bbox:', l_bbox)
    print('video size:', first.shape[1], first.shape[0])

    def fit_axis(vf0, vf1, vl0, vl1, cf0, cf1, cl0, cl1):
        vs = np.array([vf0, vf1, vl0, vl1], dtype=np.float64)
        cs = np.array([cf0, cf1, cl0, cl1], dtype=np.float64)
        vmean, cmean = vs.mean(), cs.mean()
        scale = np.sum((vs - vmean) * (cs - cmean)) / np.sum((vs - vmean) ** 2)
        off = cmean - scale * vmean
        resid = np.abs(scale * vs + off - cs)
        return scale, off, resid.max()

    sx, ox, rx = fit_axis(f_bbox[0], f_bbox[2], l_bbox[0], l_bbox[2],
                          IDLE_BBOX[0], IDLE_BBOX[2], IDLE_BBOX[0], IDLE_BBOX[2])
    sy, oy, ry = fit_axis(f_bbox[1], f_bbox[3], l_bbox[1], l_bbox[3],
                          IDLE_BBOX[1], IDLE_BBOX[3], IDLE_BBOX[1], IDLE_BBOX[3])
    print(f'affine: x_scale={sx:.5f} x_off={ox:.2f} (max resid {rx:.2f}px) | '
          f'y_scale={sy:.5f} y_off={oy:.2f} (max resid {ry:.2f}px)')

    idle = Image.open(TURN.parents[2] / 'characters/gpt-dragon/spritesheet.png').convert('RGBA').crop((0, 0, *CELL))
    idle_arr = np.asarray(idle, dtype=np.float32)
    idle_rgb = idle_arr[:, :, :3][idle_arr[:, :, 3] >= 128]
    idle_mean, idle_std = idle_rgb.mean(0), idle_rgb.std(0)
    f0 = np.asarray(key(Image.fromarray(first)), dtype=np.float32)
    f0_rgb = f0[:, :, :3][f0[:, :, 3] >= 128]
    src_mean, src_std = f0_rgb.mean(0), f0_rgb.std(0)

    Xv, Yv = np.meshgrid(np.arange(CELL[0], dtype=np.float32), np.arange(CELL[1], dtype=np.float32))
    xvid = (Xv - ox) / sx
    yvid = (Yv - oy) / sy

    rgba_dir.mkdir(parents=True, exist_ok=True)
    for p in raws:
        rgb = np.asarray(Image.open(p).convert('RGB'))
        fg = np.asarray(key(Image.fromarray(rgb)).convert('RGBa'), dtype=np.float32)
        warped = sample_any(fg, xvid, yvid)
        cell = rgba(warped)
        cell = match_tone(cell, src_mean, src_std, idle_mean, idle_std)
        cell.save(rgba_dir / p.name, compress_level=1)
    print('saved', len(raws), 'aligned rgba frames to', rgba_dir)


def deltas(folder=None):
    raws = sorted(_dirs(folder)[1].glob('*.png'))
    prev = None
    rows = []
    for p in raws:
        a = np.asarray(Image.open(p), dtype=np.uint8)
        mask = a[:, :, 3] >= 128
        d = int(np.count_nonzero(mask ^ prev)) if prev is not None else 0
        prev = mask
        rows.append((p.stem, d))
    print('frame alpha-deltas:', ' '.join(f'{s[2:]}:{d}' for s, d in rows))


def contact(step=6, folder=None):
    raws = sorted(_dirs(folder)[1].glob('*.png'))
    picks = raws[::step]
    if raws[-1] not in picks:
        picks.append(raws[-1])
    from PIL import ImageDraw
    thumb = (192, 208)
    pad = 6
    cols = 8
    rows = (len(picks) + cols - 1) // cols
    sheet = Image.new('RGB', (cols * (thumb[0] + pad) + pad, rows * (thumb[1] + pad + 12) + pad), (246, 246, 252))
    draw = ImageDraw.Draw(sheet)
    for i, p in enumerate(picks):
        im = Image.open(p).resize(thumb, Image.Resampling.LANCZOS)
        bg = Image.new('RGBA', thumb, (246, 246, 252, 255))
        bg.alpha_composite(im)
        x, y = pad + (i % cols) * (thumb[0] + pad), pad + (i // cols) * (thumb[1] + pad + 12)
        sheet.paste(bg.convert('RGB'), (x, y))
        draw.text((x + 2, y + thumb[1]), p.stem, fill=(40, 40, 40))
    sheet.save(TURN / 'think_rgba_contact.png')
    print('saved think_rgba_contact.png', len(picks), 'thumbs')


def widths(folder=None):
    """肩/眼/裙三行宽度 + 与原画对照，评估残差。"""
    root = TURN.parents[2] / 'characters/gpt-dragon'
    idle = np.asarray(Image.open(root / 'spritesheet.png').convert('RGBA').crop((0, 0, *CELL)))
    rgba_dir = _dirs(folder)[1]

    def widths(a):
        out = []
        for y0, y1 in ((250, 260), (175, 185), (325, 335)):
            m = a[y0:y1, :, 3] >= 128
            w = 0
            for r in m:
                xs = np.nonzero(r)[0]
                if len(xs):
                    w = max(w, xs.max() - xs.min() + 1)
            out.append(w)
        return out

    print('idle(原画):', widths(idle))
    for name in ('0001.png', '0002.png', raws_last(folder)):
        a = np.asarray(Image.open(rgba_dir / name))
        print(name, widths(a))


def raws_last(folder=None):
    return sorted(_dirs(folder)[1].glob('*.png'))[-1].name


if __name__ == '__main__':
    cmd = sys.argv[1] if len(sys.argv) > 1 else ''
    folder = sys.argv[2] if len(sys.argv) > 2 else None
    if cmd == 'decode':
        decode(sys.argv[2], sys.argv[3] if len(sys.argv) > 3 else None)
    elif cmd == 'align':
        align(folder)
    elif cmd == 'deltas':
        deltas(folder)
    elif cmd == 'contact':
        contact(folder=folder)
    elif cmd == 'widths':
        widths(folder)
    else:
        print('usage: process_think_new.py decode <mp4> [folder] | align [folder] | deltas [folder] | contact [folder] | widths [folder]')
