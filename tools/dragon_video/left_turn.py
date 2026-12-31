"""左转消重影：基于中轴对齐、多尺度平滑形变与不透明可见性选择的左向过渡。"""
import numpy as np
from PIL import Image
from scipy.ndimage import distance_transform_edt, gaussian_filter

from flight_pose import X, Y, pixels, rgba, sample, smooth

WIDTH = 384
CENTER_X = (WIDTH - 1) * 0.5


def _center_profile(a):
    """估算每行躯干与五官中轴（排除右侧蜷尾拉偏）。"""
    mask = a[:, :, 3] > 128
    # 用眼线附近轮廓的中点估计头部中轴
    _, hx = np.nonzero(mask[115:200])
    head_cx = float(0.5 * (hx.min() + hx.max())) if len(hx) else CENTER_X
    # 上身中轴（y=215..285，避开底部蜷尾）
    _, ux = np.nonzero(mask[215:285])
    upper_cx = float(0.5 * (ux.min() + ux.max())) if len(ux) else head_cx
    # 鞋底中轴（y=372..402，避开尾巴）
    _, fx = np.nonzero(mask[372:402])
    feet_cx = float(fx.mean()) if len(fx) else upper_cx

    k_mid = smooth((Y - 175.0) / 85.0)
    k_low = smooth((Y - 285.0) / 95.0)
    cx = head_cx + (upper_cx - head_cx) * k_mid
    cx = cx + (feet_cx - upper_cx) * k_low
    return cx.astype(np.float32), head_cx


def _register_flow(a, b):
    """由粗到细联合轮廓(alpha)与亮度估计从 a 到 b 的平滑位移场。"""
    u = np.zeros_like(X)
    v = np.zeros_like(Y)
    a_al = a[:, :, 3] / 255.0
    b_al = b[:, :, 3] / 255.0
    a_lu = (0.30 * a[:, :, 0] + 0.59 * a[:, :, 1] + 0.11 * a[:, :, 2]) / 255.0
    b_lu = (0.30 * b[:, :, 0] + 0.59 * b[:, :, 1] + 0.11 * b[:, :, 2]) / 255.0

    for sigma, iters, max_step in ((12.0, 4, 5.0), (6.0, 4, 3.0), (3.0, 3, 1.8), (1.5, 2, 1.0)):
        fa1 = gaussian_filter(a_al, sigma * 0.45)
        fb1 = gaussian_filter(b_al, sigma * 0.45)
        fa2 = gaussian_filter(a_lu, sigma * 0.45)
        fb2 = gaussian_filter(b_lu, sigma * 0.45)
        for _ in range(iters):
            m1 = sample(fb1[:, :, None], X + u, Y + v)[:, :, 0]
            m2 = sample(fb2[:, :, None], X + u, Y + v)[:, :, 0]
            dy1, dx1 = np.gradient(0.5 * (fa1 + m1))
            dy2, dx2 = np.gradient(0.5 * (fa2 + m2))
            dt1 = fa1 - m1
            dt2 = fa2 - m2

            # 轮廓与内部纹理(眼/发/衣饰)均衡加权，低阻尼有助于对齐五官和衣摆
            w1, w2 = 1.3, 1.5
            xx = gaussian_filter(w1 * dx1 * dx1 + w2 * dx2 * dx2, sigma) + 0.00035
            yy = gaussian_filter(w1 * dy1 * dy1 + w2 * dy2 * dy2, sigma) + 0.00035
            xy = gaussian_filter(w1 * dx1 * dy1 + w2 * dx2 * dy2, sigma)
            tx = gaussian_filter(w1 * dx1 * dt1 + w2 * dx2 * dt2, sigma)
            ty = gaussian_filter(w1 * dy1 * dt1 + w2 * dy2 * dt2, sigma)

            det = xx * yy - xy * xy + 1e-8
            du = (tx * yy - ty * xy) / det
            dv = (ty * xx - tx * xy) / det
            mag = np.hypot(du, dv)
            scale = np.minimum(1.0, max_step / np.maximum(mag, 1e-6))
            u = gaussian_filter(u + 0.8 * du * scale, 1.6)
            v = gaussian_filter(v + 0.8 * dv * scale, 1.6)
    return u.astype(np.float32), v.astype(np.float32)


