using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AnimaDesk.Core.Logic;

namespace AnimaDesk.App.Rendering;

internal sealed partial class PoseRenderer
{
    // 轮廓来自这张站姿原画。翼根在发丝后，尾巴在裙摆后，两只鞋始终跟随根节点。
    private const string LeftWing =
        "M50,286 L55,255 L86,245 Q96,238 103,235 Q108,233 105,241 " +
        "Q104,254 116,254 L121,261 Q122,266 117,267 Q109,267 105,277 " +
        "Q99,270 92,277 L85,286 Z";
    private const string RightWing =
        "M255,255 Q278,252 273,235 Q276,232 282,237 Q302,247 314,258 " +
        "L332,274 L331,284 L315,284 L280,282 L274,275 " +
        "Q273,265 261,259 L255,259 Z";
    private const string Tail = "M232,368 Q252,373 271,355 L266,348 Q284,346 287,332 L265,305 L258,300 L265,287 L272,277 Q280,263 294,279 Q304,270 315,282 L345,319 L325,383 L274,400 L229,386 Z";

    private BitmapSource? _front;
    private readonly uint[] _wingLayer = new uint[W * H];
    private readonly uint[] _tailLayer = new uint[W * H];
    private readonly uint[] _halfEyes = new uint[W * H];
    private readonly (double X, double Y)[,] _parent = new (double, double)[H / Grid + 1, W / Grid + 1];

    private static BitmapSource FromPixels(uint[] data)
    {
        var result = BitmapSource.Create(W, H, 96, 96, PixelFormats.Pbgra32, null, data, W * 4);
        result.Freeze();
        return result;
    }

    private void Bind(BitmapSource original, BitmapSource halfEyes)
    {
        var pixels = new uint[W * H];
        new FormatConvertedBitmap(original, PixelFormats.Pbgra32, null, 0).CopyPixels(pixels, W * 4, 0);
        new FormatConvertedBitmap(halfEyes, PixelFormats.Pbgra32, null, 0).CopyPixels(_halfEyes, W * 4, 0);
        void Cut(string outline, uint[] layer)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                dc.DrawGeometry(System.Windows.Media.Brushes.White, null, Geometry.Parse(outline));
            var mask = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
            mask.Render(visual);
            var coverage = new uint[W * H];
            mask.CopyPixels(coverage, W * 4, 0);
            for (int i = 0; i < layer.Length; i++)
            {
                if (coverage[i] < 0x80000000) continue;
                layer[i] = pixels[i];
                pixels[i] = 0;
            }
        }

