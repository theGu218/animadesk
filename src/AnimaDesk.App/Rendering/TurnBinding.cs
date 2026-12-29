using System.Windows;
using System.Windows.Media.Imaging;

namespace AnimaDesk.App.Rendering;

internal sealed partial class PoseRenderer
{
    // 正面、侧看、侧身原画的眼位和下颌高度不一致。每张图先映射到同一组面部标志点，
    // 再让眼睛、头发、肩、腰和脚按各自的时机交接。只在相邻姿势交界处采样两张图。
    private readonly record struct Face(double Left, double Right, double EyeY, double ChinY, double Crown);
    private readonly uint[] _turnLayer = new uint[W * H];
    private readonly uint[] _outline = new uint[W];

    // 按每行的外轮廓向中间姿势靠拢。形状差异大时只让接近的细节交接，
    // 避免把额头、鞋底和两侧的发丝一起淡成半透明。
    private void BlendOutline(int y, double mix)
    {
        int row = y * W;
        (int left, int right) Edges(uint[] pixels)
        {
            int lo = 0, hi = W - 1;
            while (lo < W && pixels[row + lo] < 0x80000000) lo++;
            while (hi >= lo && pixels[row + hi] < 0x80000000) hi--;
            return (lo, hi);
        }
        var a = Edges(_turnLayer);
        var b = Edges(_output);
        double left = (1 - mix) * a.left + mix * b.left;
        double right = (1 - mix) * a.right + mix * b.right;
        bool match = Math.Min(a.right - a.left, b.right - b.left) > 12 &&
            Math.Max(Math.Abs(a.left - b.left), Math.Abs(a.right - b.right)) < 84;
        double span = Math.Min(80, (right - left) * .5);
        uint At(uint[] pixels, double u)
        {
            if (u < 0 || u >= W - 1) return 0;
            int i = (int)u;
            return Blend(pixels[row + i], pixels[row + i + 1], (int)((u - i) * 256));
        }
        for (int x = 0; x < W; x++)
        {
            double offset = 0;
            if (match && y > 105)
                offset = (a.left - b.left) * Ease(x, left + span, left) +
                         (a.right - b.right) * Ease(x, right - span, right);
            double face = Ease(y, 136, 165) * Ease(y, 225, 207);
            offset = Math.Clamp(offset, -32, 32) * Ease(y, 105, 148) * (1 - .55 * face);
            uint oldPixel = At(_turnLayer, x + mix * offset);
            uint newPixel = At(_output, x - (1 - mix) * offset);
            double blend = Ease(mix, .25 + .17 * face, .75 - .17 * face);
            if (Math.Abs((int)(oldPixel >> 24) - (int)(newPixel >> 24)) > 85)
                blend = Ease(mix, .39, .61);
            _outline[x] = Blend(oldPixel, newPixel, (int)(blend * 256));
        }
        Array.Copy(_outline, 0, _output, row, W);
    }

