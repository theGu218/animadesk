using AnimaDesk.Core.Logic;

namespace AnimaDesk.App.Rendering;

internal sealed partial class PoseRenderer
{
    // 在头部局部坐标内分四片。保留发束下的原画，刘海权重在睫毛上方归零。
    private readonly record struct HairMotion(double Fringe, double Side, double Back, double Curl)
    {
        public static HairMotion At(DailyPose pose)
        {
            double Drive(double t) => pose.Kind switch
            {
                DailyGesture.HeadTilt => -Pulse(t - .2, .54, 1.11, .55),
                DailyGesture.ShyGlance => .52 * Pulse(t - .19, .4, .94, .48),
                DailyGesture.TailPeek => Pulse(t - .25, .55, 1.65, .65),
                DailyGesture.HappyHop => .5 * DailyPose.Window(t, .14, .34, .46, .76),
                DailyGesture.Greet => .22 * DailyPose.GreetRaise(t),
                DailyGesture.Droop => .28 * DailyPose.DroopEnvelope(t),
                DailyGesture.Notice => .28 * DailyPose.NoticeTilt(t),
                DailyGesture.Think => .20 * DailyPose.ThinkEnvelope(t) + .06 * DailyPose.ThinkRock(t),
                DailyGesture.Review => .42 * (DailyPose.ReviewRight(t) - DailyPose.ReviewLeft(t)),
                DailyGesture.WingStretch => -.55 * Pulse(t - .19, .64, 1.29, .78),
                DailyGesture.DrowsyNod => .45 * Pulse(t, .83, .90, .39) -
                    .9 * Pulse(t - 1.12, 1, 1.34, .32) + .3 * Pulse(t - 2.62, .20, .22, .51),
                _ => 0
            };
            double t = pose.Seconds, now = Drive(t);
            double Lag(double delay) => (now - Drive(t - delay)) * pose.Strength;
            double shortLag = Lag(.09), sideLag = Lag(.17), longLag = Lag(.24);
            return new(shortLag, sideLag, longLag, 2.1 * sideLag - 1.1 * longLag);
        }

        public void Apply(double x, double y, ref double dx, ref double dy)
        {
            double u = x + dx, v = y + dy;
            if (u is >= 132 and <= 236 && v is >= 174 and <= 209) return;
            double side = u < 186 ? -1 : 1;
            double curl = Zone(u, v, 185, 55, 37, 29) * Curl;
            double bangs = Zone(u, v, 187, 157, 44, 21) * Fringe;
            double lockWeight = Zone(u, v, 186 + side * 75, 233, 32, 58) * Side;
            double back = Zone(u, v, 186 + side * 100, 219, 42, 74) * Back;
            dx += 10 * curl + 4 * bangs + 6 * lockWeight + 5 * back;
            dy += 3 * curl + 1.4 * bangs + side * (3 * lockWeight + 2 * back);
        }
    }
}
