using AnimaDesk.Core.Logic;

namespace AnimaDesk.App.Rendering;

internal sealed partial class PoseRenderer
{
    private readonly record struct BodyMotion(double Weight, double Hem, double SideHem, double Lift,
        double Left, double Right, double Wrist, double Shorten, double RightWrist, double RightShorten)
    {
        public static BodyMotion At(DailyPose pose)
        {
            double t = pose.Seconds, w = pose.Strength;
            double left = 0, right = 0, wrist = 0, shorten = 0, rightWrist = 0, rightShorten = 0;
            double Shift(double s) => pose.Kind switch
            {
                DailyGesture.WeightShift => -8.5 * Pulse(s, .71, 1.79, .76),
                DailyGesture.CuffTidy => 2 * Pulse(s, .5, 2, .75),
                DailyGesture.EyeRub => -3 * Pulse(s, .57, 2.03, .66),
                DailyGesture.Think => -1.6 * DailyPose.ThinkEnvelope(s),
                DailyGesture.Review => -6.5 * DailyPose.ReviewLeft(s) + 6.5 * DailyPose.ReviewRight(s),
                _ => 0
            };
            double Stretch(double s) => pose.Kind == DailyGesture.BodyStretch ?
                Pulse(s - .21, .9, 1.92, .96) : 0;
            switch (pose.Kind)
            {
                case DailyGesture.CuffTidy:
                    double tidy = Pulse(t - .45, .58, 1.67, .76);
                    right = 47 * Pulse(t - .12, .61, 2.22, .72);
                    left = -76 * tidy;
                    wrist = 6 * Math.Sin(11 * (t - 1)) * Pulse(t - .98, .18, .94, .2);
                    shorten = .10 * tidy;
                    break;
                case DailyGesture.BodyStretch:
                    left = 91 * Stretch(t);
                    right = -86 * Stretch(t - .12);
                    wrist = 3.5 * Math.Sin(6 * t) * Stretch(t);
                    break;
                case DailyGesture.HappyHop:
                    double hop = DailyPose.Window(t, .14, .26, .56, .92);
                    left = 46 * hop;
                    right = -42 * DailyPose.Window(t, .14, .26, .62, .98);
                    break;
                case DailyGesture.Greet:
                    // 右臂向外上方抬到头侧（右袖负角才是外抬），以肩为轴轻摆，袖口/手腕比肩慢半拍。
                    right = -(122 * DailyPose.GreetRaise(t) + 15 * DailyPose.GreetSwing(t));
                    rightWrist = 18 * DailyPose.GreetWrist(t);
                    break;
                case DailyGesture.Droop:
                    // 垂翅委屈时双手垂得更靠里一点，肩线下塌。
                    double droop = DailyPose.DroopEnvelope(t);
                    left = -6 * droop;
                    right = 6 * droop;
                    shorten = .035 * droop;
                    break;
                case DailyGesture.EyeRub:
                    double raise = Pulse(t - .12, .82, 1.93, .89);
                    left = 159 * raise;
                    wrist = 4.5 * Math.Sin((t - .93) * 12) * Pulse(t - .93, .19, 1.04, .18);
                    shorten = .16 * raise + .26 * Math.Sin(Math.PI * raise);
                    break;
                case DailyGesture.Think:
                {
                    // 像托腮那样：右臂绕到身前把右手送到下巴下方托住（缩短袖管让手够到下巴），
                    // 左臂横到身前腰间，垫在右肘下方。
                    double think = DailyPose.ThinkRaise(t), env = DailyPose.ThinkEnvelope(t);
                    right = -(182 * think + 1.5 * DailyPose.ThinkRock(t));
                    rightWrist = 14 * think;
                    rightShorten = .28 * think;
                    left = -86 * env;
                    wrist = -8 * env;
                    break;
                }
            }
            return new(Shift(t) * w, Shift(t - .11) * w, Shift(t - .21) * w,
                Stretch(t - .19) * w, left * w, right * w, wrist * w, shorten * w, rightWrist * w,
                rightShorten * w);
        }

        public void Apply(double x, double y, ref double dx, ref double dy)
        {
            // 腰先带动重心，前片和两侧花边依次跟上。脚踝以下锁在站姿。
            double torso = Ease(y, 359, 285);
            double train = Ease(Math.Abs(x - 186), 16, 70);
            double skirt = (1 - torso) * Ease(y, 376, 339);
            dx -= Weight * torso + skirt * (Hem + (SideHem - Hem) * train);
            dx -= Math.Sign(x - 186) * 3.5 * Lift * skirt * train;
            dy += 4 * Lift * Ease(y, 372, 271) - Weight * (x - 186) * .004 * Ease(y, 344, 260);
        }
    }

