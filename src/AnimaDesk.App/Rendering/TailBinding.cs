using AnimaDesk.Core.Logic;

namespace AnimaDesk.App.Rendering;

internal sealed partial class PoseRenderer
{
    // 局部转角用同一条时间线采样，帧率变化或中途收势不会产生未消耗的惯性。
    private readonly record struct TailPose(double Root, double Middle, double Tip, double Drag)
    {
        public static TailPose For(DailyPose pose)
        {
            double t = pose.Seconds;
            double Drive(double time) => pose.Kind switch
            {
                DailyGesture.TailPeek => Pulse(time, .52, 1.73, .79) *
                    (.84 + .16 * Math.Cos((time - .56) * 6.2)),
                DailyGesture.TailSway => .62 * Pulse(time, .56, .68, .59) +
                    .34 * Pulse(time - 1.12, .44, .49, .54),
                DailyGesture.WingStretch => -.18 * Pulse(time - .44, .52, 1.20, .56),
                DailyGesture.DrowsyNod => .20 * Pulse(time - 2.68, .24, .30, .36),
                DailyGesture.HappyHop => .55 * DailyPose.Window(time, .16, .32, .46, .72),
                DailyGesture.Greet => .22 * DailyPose.GreetRaise(time) + .12 * DailyPose.GreetSwing(time),
                DailyGesture.Droop => -.30 * DailyPose.DroopEnvelope(time),
                DailyGesture.Notice => .30 * DailyPose.NoticeTilt(time) + .10 * DailyPose.NoticeBeat(time),
                DailyGesture.Think => .16 * DailyPose.ThinkEnvelope(time) + .30 * DailyPose.ThinkRock(time),
                DailyGesture.Review => .46 * (DailyPose.ReviewRight(time) - DailyPose.ReviewLeft(time)),
                _ => 0
            };
            double root = Drive(t);
            double middle = Drive(t - .09);
            double tip = Drive(t - .18);
            double settle = pose.Kind == DailyGesture.TailPeek ? Pulse(t - 2.38, .21, .21, .36) : 0;
            return new TailPose(-13 * root * pose.Strength, (3 * root + 2 * middle) * pose.Strength,
                (4 * root + 3 * tip - 5 * settle) * pose.Strength, 6 * (root - tip) * pose.Strength);
        }
    }

    private void BindTail(TailPose pose)
    {
        var baseJoint = new Joint2D(285, 289, pose.Root);
        var middle = new Joint2D(304, 336, pose.Middle);
        var tip = new Joint2D(279, 367, pose.Tip);
        for (int y = 240; y <= 408; y += Grid)
        for (int x = 208; x <= 368; x += Grid)
        {
            var body = _parent[y / Grid, x / Grid];
            double px = x + body.X, py = y + body.Y;
            // 裙边后方没有完整原画。先固定袖口和裙边内侧，向外侧和回卷的尾尖逐渐放开。
            double side = Ease(px, 289, 327) * Ease(py, 284, 324);
            double curl = Ease(px, 276, 240);
            double free = side + (1 - side) * Ease(py, 358 - 18 * curl, 380 - 12 * curl);
            // 回卷处短暂保留先前的位置，避免尾根启动时把整条尾巴一起拖走。
            px += pose.Drag * free * Ease(px, 301, 249) * Ease(py, 340, 368);
            baseJoint.Unrotate(ref px, ref py, free);
            middle.Unrotate(ref px, ref py, free * Ease(py, 319, 365));
            tip.Unrotate(ref px, ref py, free * Ease(px, 300, 256) * Ease(py, 349, 371));
            _joints[y / Grid, x / Grid] = (px - x, py - y);
        }
        Sample(_tailLayer, 208, 368, 240, 408, true);
        // 裙边下面的接触带始终有尾巴遮挡。用原位鳞片补足移动后露出的部分，保留外轮廓透明度。
        for (int y = 346; y <= 371; y++)
        for (int x = y > 369 ? 250 : 235; x <= 283; x++)
        {
            int i = y * W + x;
            uint original = _pose[i] | _tailLayer[i];
            int alpha = (int)(original >> 24);
            int missing = alpha - (int)(_output[i] >> 24);
            if (missing > 0)
                _output[i] += Blend(0, original, missing * 256 / alpha);
        }
    }
}
