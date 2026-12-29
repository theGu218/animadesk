using System.Windows;
using System.Windows.Media.Imaging;

namespace AnimaDesk.App.Rendering;

internal sealed partial class PoseRenderer
{
    // 原图的睫毛在全开、半开和闭合三格中的高度不同。先把两格睫毛对齐再混合，
    // 不让两条眼线同时出现。眼皮和眼球在头部采样之前合成。
    private void Expression(double lid, double lookX, double lookY)
    {
        bool closing = lid > .5;
        double blend = closing ? 2 * lid - 1 : 2 * lid;
        var first = closing ? _halfEyes : _pose;
        var second = closing ? _eyes : _halfEyes;
        for (int y = 170; y < 215; y++)
        for (int x = 126; x < 242; x++)
        {
            int i = y * W + x;
            double center = x < 186 ? 154 : 215;
            double edge = Math.Clamp(Math.Abs(x - center) / 17, 0, 1);
            double mask = Ease(Math.Abs(x - center), 24, 16) * Ease(y, 171, 180) * Ease(y, 208, 201);
            if (mask == 0) { _texture[i] = _pose[i]; continue; }
            double a = closing ? 190 : 181 + 3 * edge * edge;
            double b = closing ? 200 - 2 * edge * edge : 190;
            double lash = a + (b - a) * blend;
            double movement = (b - a) * Ease(y, 170, lash) * Ease(y, 209, lash);
            double iris = Zone(x, y, center, 192, 16, 12) * (1 - lid);
            double px = x - lookX * iris, py = y - lookY * iris;
            uint color = Blend(SamplePixel(first, px, py - movement * blend),
                SamplePixel(second, px, py + movement * (1 - blend)), (int)(256 * blend));
            _texture[i] = Blend(_pose[i], color, (int)(256 * mask));
        }
    }

    private static uint SamplePixel(uint[] pixels, double x, double y)
    {
        int i = (int)y * W + (int)x;
        int u = (int)((x - (int)x) * 256), v = (int)((y - (int)y) * 256);
        return Blend(Blend(pixels[i], pixels[i + 1], u), Blend(pixels[i + W], pixels[i + W + 1], u), v);
    }

    internal BitmapSource Blink(BitmapSource original, BitmapSource half, BitmapSource closed, int index, double phase)
    {
        if (_front == null) Bind(original, half);
        if (!SetPose(original, closed)) return original;
        // 沿用播放器的三格时长与连眨间隔。
        double lid = index switch
        {
            0 => .85 * Ease(phase, 0, 1),
            1 => .85 + .15 * Pulse(phase, .2, .58, .42),
            _ => .85 * Ease(phase, 1, 0)
        };
        Expression(lid, 0, 0);
        _frame.WritePixels(new Int32Rect(0, 0, W, H), _texture, W * 4, 0);
        return _frame;
    }
}
