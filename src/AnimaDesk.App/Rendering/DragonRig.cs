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
    private const string Tail = "M235,370 Q252,373 271,355 L266,348 Q284,346 287,332 L265,305 L258,300 L265,287 L272,277 Q280,263 294,279 Q304,270 315,282 L345,319 L325,383 L274,400 L235,386 Z";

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
        PrepareSleeves(pixels, Cut);
    }

    // 父节点固定在躯干上，向翼尖和尾尖逐渐增加转动权重。仅重绘各自的包围盒。
    private void DrawAppendages(double wing, double bend, TailPose tail, bool leftOnly)
    {
        Array.Copy(_joints, _parent, _joints.Length);
        BindWing(true, wing, bend);
        BindWing(false, leftOnly ? 0 : wing, leftOnly ? 0 : bend);

        BindTail(tail);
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
        double bend = Pulse(progress - .08, .36, .42, .42);

        // 脸的位置差随坐姿画稿而变（空手坐姿与两张设计稿的脸彼此相差 2～6 像素），
        // 直接从两张图的眼线墨迹重心量取，上下分段交接时五官不会突然平移；墨迹不足时沿用旧画稿标定值。
        (double X, double Y) EyeInkCenter(uint[] pixels)
        {
            double total = 0, mx = 0, my = 0;
            for (int y = 174; y < 218; y++)
            for (int x = 128; x < 240; x++)
            {
                double ink = Math.Max(0, 135 - (int)((pixels[y * W + x] >> 8) & 255));
                total += ink;
                mx += ink * x;
                my += ink * y;
            }
            return total > 0 ? (mx / total, my / total) : (double.NaN, double.NaN);
        }
        var standEyes = EyeInkCenter(_pose);
        var seatEyes = EyeInkCenter(_eyes);
        double faceX = -3, faceY = 4;
        if (!double.IsNaN(standEyes.X) && !double.IsNaN(seatEyes.X))
        {
            faceX = Math.Clamp(seatEyes.X - standEyes.X, -12, 12);
            faceY = Math.Clamp(seatEyes.Y - standEyes.Y, -4, 14);
        }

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
                // 头顶与眼睛的错位沿脸的高度向下过渡，肩以下再逐渐接入翅膀和衣袖的运动。
                double eyeLine = Ease(y, 90, 180);
                double dx = (hips - origin) * ((faceX - 1 + eyeLine) * upper + 9 * side * wing);
                double dy = dip * upper + (hips - origin) * (1 + (faceY - 1) * eyeLine) * upper;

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
                // 屈膝时膝盖相向，鞋尖略微外分。手先向下撑，再把裙摆向两侧带开。
                double knee = Zone(x, y, side < 0 ? 167 : 204, 348, 28, 34);
                dx += side * bend * (2 * shoe - 4 * knee + 3 * cuff);
                dy += bend * (3 * knee + 3 * cuff);
                dx += train * (20 * (tail - origin) - dx);
                dy += train * (9 * (tail - origin) - dy);
                _joints[y / Grid, x / Grid] = (-dx, -dy);
            }
        }

        // 按落手、屈膝、下摆落定的次序交接图层。上下行沿同一进度反向取样。
        const double rim = .555;
        const int waist = 246;
        if (progress < .33 || progress >= .80)
        {
            bool useSeat = progress >= rim;
            Align(useSeat);
            Sample(useSeat ? _eyes : _pose, 0, W, 0, H, false);
        }
        else
        {
            _rising ??= new uint[(H - waist) * W];
            Align(false);
            Sample(_pose, 0, W, progress < rim ? 0 : waist, H, false);
            Array.Copy(_output, waist * W, _rising, 0, _rising.Length);
            Align(true);
            Sample(_eyes, 0, W, progress < rim ? waist : 0, H, false);
            for (int y = waist; y < H; y++)
            {
                double drop = Math.Clamp((y - 285) / 112.0, 0, 1);
                double lap = Ease(y, 288, 322) * Ease(y, 380, 356);
                for (int x = 0; x < W; x++)
                {
                    int i = y * W + x;
                    uint standing = _rising[i - waist * W], sitting = _output[i];
                    if (standing == sitting) continue;
                    double palm = Zone(x, y, x < 186 ? 124 : 251, 308, 49, 42);
                    double panel = lap * Ease(Math.Abs(x - 184), 64, 22);
                    // 袖口先稳住。从大腿上方向下逐行放开裙面，最后是身后的尾尖。
                    double contact = .456 + .183 * drop + .067 * Ease(x, 208, 322)
                        - .076 * palm + panel * (.0018 * (y - 329) + .036);
                    // 两侧是上提的裙角。让下缘先收，避免先换上半部而在下方留下孤立的描边。
                    double edge = Ease(Math.Abs(x - 184), 40, 75) * Ease(y, 308, 345);
                    contact += edge * (.65 - .14 * drop + .06 * Ease(x, 226, 313) - contact);
                    double curl = Ease(y, 319, 353) * Ease(x, 215, 241);
                    // 沿尾尖的斜弧逐步露出裙底的空隙，避免垂直截断尾巴。
                    double arc = Math.Clamp((x - 242 + .73 * (y - 367) - .065 * (y - 367) * (y - 367)) / 95, 0, 1);
                    contact += curl * (.478 + .19 * arc - contact);
                    double soft = Math.Min(standing, sitting) < 0xf0000000 ? .006 : .034;
                    if (progress <= contact - soft) _output[i] = standing;
                    else if (progress < contact + soft)
                        _output[i] = Blend(standing, sitting, (int)(256 * Ease(progress, contact - soft, contact + soft)));
                }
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
        double gaze = 0, tilt = 0, turn = 0, nod = 0, eyes = 0, wing = 0, bend = 0, arms = 0, lag = 0;
        switch (pose.Kind)
        {
            case DailyGesture.SlowBlink:
                eyes = Pulse(t - .18, .39, .64, .57);
                nod = 2 * Pulse(t - .09, .58, .77, .67);
                break;
            case DailyGesture.HeadTilt:
                gaze = -Pulse(t - .07, .22, 1.15, .38);
                turn = -.42 * Pulse(t - .18, .54, 1.08, .55);
                tilt = -.115 * Pulse(t - .2, .54, 1.11, .55);
                nod = -3 * Pulse(t - .23, .51, .87, .6);
                eyes = Pulse(t - 1.42, .10, .14, .18);
                break;
            case DailyGesture.ShyGlance:
                gaze = Pulse(t - .04, .18, .78, .21) - .6 * Pulse(t - 1.06, .17, .33, .31);
                turn = .56 * Pulse(t - .19, .4, .94, .48);
                tilt = .048 * turn;
                nod = 5 * Pulse(t - .87, .4, .56, .56);
                eyes = Pulse(t - .92, .11, .19, .22);
                break;
            case DailyGesture.WeightShift:
                tilt = -.045 * Pulse(t - .17, .52, 1.52, .65);
                nod = 3.5 * Pulse(t, .25, .28, .38);
                eyes = Pulse(t - .33, .095, .13, .15);
                break;
            case DailyGesture.CuffTidy:
                nod = 10 * Pulse(t - .16, .51, 2.04, .7);
                gaze = .6 * Pulse(t, .28, 2.38, .39);
                tilt = .066 * Pulse(t - .49, .46, 1.62, .63);
                eyes = Pulse(t - 2.35, .095, .13, .21);
                break;
            case DailyGesture.BodyStretch:
                arms = Pulse(t - .26, .82, 1.77, .94);
                nod = 6 * Pulse(t, .25, .33, .33) - 8 * arms;
                eyes = Pulse(t - .17, .29, 2.02, .4);
                wing = 12 * Pulse(t - .3, .74, 1.62, .94);
                bend = 7 * Pulse(t - .43, .74, 1.62, .94);
                break;
            case DailyGesture.EyeRub:
                eyes = Pulse(t - .32, .37, 1.98, .33);
                nod = 8 * Pulse(t - .27, .52, 1.92, .56);
                tilt = -.063 * Pulse(t - .36, .55, 1.66, .6);
                break;
            case DailyGesture.WingFlick:
                static double Flick(double time) => 17 * Pulse(time - .09, .2, .24, .27)
                    + 9 * Pulse(time - .6, .17, .19, .29);
                wing = Flick(t);
                bend = .68 * Flick(t - .095);
                break;
            case DailyGesture.TailPeek:
                // 尾巴先松开，视线稍后追过去。
                gaze = Pulse(t - .11, .17, 1.85, .37);
                turn = Pulse(t - .25, .55, 1.65, .65);
                tilt = turn * .145;
                nod = Pulse(t - .38, .46, 1.55, .54) * 10;
                lag = Pulse(t - .47, .42, 1.72, .62);
                eyes = Pulse(t - 2.12, .085, .12, .12) + Pulse(t - 2.40, .075, .1, .14);
                wing = -5 * lag;
                break;
            case DailyGesture.WingStretch:
                // 翼尖比肩关节晚 80 毫秒，连点收势时两段共用动作权重。
                wing = .74 * StretchAngle(t);
                bend = .58 * StretchAngle(t - .08);
                arms = Pulse(t - .19, .64, 1.29, .78);
                nod = 5 * Pulse(t, .22, .24, .25) - 9 * arms;
                eyes = Pulse(t - .27, .20, 1.17, .23);
                break;
            case DailyGesture.HappyHop:
                // 开心小跳：随起跳双翼展开轻扇（翼尖慢半拍），手臂抬起、腾空闭眼、落地轻点头。
                wing = HopWing(t);
                bend = .62 * HopWing(t - .07);
                arms = DailyPose.Window(t, .14, .26, .56, .92);
                nod = 3 * DailyPose.Window(t, 0, .14, .16, .22) - 5 * DailyPose.Window(t, .18, .26, .30, .44)
                    + 6 * DailyPose.Window(t, .62, .69, .72, .96);
                tilt = .055 * DailyPose.HopAirAt(t);
                eyes = DailyPose.Window(t, .27, .37, .43, .55);
                break;
            case DailyGesture.Greet:
            {
                // 挥手打招呼：头随抬臂微微侧倾，翼尾跟着轻动，招呼两拍后点头收势。
                double raise = DailyPose.GreetRaise(t), envelope = DailyPose.GreetEnvelope(t);
                double beat = DailyPose.GreetPhase(t);
                tilt = .052 * raise + .010 * envelope * Math.Sin(beat - .6);
                nod = -2.2 * raise + .9 * envelope * Math.Sin(2 * beat);
                wing = 3.2 * raise + 1.3 * DailyPose.GreetSwing(t);
                bend = .55 * wing;
                eyes = 0;
                break;
            }
            case DailyGesture.Droop:
            {
                // 垂翅委屈：翅膀下垂、低头半垂眼，身子轻轻左右摇两下，随后自己缓过来。
                double droop = DailyPose.DroopEnvelope(t);
                nod = 7.5 * droop;
                tilt = -.045 * droop + .012 * DailyPose.DroopSway(t);
                eyes = .30 * droop;
                wing = -11 * droop;
                bend = -5.5 * droop;
                break;
            }
            case DailyGesture.Notice:
            {
                // 新消息提醒预演：先挺一下并轻抖翅膀，再歪头看向一侧轻点两下头，最后回正并在收势时轻眨一下。
                double perk = DailyPose.NoticePerk(t), tiltEnv = DailyPose.NoticeTilt(t);
                double beat = DailyPose.NoticeBeat(t);
                gaze = .85 * tiltEnv;
                turn = .40 * tiltEnv;
                tilt = .085 * tiltEnv + .012 * perk;
                nod = -3.6 * perk + 2.6 * beat;
                eyes = .30 * DailyPose.Window(t, .06, .12, .16, .26)
                    + .22 * DailyPose.Window(t, 1.72, 1.82, 1.88, 1.98);
                wing = 8.5 * DailyPose.Window(t, .02, .12, .26, .48)
                    + 3.0 * DailyPose.Window(t, .66, .78, 1.28, 1.42);
                bend = .8 * wing;
                break;
            }
            case DailyGesture.Think:
            {
                // 托腮思考：右手托住右脸颊，头歪向手心并轻轻左右晃，眼睛往右上方想事情，
                // 停留时慢眨两次；2.2 秒想起什么似地抬眼抬头，放手前再轻点一下头收束。
                double raise = DailyPose.ThinkRaise(t), env = DailyPose.ThinkEnvelope(t), rock = DailyPose.ThinkRock(t);
                double aha = DailyPose.ThinkAha(t);
                // 眼睛先望向斜上方（画面左上），思忖一会儿再慢慢飘回中间偏右，像在琢磨什么。
                gaze = (-.85 + .95 * DailyPose.Window(t, 1.42, 1.64, 1.76, 2.00)) * env;
                turn = .28 * env;
                tilt = .126 * raise + .021 * rock - .034 * aha;
                nod = -2.0 * raise + 2.2 * env - 3.0 * aha + 2.4 * DailyPose.Window(t, 2.74, 2.88, 2.92, 3.06);
                eyes = .9 * (DailyPose.Window(t, 1.06, 1.13, 1.15, 1.23)
                    + DailyPose.Window(t, 1.94, 2.01, 2.03, 2.11));
                wing = 2.4 * env + 1.0 * rock + 2.6 * aha;
                bend = .6 * wing;
                break;
            }
            case DailyGesture.Review:
            {
                // 左右张望：先挺一下，视线先走、头跟着望向一侧，再慢慢扫到另一侧，身体重心和尾巴随转头偏移。
                double left = DailyPose.ReviewLeft(t), right = DailyPose.ReviewRight(t), perk = DailyPose.ReviewPerk(t);
                double eyeLeft = DailyPose.Window(t, 0, .40, 1.58, 2.02);
                double eyeRight = DailyPose.Window(t, 1.58, 2.02, 3.22, 3.82);
                gaze = -eyeLeft + eyeRight;
                turn = -1.05 * left + 1.05 * right;
                tilt = -.068 * left + .070 * right + .012 * perk;
                nod = -3.0 * perk + 2.4 * DailyPose.Window(t, 3.66, 3.82, 3.88, 4.06);
                eyes = .9 * (DailyPose.Window(t, 2.58, 2.65, 2.67, 2.76)
                    + DailyPose.Window(t, 4.14, 4.21, 4.23, 4.32));
                wing = 2.6 * perk + 4.0 * Math.Max(left, right);
                bend = .7 * wing;
                break;
            }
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
                break;
        }

        var hair = HairMotion.At(pose);
        var body = BodyMotion.At(pose);
        double angle = tilt * weight, cos = Math.Cos(angle), sin = Math.Sin(angle);
        double down = nod * weight, side = turn * weight;
        double shoulder = (nod * .29 - arms * 3) * weight;
        double rootX = side * 3;

        // 头颈、后发、肩、双袖、裙摆的运动权重逐层衰减，保持鞋跟和裙底固定。
        for (int y = 0; y <= H; y += Grid)
        for (int x = 0; x <= W; x += Grid)
        {
            double head = Ease(y, 252, 202);
            double dir = x < 186 ? -1 : 1;
            double sleeve = Zone(x, y, dir < 0 ? 129 : 246, 297, 41, 48);
            double chest = Ease(y, 361, 237);
            double u = x - 186 - 11 * side, v = y - 224 - down;
            double dx = (186 + cos * u + sin * v - x) * head - rootX * (1 - head) * chest
                + side * head * (x - 186) * .065
                - dir * 8 * arms * weight * sleeve;
            double dy = (224 - sin * u + cos * v - y) * head - shoulder * (1 - head) * chest
                + 4 * arms * weight * sleeve;
            hair.Apply(x, y, ref dx, ref dy);
            body.Apply(x, y, ref dx, ref dy);
            _joints[y / Grid, x / Grid] = (dx, dy);
        }

        Array.Copy(_pose, _texture, _pose.Length);
        Expression(eyes * weight, 3 * gaze * weight,
            pose.Kind == DailyGesture.Think ? -1.4 * DailyPose.ThinkEnvelope(t) * weight
                : (pose.Kind is DailyGesture.TailPeek or DailyGesture.CuffTidy ? 2 : -.65) * gaze * weight);
        DressArms(body);
        Sample(_texture, 0, W, 0, H, false);
        DrawAppendages(wing * weight, bend * weight, TailPose.For(pose), pose.Kind == DailyGesture.WingFlick);
        _frame.WritePixels(new Int32Rect(0, 0, W, H), _output, W * 4, 0);
        return _frame;
    }

    // 起跳后双翼张开并轻扇：腾空时振幅最大，落地自动收回。
    private static double HopWing(double time) =>
        (12 + 6 * Math.Cos((time - .18) * 30.0)) * DailyPose.HopAirAt(time);
}