    private readonly uint[] _leftSleeve = new uint[W * H], _rightSleeve = new uint[W * H];
    private uint[]? _dress;

    private void PrepareSleeves(uint[] body, Action<string, uint[]> cut)
    {
        // 肩带与腰花始终留在身上，袖口和手一起绕肘部旋转。
        cut("M148,254 Q146,244 164,248 Q168,250 166,266 Q155,267 155,280 L150,307 " +
            "L137,312 L130,315 L122,311 L117,302 Q108,296 118,286 L144,261 Q143,257 148,254 Z", _leftSleeve);
        cut("M213,249 Q224,242 228,254 Q234,255 233,261 L260,285 Q271,294 260,303 " +
            "L253,312 L247,315 L228,308 L222,282 Q221,269 211,266 Z", _rightSleeve);
        // 背手检查首格露出了裙侧和后发，按两朵腰花的间距配准。避开背手图中从腰侧探出的指尖。
        _dress = body;
        if (dressReference == null) { _dress = null; return; }
        var texture = new uint[W * H];
        new System.Windows.Media.Imaging.FormatConvertedBitmap(dressReference,
            System.Windows.Media.PixelFormats.Pbgra32, null, 0).CopyPixels(texture, W * 4, 0);
        for (int y = 240; y < 320; y++)
        for (int x = 100; x < 280; x++)
        {
            int i = y * W + x;
            if ((_leftSleeve[i] | _rightSleeve[i]) == 0) continue;
            double u = 191 + 1.14 * (x - 188);
            double v = y - 3;
            double distance = Math.Abs(u - 191);
            if (distance is > 31 and < 44 && v is > 262 and < 284)
                u += Math.Sign(u - 191) * 15;
            body[i] = SamplePixel(texture, u, v);
        }
    }

    private void DressArms(BodyMotion motion)
    {
        if (_dress == null || (motion.Left == 0 && motion.Right == 0)) return;
        Array.Copy(_dress, 240 * W, _texture, 240 * W, 80 * W);
        DrawSleeve(_rightSleeve, 220, motion.Right, motion.RightWrist, motion.RightShorten);
        DrawSleeve(_leftSleeve, 156, motion.Left, motion.Wrist, motion.Shorten);
    }

    private void DrawSleeve(uint[] sleeve, int pivot, double angle, double wrist, double shorten)
    {
        var elbow = new Joint2D(pivot, 254, angle);
        var cuff = new Joint2D(pivot < 186 ? 137 : 239, 290, wrist);
        for (int y = 175; y < 331; y++)
        for (int x = pivot - 78; x <= pivot + 78; x++)
        {
            double u = x, v = y;
            elbow.Unrotate(ref u, ref v, 1);
            u = pivot + (u - pivot) / (1 - shorten);
            v = 254 + (v - 254) / (1 - shorten);
            if (Math.Abs(u - pivot) > 55 || v < 240 || v > 322) continue;
            cuff.Unrotate(ref u, ref v, Ease(v, 274, 300));
            uint color = SamplePixel(sleeve, u, v);
            int alpha = (int)(color >> 24);
            if (alpha == 0) continue;
            int i = y * W + x;
            _texture[i] = color + Blend(_texture[i], 0, alpha + 1);
        }
    }
}
