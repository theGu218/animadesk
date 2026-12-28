namespace AnimaDesk.Core.Models;

/// <summary>
/// 统一物理屏幕像素坐标下的矩形区域（支持多显示器与任意 DPI 缩放）。
/// </summary>
public readonly record struct ScreenRect(double Left, double Top, double Right, double Bottom)
{
    public double Width => Math.Max(0.0, Right - Left);
    public double Height => Math.Max(0.0, Bottom - Top);
    public double CenterX => (Left + Right) * 0.5;
    public double CenterY => (Top + Bottom) * 0.5;

    public bool ContainsPoint(double x, double y) => x >= Left && x <= Right && y >= Top && y <= Bottom;
}

/// <summary>
/// 可落脚平台类型。
/// </summary>
public enum SurfaceKind
{
    /// <summary>显示器工作区底边（任务栏上沿）。</summary>
    TaskbarFloor,

    /// <summary>可见桌面软件窗口的顶部上沿。</summary>
    WindowTop
}

/// <summary>
/// 桌宠可以站立、散步或降落的一条水平落脚平台（物理像素坐标系）。
/// </summary>
/// <param name="SurfaceId">稳定标识（窗口使用 HWND，屏幕底边使用负数屏索引），用于检测窗口移动或消失。</param>
/// <param name="Kind">平台类型。</param>
/// <param name="Left">平台左边界物理 X。</param>
/// <param name="Right">平台右边界物理 X。</param>
/// <param name="TopY">平台顶面物理 Y（桌宠脚底应踩在此高度）。</param>
public readonly record struct PerchSurface(
    long SurfaceId,
    SurfaceKind Kind,
    double Left,
    double Right,
    double TopY)
{
    public double Width => Math.Max(0.0, Right - Left);
}

/// <summary>
/// 当前桌面世界快照：包含所有显示器的工作区，以及所有可落脚平台（地面 + 可见窗口上沿）。
/// </summary>
public sealed class WorldSnapshot
{
    public IReadOnlyList<ScreenRect> WorkAreas { get; }
    public IReadOnlyList<PerchSurface> Surfaces { get; }

    public WorldSnapshot(IReadOnlyList<ScreenRect> workAreas, IReadOnlyList<PerchSurface> surfaces)
    {
        WorkAreas = workAreas ?? Array.Empty<ScreenRect>();
        Surfaces = surfaces ?? Array.Empty<PerchSurface>();
    }
}

/// <summary>
/// 桌宠自主行为大脑的当前阶段。
/// </summary>
public enum PetBehaviorPhase
{
    /// <summary>站立待机（呼吸、自然眨眼、眼神看鼠标）。</summary>
    Idle,

    /// <summary>沿当前平台（可跨双屏地面）左右小跑散步。</summary>
    Walk,

    /// <summary>原地执行自主小动作（思考、检查、挥手、跳跃、歪头等）。</summary>
    Emote,

    /// <summary>主动扑翅飞向另一个位置或窗口上沿。</summary>
    Fly,

    /// <summary>受重力自由下落（刚松手或脚下窗口刚消失的瞬间）。</summary>
    Fall,

    /// <summary>下落触发安全保护：展开龙翼扑翅缓冲并稳稳降落到安全平台。</summary>
    WingCatch,

    /// <summary>正被用户鼠标抓起悬空拖动。</summary>
    Dragged,

    /// <summary>蜷尾巴睡觉/打盹中（完全安静，点一下或右键叫醒）。</summary>
    Sleep,

    /// <summary>坐在窗口上沿悠闲晃腿。</summary>
    Sit,

    /// <summary>专注陪伴活动（如捧书看书、敲代码）。</summary>
    Activity
}

/// <summary>
/// 桌宠身体在物理屏幕坐标系中的实时位置与尺寸快照。
/// </summary>
public readonly record struct PetBodyState(
    double Left,
    double Top,
    double Width,
    double Height,
    double VelocityX,
    double VelocityY,
    long? PerchedSurfaceId)
{
    /// <summary>桌宠水平中心 X。</summary>
    public double CenterX => Left + Width * 0.5;

    /// <summary>桌宠真实脚底物理 Y（扣除图集底部约 3% 透明边距，踩得更贴合）。</summary>
    public double FootY => Top + Height * 0.965;
}

/// <summary>
/// 自主行为大脑单帧推进后的输出指令（纯数据，WPF 层只管按此移动窗口、切换动画与驱动生命感微动）。
/// </summary>
public readonly record struct BehaviorStepResult(
    double Left,
    double Top,
    PetBehaviorPhase Phase,
    PetActionState? RequestedAnimation,
    bool RestartAnimation,
    bool AllowGaze,
    bool AllowBlink,
    long? PerchedSurfaceId,
    double VelocityX = 0.0,
    double VelocityY = 0.0,
    bool JustLanded = false);