        // 右翼的下缘进入尾巴轮廓少许。先取尾巴，再取余下的翼膜，避免两张蒙版各自取整后漏掉描线。
        Cut(Tail, _tailLayer);
        Cut(LeftWing, _wingLayer);
        Cut(RightWing, _wingLayer);
        _front = FromPixels(pixels);
    }

    // 父节点固定在躯干上，向翼尖和尾尖逐渐增加转动权重。仅重绘各自的包围盒。
    private void DrawAppendages(double wing, double tail)
    {
        Array.Copy(_joints, _parent, _joints.Length);
        double angle = wing * Math.PI / 180;
        for (int y = 176; y <= 320; y += Grid)
        for (int x = 24; x <= 360; x += Grid)
        {
            bool left = x < 190;
            double pivot = left ? 112 : 265;
            double influence = left ? Ease(x, 102, 58) : Ease(x, 291, 326);
            double a = angle * (left ? -1 : 1) * influence;
            double u = x - pivot, v = y - 259;
            var root = _parent[y / Grid, x / Grid];
            _joints[y / Grid, x / Grid] = (root.X + u * (Math.Cos(a) - 1) - v * Math.Sin(a),
                root.Y + u * Math.Sin(a) + v * (Math.Cos(a) - 1));
        }
        Sample(_wingLayer, 24, 152, 176, 320, true);
        Sample(_wingLayer, 232, 360, 176, 320, true);

        for (int y = 240; y <= 408; y += Grid)
        for (int x = 208; x <= 368; x += Grid)
        {
            double reach = Ease(x, 293, 335) * Ease(y, 283, 320);
            double curl = Ease(y, 371, 394) * Ease(x, 236, 276);
            var root = _parent[y / Grid, x / Grid];
            _joints[y / Grid, x / Grid] = (root.X - tail * (reach * .69 + curl * .25),
                root.Y + tail * (.59 * reach - .32 * curl));
        }
        Sample(_tailLayer, 208, 368, 240, 408, true);
    }

    private uint[]? _rising;

    // 用原画中的双手、裙角和鞋底作支点。手先撑住，膝盖收拢后裙摆向两边铺开。
    internal BitmapSource Seat(BitmapSource stand, BitmapSource seated, double progress)
    {
        if (progress <= 0) return stand;
        if (progress >= 1 || !SetPose(stand, seated)) return seated;
        double hips = Ease(progress, 0, .91);
        double sleeves = Ease(progress, .08, .83);
        double hem = Ease(progress, .21, .95);
        double feet = Ease(progress, .12, .88);
        double tail = Ease(progress, .24, 1);
        double dip = 11 * Math.Pow(Math.Sin(Math.PI * progress), 2);

        void Align(bool fromSeat)
        {
            double origin = fromSeat ? 1 : 0;
            for (int y = 0; y <= H; y += Grid)
            for (int x = 0; x <= W; x += Grid)
            {
                double side = x < 186 ? -1 : 1;
                double dist = Math.Abs(x - 186);
                double upper = Ease(y, 378, 266);
                double cuff = Zone(x, y, side < 0 ? 126 : 250, 308, 40, 34);
                double train = Ease(x, 286, 330) * Ease(y, 265, 314);
                double shoe = Ease(y, 331, 374) * Ease(dist, 72, 34);
                double wing = Zone(x, y, side < 0 ? 76 : 300, 269, 66, 51);
                // 坐姿原画的角向左约 4 像素、向下 1 像素，眼睛向左约 3、向下 4。
                // 脸和角随同一条轨迹移动，肩以下再逐渐接入翅膀和衣袖的运动。
                double eyeLine = Ease(y, 90, 180);
                double dx = (hips - origin) * ((-4 + eyeLine) * upper + 9 * side * wing);
                double dy = dip * upper + (hips - origin) * (1 + 3 * eyeLine) * upper;

                // 用当前裙宽反算原画坐标，锁定两侧花饰之间的区域，避免拉长裙边。
                double spread = side < 0 ? 40 : 27;
                double reach = Math.Clamp((dist - 34) / (65 + spread * hem), 0, 1);
                double fold = Ease(y, 280, 328) * reach * (1 - train);
                dx += side * spread * fold * (hem - origin);
                dy -= 10 * fold * (hem - origin);
                dx += cuff * ((side < 0 ? -10 : 4) * (sleeves - origin) - dx);
                dy += cuff * (6 * (sleeves - origin) + dip * .42 - dy);
                dx += shoe * ((side < 0 ? -2 : -7) * (feet - origin) - dx);
                dy += shoe * (4 * (feet - origin) - dy);
                dx += train * (20 * (tail - origin) - dx);
                dy += train * (9 * (tail - origin) - dy);
                _joints[y / Grid, x / Grid] = (-dx, -dy);
            }
        }

        // 交接区外只采样一张原画。
        const double rim = .555, palmLead = .038, lapDelay = .035, feather = .013;
        const int waist = 248;
        if (progress < rim - palmLead - feather || progress >= rim + lapDelay + feather)
        {
            bool useSeat = progress >= rim;
            Align(useSeat);
            Sample(useSeat ? _eyes : _pose, 0, W, 0, H, false);
            _frame.WritePixels(new Int32Rect(0, 0, W, H), _output, W * 4, 0);
            return _frame;
        }
        _rising ??= new uint[(H - waist) * W];
        Align(false);
        Sample(_pose, 0, W, progress < rim ? 0 : waist, H, false);
        Array.Copy(_output, waist * W, _rising, 0, _rising.Length);
        Align(true);
        Sample(_eyes, 0, W, progress < rim ? waist : 0, H, false);
        for (int y = waist; y < H; y++)
        {
            // 整圈外沿同时换姿，避免从中间横切头发、裙角或尾巴。
            double lap = Ease(y, 290, 363);
            for (int i = y * W; i < (y + 1) * W; i++)
            {
                uint standing = _rising[i - waist * W], sitting = _output[i];
                if (Math.Min(standing, sitting) < 0xf0000000)
                {
                    if (progress < rim) _output[i] = standing;
                    continue;
                }
                // 掌心先接触，前裙沿膝盖展开。只在关节周围柔化接缝，外沿不参与叠化。
                int x = i % W;
                double palm = Zone(x, y, x < 186 ? 124 : 251, 308, 46, 45);
                double panel = Zone(x, y, 186, 341, 77, 54) * lap;
                double contact = rim + lapDelay * panel - palmLead * palm;
                double soft = feather * Ease(Math.Abs(contact - rim), 0, .009);
                if (progress < contact - soft) _output[i] = standing;
                else if (progress < contact + soft)
                    _output[i] = Blend(standing, sitting, (int)(256 * Ease(progress, contact - soft, contact + soft)));
            }
        }
        _frame.WritePixels(new Int32Rect(0, 0, W, H), _output, W * 4, 0);
        return _frame;
    }

    internal ImageSource Daily(BitmapSource original, BitmapSource halfEyes, BitmapSource closedEyes, DailyPose pose)
    {
        if (_front == null) Bind(original, halfEyes);
        if (!SetPose(_front!, closedEyes)) return original;
        double t = pose.Seconds, weight = pose.Strength;
        double tilt = 0, turn = 0, nod = 0, eyes = 0, wing = 0, tail = 0, arms = 0, lag = 0;
        switch (pose.Kind)
        {
            case DailyGesture.TailPeek:
                // 尾尖先动，视线追过去。回头以后尾尖还有一次很小的摆动。
                tail = Pulse(t, .43, 1.93, .90) * (15 + 6 * Math.Sin(6.9 * t));
                turn = Pulse(t - .25, .55, 1.65, .65);
                tilt = turn * .145;
                nod = Pulse(t - .38, .46, 1.55, .54) * 10;
                lag = Pulse(t - .47, .42, 1.72, .62);
                eyes = Pulse(t - 2.12, .085, .12, .12);
                wing = -5 * lag;
                break;
            case DailyGesture.WingStretch:
                // 准备、两次振翅、松肩。振幅逐次减小。
                double spread = Pulse(t - .22, .54, 1.38, .68);
                wing = -6 * Pulse(t, .20, .25, .23) + spread * (27 + 9 * Math.Cos((t - .76) * 8.8))
                    - 3 * Pulse(t - 2.13, .14, .15, .25);
                arms = Pulse(t - .19, .64, 1.29, .78);
                nod = 5 * Pulse(t, .22, .24, .25) - 9 * arms;
                eyes = Pulse(t - .27, .20, 1.17, .23);
                lag = Pulse(t - .44, .52, 1.32, .70);
                tail = -5 * lag;
                break;
            case DailyGesture.DrowsyNod:
                // 两次点头，第二次更深，惊醒时轻轻回弹。
                double first = Pulse(t, .83, .90, .39);
                double second = Pulse(t - 1.12, 1.00, 1.34, .32);
                double wake = Pulse(t - 2.62, .20, .22, .51);
                eyes = Math.Max(Pulse(t - .12, .50, 1.07, .30), Pulse(t - 1.39, .30, 1.06, .13));
                tilt = .067 * first - .135 * second + .036 * wake;
                nod = 12 * first + 21 * second - 6 * wake;
                lag = Pulse(t - 1.34, .96, 1.2, .52);
                wing = -8 * lag + 8 * wake;
                tail = 5 * Pulse(t - 2.76, .27, .30, .44);
                break;
        }

        double angle = tilt * weight, cos = Math.Cos(angle), sin = Math.Sin(angle);
        double down = nod * weight, side = turn * weight;
        double shoulder = (nod * .29 - arms * 3) * weight;
        double rootX = side * 3;

        // 头颈、后发、肩、双袖、裙摆的运动权重逐层衰减，保持鞋跟和裙底固定。
        for (int y = 0; y <= H; y += Grid)
        for (int x = 0; x <= W; x += Grid)
        {
            double head = Ease(y, 252, 202);
            double hair = Zone(x, y, x < 186 ? 101 : 275, 232, 46, 69);
            double dir = x < 186 ? -1 : 1;
            double sleeve = Zone(x, y, dir < 0 ? 129 : 246, 297, 41, 48);
            double chest = Ease(y, 361, 237);
            double u = x - 186 - 11 * side, v = y - 224 - down;
            double dx = (186 + cos * u + sin * v - x) * head - rootX * (1 - head) * chest
                + side * head * (x - 186) * .065 + (turn - lag) * 5 * hair * weight
                - dir * 8 * arms * weight * sleeve;
            double dy = (224 - sin * u + cos * v - y) * head - shoulder * (1 - head) * chest
                + 4 * arms * weight * sleeve + 3 * hair * (turn - lag) * weight;
            _joints[y / Grid, x / Grid] = (dx, dy);
        }

        for (int y = 170; y < 215; y++)
        for (int x = 126; x < 242; x++)
        {
            int i = y * W + x;
            double mask = Ease(y, 173, 182) * Ease(y, 210, 201) * Ease(x, 129, 139) * Ease(x, 237, 228);
            double iris = Zone(x, y, x < 186 ? 158 : 214, 192, 17, 14) * side;
            int src = i - (int)Math.Round(3 * iris) - W * (int)Math.Round(2 * iris);
            double lid = eyes * weight;
            uint expression = lid > .69 ? _eyes[i] : lid > .21 ? _halfEyes[i] : _pose[src];
            _texture[i] = Blend(_pose[src], expression, (int)(256 * mask));
        }
        Sample(_texture, 0, W, 0, H, false);
        DrawAppendages(wing * weight, tail * weight);
        _frame.WritePixels(new Int32Rect(0, 0, W, H), _output, W * 4, 0);
        return _frame;
    }
}
