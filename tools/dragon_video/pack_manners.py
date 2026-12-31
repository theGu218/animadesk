"""把两段绿幕视频（n79 托腮思考 / bea 侧身张望）打包成可选桌宠图集。

前置：in/<tag>/raw 下已有 decode.py 导出的 240 张 1280x720 PNG；
且已用 pack_gestures.extract 生成 in/<tag>/rgba 下 384x416 透明帧（extract 内部 crop 292..988、缩到 384x396、下移 27）。
两段视频的人物身高、鞋底与原画一致（346/347px、y=400），但 Gemini 重画时把身形画瘦、
裙子画短（各高度宽度比原画窄 4%~22%，裙摆底缘高 14px、露腿 43 vs 28px）。
prepare() 按原画轮廓做固定的分段形变：横向按高度曲线撑开（头 16%、肩 14%、腰 2~4%、
裙 3~10%、下摆/腿 10%），纵向把裙摆底缘从 y=358 拉回 372、露腿段等比例压回 28px；
首尾各 5 帧用 bridge 把原画站姿与视频站姿融接（羽化期间源帧固定为站姿帧）。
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


# 各高度（原画坐标 y）要横向撑开的倍率：由原画站姿与视频静帧（f20）逐行宽度比拟合。
_SPREAD_Y = np.array([0, 100, 140, 170, 195, 215, 240, 270, 305, 330, 360, 380, 416], dtype=np.float32)
_SPREAD_S = np.array([1.16, 1.16, 1.13, 1.14, 1.04, 1.04, 1.02, 1.03, 1.03, 1.08, 1.10, 1.10, 1.10], dtype=np.float32)


def prepare(image, hem_dst=372.0, y_hip=250.0, hem_src=358.0, cx=192.0):
    """按原画体型把视频人物做固定的分段形变（同一段视频每一帧用同一套几何）。

    横向：x 以 cx 为中心按 _SPREAD_S(y) 撑开（头 16%→肩 14%→腰 2~4%→裙 3~10%→下摆 10%），
          1D 五点平滑避免接缝折角。
    纵向：y <= y_hip 不动；y_hip..hem_dst 把源 250..358 的裙身拉长到 250..372（裙摆底缘
          落回原画的 372，恢复“钟形”下摆）；hem_dst..400 把源 358..400 的露腿段压回 28px，
          鞋底仍钉在 y=400。头/脚不动，眼线保持在 142 附近（比原画低约 4px，未处理）。
    实测站姿：bbox 268x346（原画 268x347）、面积 63048（原画 63585）、裙摆底缘 372、
    露腿 28px、二阶矩比 σy/σx 1.434（原画 1.434）、下摆宽 209（原画 202），
    不再是“头肩腰都窄、裙子短一截”的竖长条。
    """
    src = pixels(image)
    spread = 1 + (np.interp(np.arange(416, dtype=np.float32), _SPREAD_Y, _SPREAD_S) - 1)
    kernel = np.array([1, 2, 3, 2, 1], dtype=np.float64); kernel /= kernel.sum()
    spread = np.convolve(np.pad(spread, (2, 2), mode='edge'), kernel, mode='valid').astype(np.float32)
    spread = np.broadcast_to(spread[:, None], (416, 384))

    y = np.arange(416, dtype=np.float64)
    y_map = np.where(y <= y_hip, y,
            np.where(y <= hem_dst, y_hip + (y - y_hip) * (hem_src - y_hip) / (hem_dst - y_hip),
                     hem_src + (y - hem_dst) * (400 - hem_src) / (400 - hem_dst)))
    y_src = np.broadcast_to(y_map[:, None], (416, 384)).astype(np.float32)
    x_src = (cx + (X - cx) / spread).astype(np.float32)
    return rgba(sample(src, x_src, y_src))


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