    internal BitmapSource Turn(BitmapSource front, BitmapSource glance, BitmapSource step,
        int direction, int index, double phase, double progress)
    {
        if (progress <= 0) return front;
        if (progress >= 1) return Stride(step, direction, index, phase);
        bool right = direction > 0;
        var start = new Face(157, 214, 192, 222, 186);
        var look = right ? new Face(225, 261, 174, 215, 184) : new Face(120, 166, 185, 225, 182);
        var end = right ? new Face(253, 292, 189, 225, 230) : new Face(86, 126, 192, 228, 147);
        double lead = Ease(progress, 0, .60), shoulder = Ease(progress, .19, .94);
        double shift = Ease(progress, .35, 1), stride = Ease(progress, .56, 1);
        double lift = Math.Pow(Math.Sin(Math.PI * progress), 2);
        double Between(double a, double b, double amount) => a + (b - a) * amount;
        var target = new Face(Between(start.Left, end.Left, lead), Between(start.Right, end.Right, lead),
            Between(start.EyeY, end.EyeY, lead) + 4 * lift, Between(start.ChinY, end.ChinY, lead) + 4 * lift,
            Between(start.Crown, end.Crown, shoulder));
        int shoe = SupportShoe(direction, index);

        void Align(BitmapSource image, Face face, bool profile, int top = 0, int bottom = H)
        {
            SetPose(image, null);
            for (int y = top; y <= bottom; y += Grid)
            for (int x = 0; x <= W; x += Grid)
            {
                double head = Ease(y, 262, 213);
                double eye = Ease(y, 96, 172);
                double position = Math.Clamp((x - target.Left) / (target.Right - target.Left), 0, 1);
                double iris = Between(face.Left - target.Left, face.Right - target.Right, position);
                double crown = face.Crown - target.Crown;
                // 两侧眼角以外使用相同的水平位移，避免把外眼角拉成长条。
                double temple = Ease(x, target.Left - 102, target.Left - 18) *
                    Ease(x, target.Right + 102, target.Right + 18);
                double dx = crown + Math.Clamp(iris - crown, -18, 18) * eye * temple;
                double dy = Between(face.EyeY - target.EyeY, face.ChinY - target.ChinY, Ease(y, target.EyeY, target.ChinY));
                dy *= Ease(y, 70, 172);
                double torso = Ease(y, 381, 271);
                double hip = Between(shift, shoulder, Ease(y, 326, 239));
                double chest = direction * (hip - (profile ? 1 : 0)) * (right ? 34 : 32) * torso;
                dx = dx * head - chest * (1 - head);
                dy = dy * head - 5 * lift * torso * (1 - head);
                // 从正面向右转时，旧尾巴先隐进裙后，新尾巴从身体另一侧展开。
                double lower = Ease(y, 242, 311);
                if (right)
                {
                    double hide = profile ? Ease(progress, .93, .68) : Ease(progress, .33, .66);
                    double outer = profile ? Ease(x, 199, 116) : Ease(x, 226, 300);
                    dx += (profile ? -66 : 68) * lower * outer * hide;
                    if (!profile) dy += 28 * Ease(y, 324, 366) * outer * hide;
                }
                else dy += (profile ? -15 * (1 - shift) : 16 * shift) * lower * Ease(x, 217, 304);
                if (profile)
                {
                    dx += (x - 192) * Ease(y, 327, 381) * .36 * (1 - stride);
                    dx += FootCorrection(x, y, direction, shoe, phase) * stride;
                }
                else
                {
                    double toe = Zone(x, y, 192 + direction * 17, 388, 24, 37);
                    dx -= direction * toe * 7 * shift;
                    dy += toe * 5 * shift;
                }
                _joints[y / Grid, x / Grid] = (dx, dy);
            }
            Sample(_texture, 0, W, top, bottom, false);
        }

        // 侧看只换到颈部，保留原来的裙子和鞋。眼睛转到位后才开始交接肩胯。
        bool first = progress < .41;
        if (progress <= .14) Align(front, start, false);
        else if (progress >= .85) Align(step, end, true);
        else
        {
            Align(front, start, false, first ? 0 : 224);
            Array.Copy(_output, _turnLayer, 272 * W);
            Align(glance, look, false, 0, 272);
            for (int y = first ? 0 : 224; y < 272; y++)
            {
                double mix = Ease(y, 272, 224);
                if (first)
                {
                    double center = .26 + .09 * Ease(y, 188, 398) - .046 * Ease(y, 192, 60);
                    mix *= Ease(progress, center - .064, center + .064);
                }
                if (mix <= 0) Array.Copy(_turnLayer, y * W, _output, y * W, W);
                else if (mix < 1) BlendOutline(y, mix);
            }
            if (!first)
            {
                Array.Copy(_output, _turnLayer, _output.Length);
                Align(step, end, true);
                for (int y = 0; y < H; y++)
                {
                    double center = .54 + .225 * Math.Clamp((y - 188) / 210.0, 0, 1) - .046 * Ease(y, 192, 60);
                    double mix = Ease(progress, center - .075, center + .075);
                    if (mix >= 1) continue;
                    if (mix <= 0) Array.Copy(_turnLayer, y * W, _output, y * W, W);
                    else BlendOutline(y, mix);
                }
            }
        }
        _frame.WritePixels(new Int32Rect(0, 0, W, H), _output, W * 4, 0);
        return _frame;
    }
}
