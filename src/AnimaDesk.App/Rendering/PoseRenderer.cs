using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AnimaDesk.Core.Models;

namespace AnimaDesk.App.Rendering;

// GPT 小姐原画的关节位置与 tools/render_companion_actions.mjs 中的摸头样片共用 384×416 坐标。
// 只在回应期间更新。缓存原帧、眼皮与采样缓冲，固定鞋底，手部和道具一起跟随肩膀。
internal sealed partial class PoseRenderer(BitmapSource? dressReference)
{
    private const int W = 384, H = 416, Grid = 8;
    private readonly uint[] _pose = new uint[W * H];
    private readonly uint[] _eyes = new uint[W * H];
    private readonly uint[] _texture = new uint[W * H];
    private readonly uint[] _output = new uint[W * H];
    private readonly WriteableBitmap _frame = new(W, H, 96, 96, PixelFormats.Pbgra32, null);
    private readonly (double X, double Y)[,] _joints = new (double, double)[H / Grid + 1, W / Grid + 1];
    private BitmapSource? _source;
    private BitmapSource? _closedEyes;

    // 转身先让视线移向目的地，重心移到支撑脚，再抬另一只脚。收步反向使用。
    internal BitmapSource Turn(BitmapSource front, BitmapSource glance, BitmapSource step,
        int direction, int index, double phase, double progress)
    {
        if (progress <= 0) return front;
        if (progress >= 1) return Stride(step, direction, index, phase);
        bool profile = progress >= .65;
        bool looking = progress >= .25 && !profile;
        var pose = profile ? step : looking ? glance : front;
        if (!SetPose(pose, null)) return pose;
        // 三张原画上的脸、肩和支撑脚并不在同一条竖线上，先对齐再交接。
        double lead = Ease(progress, 0, .91);
        double shift = Ease(progress, .16, 1);
        double lift = Math.Pow(Math.Sin(Math.PI * progress), 2);
        double sideOffset = direction > 0 ? 28 : 23;
        double headDelta = sideOffset * lead - (profile ? sideOffset : looking ? 10 : 0);
        double stepWeight = Ease(progress, .5, 1);
        int shoe = SupportShoe(direction, index);
        for (int y = 0; y <= H; y += Grid)
        for (int x = 0; x <= W; x += Grid)
        {
            double head = Ease(y, 278, 195);
            double torso = Ease(y, 375, 275);
            double leg = Ease(y, 318, 382);
            double hair = Zone(x, y, direction > 0 ? 102 : 273, 222, 41, 70);
            double tx = headDelta * head + (shift - (profile ? 1 : 0)) * 12 * (torso - head);
            double lag = 9 * hair * (lead - shift);
            double dx = direction * (lag - tx) + (x - 192) * .045 * torso * lift;
            double dy = -7 * torso * lift;
            if (profile)
            {
                // 迈步初段收窄跨距，支撑鞋逐渐接管位移补偿，与正常步态在末端完全重合。
                dx += (x - 192) * leg * .54 * (1 - stepWeight);
                dx += FootCorrection(x, y, direction, shoe, phase) * stepWeight;
            }
            else
            {
                double toe = Zone(x, y, 192 + direction * 17, 388, 24, 37);
                dx -= direction * toe * 11 * shift;
                dy += toe * 9 * shift;
            }
            _joints[y / Grid, x / Grid] = (dx, dy);
        }
        return Paint();
    }

    private static int SupportShoe(int direction, int index)
    {
        ReadOnlySpan<int> shoe = direction > 0 ? [0, 233, 201, 0, 255, 218, 199, 0] : [0, 173, 162, 230, 0, 183, 159, 223];
        return (uint)index < shoe.Length ? shoe[index] : 0;
    }

    private static double FootCorrection(int x, int y, int direction, int shoe, double progress) =>
        shoe == 0 ? 0 : direction * (progress - .5) * 28 * Ease(y, 335, 380) * Ease(Math.Abs(x - shoe), 59, 22);

    // 只移动接触地面的鞋和小腿，帧间让支撑点逆向补偿窗口位移。腾空帧沿用原画。
    internal BitmapSource Stride(BitmapSource pose, int direction, int index, double progress)
    {
        int shoe = SupportShoe(direction, index);
        if (shoe == 0 || !SetPose(pose, null)) return pose;
        for (int y = 0; y <= H; y += Grid)
        for (int x = 0; x <= W; x += Grid)
        {
            _joints[y / Grid, x / Grid] = (FootCorrection(x, y, direction, shoe, progress), 0);
        }
        return Paint();
    }

    private bool SetPose(BitmapSource pose, BitmapSource? eyes)
    {
        if (pose.PixelWidth != W || pose.PixelHeight != H ||
            (eyes != null && (eyes.PixelWidth != W || eyes.PixelHeight != H))) return false;
        if (_source == pose && _closedEyes == eyes) return true;
        new FormatConvertedBitmap(pose, PixelFormats.Pbgra32, null, 0).CopyPixels(_pose, W * 4, 0);
        if (eyes != null)
            new FormatConvertedBitmap(eyes, PixelFormats.Pbgra32, null, 0).CopyPixels(_eyes, W * 4, 0);
        Array.Copy(_pose, _texture, _pose.Length);
        _source = pose;
        _closedEyes = eyes;
        return true;
    }

