using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Logic;

// 位置用角色窗口左上角的物理坐标。提前扣除角色宽高，让走动和飞行共用同一片安全范围。
internal sealed class NearbyArea
{
    internal ScreenRect Screen { get; }
    internal ScreenRect Bounds { get; }
    internal double HomeLeft { get; }
    internal double HomeTop { get; }
    private int _walks;
    private double _awayMs;
    internal bool WantsHome => _awayMs >= 90_000;

    internal NearbyArea(ScreenRect screen, double left, double top, double width, double height)
    {
        Screen = screen;
        HomeLeft = Math.Clamp(left, screen.Left, Math.Max(screen.Left, screen.Right - width));
        HomeTop = Math.Clamp(top, screen.Top, Math.Max(screen.Top, screen.Bottom - height));
        double dx = Math.Max(0, screen.Width / 2 - width);
        double dy = Math.Max(0, screen.Height / 2 - height);
        double x = Math.Clamp(HomeLeft - dx / 2, screen.Left, Math.Max(screen.Left, screen.Right - width - dx));
        double y = Math.Clamp(HomeTop - dy / 2, screen.Top, Math.Max(screen.Top, screen.Bottom - height - dy));
        Bounds = new(x, y, x + dx, y + dy);
    }

    internal void Advance(double left, double top, double dtMs)
    {
        if (Math.Abs(left - HomeLeft) < .01 && Math.Abs(top - HomeTop) < .01)
            _awayMs = 0;
        else
            _awayMs += dtMs;
    }

    internal double WalkTo(double left, Random random)
    {
        if (Math.Abs(left - HomeLeft) >= 40 && (_walks >= 2 || random.NextDouble() < .45))
        {
            _walks = 0;
            return HomeLeft;
        }
        double distance = 160 + random.NextDouble() * 400;
        int direction = random.NextDouble() < .5 ? -1 : 1;
        double target = Math.Clamp(left + distance * direction, Bounds.Left, Bounds.Right);
        if (Math.Abs(target - left) < 80)
            target = Math.Clamp(left - distance * direction, Bounds.Left, Bounds.Right);
        if (Math.Abs(target - HomeLeft) < 40 && Math.Abs(left - HomeLeft) >= 40)
            target = HomeLeft;
        if (Math.Abs(target - left) >= 40) _walks++;
        return target;
    }
}