def _subpixel_sdf(alpha):
    """亚像素精度有向距离场（内部为正，外部为负，保留原始抗锯齿边界位置）。"""
    inside = alpha >= 0.5
    if not inside.any():
        return np.full_like(alpha, -100.0)
    if inside.all():
        return np.full_like(alpha, 100.0)
    d = (distance_transform_edt(inside) - distance_transform_edt(~inside)).astype(np.float32)
    # 用原始 alpha 修正轮廓距离，避免二值阈值引入锯齿
    return d + (alpha - 0.5)


def _transition_field(n, cx_ref):
    """构造分区渐进权重 w(x,y)∈[0,1]：
    - 五官在接近正面时率先平滑转向左（n=24.5..28.5），避免大角度重影
    - 龙角与头顶紧随形变过渡（n=25.0..32.0）
    - 头部两侧发饰延后至侧面发饰接棒时切换（n=27.0..35.0），保留正面右侧发饰
    - 躯干与双腿在接近对称时平滑过渡（n=26.0..34.0），避免大角度双腿重影
    - 底部外侧蜷尾区等尾巴收进裙摆后再切换（n=27.0..35.0），保留右侧蜷尾且不露左侧镜像尾
    动作 001 复核：原窗口（身体 29.0..32.5、尾巴 31.5..33.3、发饰 30.0..32.8）只有 2~3.5 帧，
    倒放收步时腿/裙/躯干在第 17~19 格集中换向，相邻帧变化量冲到右转的 2.4 倍（腿 10.1 vs 4.2）。
    统一放宽到 6~8 帧后，腿峰值降到 6.7、躯干 14.5→11.7、裙 12.7→11.0，更接近右转的连续变化。
    """
    # 动作 001 第二轮（眼神）：右走起步原片 n>=10 的帧眼睛已朝右瞟；若 n<=24 整帧不镜像，
    # 左走收步回正到待机前会「先向反方向看一眼再回正」。近正面时身体/头/五官左右近似对称，
    # 趁 n=4..12 先把身体+头脸+五官镜像成向左看；发饰与尾巴仍留到 n=27..35 再换边，
    # 保持与待机原画（发饰、尾巴在右）的衔接。
    t_early = float(smooth((n - 4.0) / 8.0))
    t_face = t_head = t_early
    t_body = float(smooth((n - 26.0) / 8.0))
    t_orn = float(smooth((n - 27.0) / 8.0))
    t_tail = float(smooth((n - 27.0) / 8.0))

    is_body = smooth((Y - 198.0) / 38.0)

    # 脸部核心（眼鼻嘴）
    face_y = smooth((Y - 135.0) / 20.0) * (1.0 - smooth((Y - 198.0) / 22.0))
    face_x = 1.0 - smooth((np.abs(X - cx_ref) - 42.0) / 22.0)
    face_core = face_y * face_x

    # 头部两侧发饰区（保护正面右侧发饰，屏蔽早期左侧镜像发饰）
    orn_y = smooth((Y - 102.0) / 20.0) * (1.0 - smooth((Y - 192.0) / 24.0))
    orn_x = smooth((np.abs(X - cx_ref) - 40.0) / 22.0)
    orn_zone = orn_y * orn_x

    # 底部外侧蜷尾区（保护右侧蜷尾自然收拢，屏蔽左侧镜像尾）
    tail_y = smooth((Y - 275.0) / 28.0)
    tail_x = smooth((np.abs(X - cx_ref) - 52.0) / 26.0)
    tail_zone = tail_y * tail_x

    w_head = t_head * (1.0 - face_core) + t_face * face_core
    w_head = w_head * (1.0 - orn_zone) + t_orn * orn_zone
    w_body = t_body * (1.0 - tail_zone) + t_tail * tail_zone

    w = w_head * (1.0 - is_body) + w_body * is_body
    return np.clip(w, 0.0, 1.0).astype(np.float32)