    internal BitmapSource Render(BitmapSource pose, BitmapSource eyes, PetActionState state, double elapsedMs)
    {
        if (!SetPose(pose, eyes)) return pose;
        double t = elapsedMs / 1000;
        double bow = Pulse(t, .45, 1.16, .6);
        double shoulder = Pulse(t - .12, .43, 1.16, .58);
        double follow = Pulse(t - .18, .45, 1.17, .59);
        double sway = Math.Sin((t - .12) * 6.3) * shoulder;
        double side = state == PetActionState.Idle ? 1 : -1;
        double angle = side * (.092 * bow + .024 * sway);
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        double blink = Pulse(t - .07, .13, 1.05, .20);
        for (int y = 170; y < 215; y++)
        for (int x = 126; x < 242; x++)
        {
            int i = y * W + x;
            double mask = Ease(y, 172, 180) * Ease(y, 211, 204) * Ease(x, 128, 136) * Ease(x, 238, 230);
            _texture[i] = Blend(_pose[i], _eyes[i], (int)(256 * mask * blink));
        }

        for (int y = 0; y <= H; y += Grid)
        for (int x = 0; x <= W; x += Grid)
        {
            double head = Ease(y, 253, 202);
            double direction = x < 185 ? -1 : 1;
            double wing = Zone(x, y, x < 185 ? 66 : 313, 268, 61, 42);
            double tail = Zone(x, y, 301, 354, 55, 56);
            double hair = Zone(x, y, x < 185 ? 99 : 274, 227, 45, 62);
            double hands = Ease(y, 221, 247) * Ease(y, 352, 301) * Ease(Math.Abs(x - 184), 118, 75);
            // 以颈窝为轴逆向采样，发梢、小翅膀和尾巴比头部稍晚回正。
            double u = x - 184 - side * (3.5 * bow + 1.5 * sway);
            double v = y - 224 - 7 * bow - 1.5 * sway;
            double dx = (184 + cos * u + sin * v - x) * head +
                7 * side * (bow - shoulder) * hair + 3 * direction * follow * wing;
            double dy = (224 - sin * u + cos * v - y) * head - 4 * follow * wing +
                7 * Math.Sin(t * 6.28 - .9) * follow * tail -
                (state == PetActionState.Idle ? -2 : 6) * shoulder * hands;
            _joints[y / Grid, x / Grid] = (dx, dy);
        }
        return Paint();
    }

    private BitmapSource Paint()
    {
        Sample(_texture, 0, W, 0, H, false);
        _frame.WritePixels(new Int32Rect(0, 0, W, H), _output, W * 4, 0);
        return _frame;
    }

    private void Sample(uint[] source, int left, int right, int top, int bottom, bool behind)
    {
        for (int y = top; y < bottom; y++)
        {
            int row = y / Grid;
            double v = y % Grid / (double)Grid;
            for (int x = left; x < right; x += Grid)
            {
                int col = x / Grid;
                var a = _joints[row, col];
                var b = _joints[row, col + 1];
                var c = _joints[row + 1, col];
                var d = _joints[row + 1, col + 1];
                double dx = a.X + (c.X - a.X) * v, dy = a.Y + (c.Y - a.Y) * v;
                double sx = (b.X + (d.X - b.X) * v - dx) / Grid;
                double sy = (b.Y + (d.Y - b.Y) * v - dy) / Grid;
                for (int k = 0; k < Grid; k++, dx += sx, dy += sy)
                {
                    double px = x + k + dx, py = y + dy;
                    int dst = y * W + x + k;
                    if (behind && _output[dst] >= 0xff000000) continue;
                    if (px < 0 || py < 0 || px >= W - 1 || py >= H - 1)
                    {
                        if (!behind) _output[dst] = 0;
                        continue;
                    }
                    int src = (int)py * W + (int)px;
                    int fx = (int)((px - (int)px) * 256), fy = (int)((py - (int)py) * 256);
                    uint pixel = Blend(Blend(source[src], source[src + 1], fx),
                        Blend(source[src + W], source[src + W + 1], fx), fy);
                    if (!behind) _output[dst] = pixel;
                    else if (pixel != 0)
                    {
                        // 同一轮廓切开的相邻边按覆盖率拼合，交叠时保留前景。
                        uint first = _output[dst];
                        int free = 255 - (int)(first >> 24), alpha = (int)(pixel >> 24);
                        _output[dst] = first + (free >= alpha ? pixel : Blend(0, pixel, free * 256 / alpha));
                    }
                }
            }
        }
    }

    private static uint Blend(uint a, uint b, int weight)
    {
        const uint pair = 0x00ff00ff;
        uint w = (uint)weight;
        uint rb = ((a & pair) * (256 - w) + (b & pair) * w) >> 8;
        uint ga = ((a >> 8) & pair) * (256 - w) + ((b >> 8) & pair) * w;
        return (rb & pair) | (ga & ~pair);
    }

    private static double Ease(double value, double from, double to)
    {
        double x = Math.Clamp((value - from) / (to - from), 0, 1);
        return x * x * (3 - 2 * x);
    }

    private static double Pulse(double t, double rise, double hold, double fall)
        => Ease(t, 0, rise) * Ease(t, hold + fall, hold);

    private static double Zone(double x, double y, double cx, double cy, double w, double h)
    {
        double u = (x - cx) / w, v = (y - cy) / h;
        return Ease(u * u + v * v, 1, .08);
    }
}
