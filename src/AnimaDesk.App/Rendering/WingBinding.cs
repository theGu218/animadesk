namespace AnimaDesk.App.Rendering;

internal sealed partial class PoseRenderer
{
    // 逆向采样时先撤销父关节转动，再在父关节的局部坐标中撤销子关节转动。
    // 每个关节每帧只计算一次三角函数，网格节点只需旋转和平滑加权。
    private readonly struct Joint2D(double x, double y, double degrees)
    {
        private readonly double _cosMinusOne = Math.Cos(degrees * Math.PI / 180) - 1;
        private readonly double _sin = Math.Sin(degrees * Math.PI / 180);

        public void Unrotate(ref double px, ref double py, double weight)
        {
            double u = px - x, v = py - y;
            px += weight * (u * _cosMinusOne + v * _sin);
            py += weight * (v * _cosMinusOne - u * _sin);
        }
    }

    private void BindWing(bool left, double lift, double bend)
    {
        // 画面左右的翼形并不对称，分别取翼根和翼膜骨节，压在头发下的边缘跟随身体。
        double direction = left ? 1 : -1;
        var shoulder = new Joint2D(left ? 102 : 280, 248, direction * lift);
        var elbow = new Joint2D(left ? 80 : 302, 251, direction * bend);
        double reach = Ease(lift, 0, 27) * (left ? 4 : 8);
        int minX = left ? 24 : 232, maxX = left ? 152 : 360;
        for (int y = 176; y <= 320; y += Grid)
        for (int x = minX; x <= maxX; x += Grid)
        {
            var body = _parent[y / Grid, x / Grid];
            double px = x + body.X, py = y + body.Y;
            double weight = left ? Ease(px, 102, 69) : Ease(px, 287, 322);
            px += direction * reach * weight;
            shoulder.Unrotate(ref px, ref py, weight);
            elbow.Unrotate(ref px, ref py, left ? Ease(px, 91, 66) : Ease(px, 300, 321));
            _joints[y / Grid, x / Grid] = (px - x, py - y);
        }
        Sample(_wingLayer, minX, maxX, 176, 320, true);
    }

    private static double StretchAngle(double t)
    {
        double spread = Pulse(t - .22, .54, 1.38, .68);
        return -6 * Pulse(t, .20, .25, .23) + spread * (27 + 9 * Math.Cos((t - .76) * 8.8))
            - 3 * Pulse(t - 2.13, .14, .15, .25);
    }
}
