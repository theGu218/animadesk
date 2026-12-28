using System.Runtime.InteropServices;
using AnimaDesk.Core.Models;
using Screen = System.Windows.Forms.Screen;

namespace AnimaDesk.App.Native;

/// <summary>在主线程按物理像素采集桌面。复用裁切缓冲区，已返回的快照保持独立。</summary>
internal sealed class DesktopSurfaceProvider
{
    private const int MinVisibleWidth = 160;
    private readonly char[] _classBuffer = new char[256];
    private readonly List<ScreenRect> _occluders = new();
    private readonly List<(double Left, double Right)> _segments = new();

    private delegate bool EnumWindowsProc(nint hwnd, nint param);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint param);

    public WorldSnapshot Capture(nint selfHwnd, double requiredHeight)
    {
        var screens = Screen.AllScreens;
        var areas = new ScreenRect[screens.Length];
        var surfaces = new List<PerchSurface>(screens.Length + 8);
        for (int i = 0; i < screens.Length; i++)
        {
            var area = screens[i].WorkingArea;
            areas[i] = new ScreenRect(area.Left, area.Top, area.Right, area.Bottom);
            surfaces.Add(new PerchSurface(-(i + 1), SurfaceKind.TaskbarFloor, area.Left, area.Right, area.Bottom));
        }

        _occluders.Clear();
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == selfHwnd ||
                !Win32WindowHelper.TryGetDesktopFrame(hwnd, _classBuffer, out var rect, out bool canPerch))
                return true;

            // 从前向后枚举。最大化窗口、小弹窗等即使自身不能落脚，也要参与后续遮挡。
            if (canPerch && rect.Width >= 220 && rect.Height >= 120)
            {
                var edge = LongestVisibleEdge(rect, areas, _occluders, requiredHeight);
                if (edge.Right - edge.Left >= MinVisibleWidth)
                    surfaces.Add(new PerchSurface(hwnd.ToInt64(), SurfaceKind.WindowTop, edge.Left, edge.Right, rect.Top));
            }
            _occluders.Add(rect);
            return true;
        }, 0);

        return new WorldSnapshot(areas, surfaces);
    }

    private (double Left, double Right) LongestVisibleEdge(
        ScreenRect frame, ScreenRect[] areas, List<ScreenRect> occluders, double requiredHeight)
    {
        _segments.Clear();
        foreach (var area in areas)
        {
            if (frame.Top < area.Top + requiredHeight || frame.Top >= area.Bottom)
                continue;
            double left = Math.Max(frame.Left, area.Left);
            double right = Math.Min(frame.Right, area.Right);
            if (left < right)
                _segments.Add((left, right));
        }

        // 跨屏时只合并连续的工作区，不能把两屏之间的空隙当作落脚点。
        if (_segments.Count > 1)
        {
            _segments.Sort();
            for (int i = _segments.Count - 1; i > 0; i--)
            {
                var a = _segments[i - 1];
                var b = _segments[i];
                if (a.Right >= b.Left)
                {
                    _segments[i - 1] = (a.Left, Math.Max(a.Right, b.Right));
                    _segments.RemoveAt(i);
                }
            }
        }

        foreach (var cover in occluders)
        {
            if (_segments.Count == 0)
                return default;
            if (frame.Top < cover.Top || frame.Top >= cover.Bottom)
                continue;

            // 倒序扣除遮挡区间，新增的左右残段只需参与下一扇窗口的裁切。
            for (int i = _segments.Count - 1; i >= 0; i--)
            {
                var (left, right) = _segments[i];
                if (cover.Right <= left || cover.Left >= right)
                    continue;
                _segments.RemoveAt(i);
                if (cover.Left - left >= MinVisibleWidth)
                    _segments.Add((left, cover.Left));
                if (right - cover.Right >= MinVisibleWidth)
                    _segments.Add((cover.Right, right));
            }
        }

        (double Left, double Right) best = default;
        foreach (var segment in _segments)
            if (segment.Right - segment.Left > best.Right - best.Left)
                best = segment;
        return best;
    }
}
