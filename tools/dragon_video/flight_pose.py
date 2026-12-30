"""按原画头身比例合成飞行姿势。只在打包图集时执行。"""
import numpy as np
from PIL import Image

Y, X = np.indices((416, 384), dtype=np.float32)


def smooth(x):
    t = np.clip(x, 0, 1)
    return t * t * (3 - 2 * t)


def sample(pixels, x, y):
    x = np.clip(x, 0, 382.999)
    y = np.clip(y, 0, 414.999)
    i, j = x.astype('int32'), y.astype('int32')
    u, v = (x - i)[:, :, None], (y - j)[:, :, None]
    a = pixels[j, i] * (1 - u) + pixels[j, i + 1] * u
    b = pixels[j + 1, i] * (1 - u) + pixels[j + 1, i + 1] * u
    return a * (1 - v) + b * v


def rgba(data):
    straight = np.clip(data + .5, 0, 255).astype('uint8')
    return Image.frombytes('RGBa', (384,416), straight.tobytes()).convert('RGBA')


def pixels(image):
    return np.asarray(image.convert('RGBa'), dtype='float32')


def _average(values, radius):
    size = radius * 2 + 1
    pad = np.pad(values, ((radius+1, radius), (radius+1, radius)), mode='edge')
    sums = pad.cumsum(0, dtype=np.float64).cumsum(1)
    result = sums[size:, size:] - sums[size:, :-size] - sums[:-size, size:] + sums[:-size, :-size]
    return (result / (size * size)).astype('float32')


def register(old, new):
    # 由粗到细估计两张相近姿势的局部位移，让鞋扣、衣边等先对齐再交接。
    u = np.zeros_like(X)
    v = np.zeros_like(Y)
    for radius in (10, 6, 3):
        a = _average(old[:,:,1] / 255, radius // 3)
        b = _average(new[:,:,1] / 255, radius // 3)
        for _ in range(5):
            moved = sample(b[:,:,None], X+u, Y+v)[:,:,0]
            dy, dx = np.gradient((a + moved) * .5)
            delta = a - moved
            xx, yy, xy, tx, ty = [_average(z, radius) for z in
                                  (dx*dx, dy*dy, dx*dy, dx*delta, dy*delta)]
            xx += .0002
            yy += .0002
            det = xx*yy - xy*xy
            du, dv = (tx*yy - ty*xy)/det, (ty*xx - tx*xy)/det
            limit = np.maximum(1, np.hypot(du, dv) / (radius * .33))
            u = _average(u + .8 * du/limit, 2)
            v = _average(v + .8 * dv/limit, 2)
    return u, v


def pose(image, front, resting=0):
    if resting == 1:
        return front.copy()
    data = pixels(image)
    y0 = np.where(data[:,:,3] > 128)[0][0]
    y = Y - y0
    side = np.abs(X - 186)
    # 头顶到下巴按原画标定，裙摆和鞋底保留原视频的高度差。
    k = smooth((y - 164) / 168)
    sy = Y - 20 * smooth(y / 154) * (1 - smooth((y-208)/135))
    spread = 1.115 - .055 * k - .035 * smooth((side - 90) / 55)
    sx = 191.5 + (X - 186) / spread - 8 * k
    body = sample(data, sx, sy)
    alpha = body[:,:,3:4]
    body[:,:,:3] = np.maximum(0, body[:,:,:3] * 1.07 - alpha * [.088,.095,.059])
    # 保留龙角、五官和发饰，翼尖经过的外侧头发仍由原片驱动。
    face = pixels(front)
    head = sample(face, X, y + 54)
    center = smooth((101 - side) / 26)
    mask = smooth((83 + center * 100 - y) / 15)
    out = body + (head - body) * mask[:,:,None]
    if resting:
        # 进入和退出飞行时，让原画衣摆留在鞋底基准，肩膀先跟随头部。
        back = sample(face, X, Y - (y0 - 54) * (1 - k))
        u, v = register(back, out)
        w = 1 - resting
        start = sample(back, X - w*u, Y - w*v)
        end = sample(out, X + resting*u, Y + resting*v)
        out = start * resting + end * w
    return rgba(out)
