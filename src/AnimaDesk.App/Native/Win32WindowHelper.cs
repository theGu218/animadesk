using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AnimaDesk.App.Native;

/// <summary>
/// Win32 窗口样式与全局光标辅助类：
/// - 隐藏桌宠窗体不进入 Alt+Tab 与任务栏；
/// - 动态切换 WS_EX_TRANSPARENT 鼠标穿透；
/// - 跨多显示器读取物理像素级全局鼠标位置。
/// </summary>
internal static class Win32WindowHelper
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExAppWindow = 0x00040000;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr64(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr64(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(nint hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);

    private static nint GetWindowLongPtr(nint hWnd, int nIndex)
        => nint.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : GetWindowLong32(hWnd, nIndex);

    private static nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong)
        => nint.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : SetWindowLong32(hWnd, nIndex, (int)dwNewLong);

    // 保存和还原位置使用同一逻辑坐标系，避免随窗口所在屏幕切换基准。
    public static double SystemScale => GetDpiForSystem() / 96.0;

    public static void MovePhysical(Window window, double left, double top)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != nint.Zero)
            SetWindowPos(handle, nint.Zero, (int)Math.Round(left), (int)Math.Round(top),
                0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
    }

    /// <summary>
    /// 设为工具窗体并移除 AppWindow 标志，防止桌宠出现在 Alt+Tab 列表中。
    /// </summary>
    public static void ApplyToolWindowStyle(Window window)
    {
        var hWnd = new WindowInteropHelper(window).Handle;
        if (hWnd == nint.Zero)
            return;

        long exStyle = GetWindowLongPtr(hWnd, GwlExStyle).ToInt64();
        exStyle = (exStyle | WsExToolWindow) & ~WsExAppWindow;
        SetWindowLongPtr(hWnd, GwlExStyle, (nint)exStyle);
    }

    /// <summary>
    /// 开启或关闭窗口鼠标穿透（穿透后鼠标事件直接落到下层窗口，可通过托盘图标恢复）。
    /// </summary>
    public static void SetClickThrough(Window window, bool enabled)
    {
        var hWnd = new WindowInteropHelper(window).Handle;
        if (hWnd == nint.Zero)
            return;

        long exStyle = GetWindowLongPtr(hWnd, GwlExStyle).ToInt64();
        if (enabled)
            exStyle |= WsExTransparent;
        else
            exStyle &= ~WsExTransparent;

        SetWindowLongPtr(hWnd, GwlExStyle, (nint)exStyle);
    }

    /// <summary>
    /// 读取全局鼠标物理屏幕坐标（支持多显示器）。
    /// </summary>
    public static bool TryGetCursorPhysicalPosition(out int x, out int y)
    {
        if (GetCursorPos(out var pt))
        {
            x = pt.X;
            y = pt.Y;
            return true;
        }

        x = 0;
        y = 0;
        return false;
    }

    /// <summary>
    /// 安全释放由 Bitmap.GetHicon() 创建的 Win32 图标句柄。
    /// </summary>
    public static void SafeDestroyIcon(nint hIcon)
    {
        if (hIcon != nint.Zero)
            DestroyIcon(hIcon);
    }
}