def _compose_opaque(a_w, b_w, w):
    """不透明可见性合成：
    - w=0 或 w=1 处严格保持单侧原始抗锯齿边缘
    - 过渡区间重叠内部平滑混合，单侧突出外轮廓用限幅亚像素 SDF 可见性选择
    """
    aa = np.clip(a_w[:, :, 3] / 255.0, 0.0, 1.0)
    ab = np.clip(b_w[:, :, 3] / 255.0, 0.0, 1.0)

    rgb_a = a_w[:, :, :3] / np.maximum(aa[:, :, None], 1e-4)
    rgb_b = b_w[:, :, :3] / np.maximum(ab[:, :, None], 1e-4)

    da = _subpixel_sdf(aa)
    db = _subpixel_sdf(ab)
    d_blend = (1.0 - w) * np.clip(da, -8.0, 8.0) + w * np.clip(db, -8.0, 8.0)
    tie = np.where(w < 0.5, 0.35, -0.35)
    d_sharp = d_blend + tie * np.clip(np.abs(aa - ab), 0.0, 1.0)
    alpha_sdf = smooth(d_sharp / 1.3 + 0.5)

    # 仅在确实处于混合过渡(0 < w < 1)且两侧轮廓有分歧时启用 SDF 轮廓裁决
    trans = np.clip(4.0 * w * (1.0 - w), 0.0, 1.0)
    disagree = np.clip(np.abs(aa - ab) * 2.0, 0.0, 1.0)
    use_sdf = trans * disagree
    alpha_lin = (1.0 - w) * aa + w * ab
    alpha_out = alpha_lin * (1.0 - use_sdf) + alpha_sdf * use_sdf

    # 按有效覆盖率加权纯色，避免前景与透明背景混合产生灰边/半透明重影
    wa = (1.0 - w) * aa
    wb = w * ab
    w_sum = wa + wb
    rgb_out = np.where(
        w_sum[:, :, None] > 1e-4,
        (wa[:, :, None] * rgb_a + wb[:, :, None] * rgb_b) / np.maximum(w_sum[:, :, None], 1e-4),
        0.0,
    )

    out = np.empty_like(a_w)
    out[:, :, :3] = np.clip(rgb_out, 0.0, 255.0) * alpha_out[:, :, None]
    out[:, :, 3] = alpha_out * 255.0
    out[alpha_out < 0.01] = 0.0
    return out


def facing(image, n):
    """将原始右向 384x416 透明图按视频帧号 n 渐次转为左向图。"""
    if n <= 4:
        return image
    flipped = image.transpose(Image.Transpose.FLIP_LEFT_RIGHT)
    if n >= 40:
        return flipped

    a = pixels(image)
    b = pixels(flipped)

    # 1. 按当前帧躯干中轴对称会合对齐，消除翻面时的整体水平跳变
    cx, head_cx = _center_profile(a)
    dx = (WIDTH - 1.0) - 2.0 * cx
    p = float(smooth((n - 24.0) / 16.0))
    a_s = sample(a, X - p * dx, Y)
    b_s = sample(b, X + (1.0 - p) * dx, Y)

    # 2. 分区渐进权重（五官 -> 龙角 -> 躯干双腿 -> 侧发饰 -> 蜷尾）
    shifted_cx = head_cx + p * ((WIDTH - 1.0) - 2.0 * head_cx)
    w = _transition_field(n, shifted_cx)

    if w.max() < 1e-4:
        return rgba(a_s)
    if w.min() > 1.0 - 1e-4:
        return rgba(b_s)

    # 3. 多尺度轮廓+亮度配准与双向平滑形变
    u, v = _register_flow(a_s, b_s)
    # 蜷尾未收拢前抑制底部外侧跨体拉扯
    tail_damp = 1.0 - 0.85 * smooth((Y - 275.0) / 30.0) * smooth((np.abs(X - shifted_cx) - 52.0) / 30.0) * (1.0 - smooth((n - 32.0) / 2.0))
    u = u * tail_damp
    v = v * tail_damp

    a_w = sample(a_s, X - w * u, Y - w * v)
    b_w = sample(b_s, X + (1.0 - w) * u, Y + (1.0 - w) * v)

    # 4. 不透明可见性合成，消除外轮廓半透明重影
    return rgba(_compose_opaque(a_w, b_w, w))
