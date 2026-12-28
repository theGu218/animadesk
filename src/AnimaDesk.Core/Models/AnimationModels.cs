namespace AnimaDesk.Core.Models;

/// <summary>
/// 桌宠支持的核心动作状态（对应角色包中的动画键名）。
/// </summary>
public enum PetActionState
{
    Idle,
    Blink,
    RunRight,
    RunLeft,
    Wave,
    Jump,
    DragHover,
    Sad,
    WaitConfirm,
    Think,
    Review,
    Notify
}

/// <summary>
/// 桌宠陪伴模式：活泼自由（会自己漫游、跳窗口、飞行）或安静陪伴（原地待机看鼠标）。
/// </summary>
public enum CompanionMode
{
    Lively,
    Quiet
}

/// <summary>
/// 精灵图中的网格坐标（0 起始）。
/// </summary>
public readonly record struct GridCoord(int Row, int Column);

/// <summary>
/// 单个动画帧：指定精灵图位置与停留毫秒数。
/// </summary>
public sealed class SpriteFrameSpec
{
    public int Row { get; set; }
    public int Column { get; set; }
    public int DurationMs { get; set; } = 150;

    public GridCoord ToCoord() => new(Row, Column);
}

/// <summary>
/// 一组连续动画的描述（是否循环 + 逐帧列表）。
/// </summary>
public sealed class SpriteAnimationSpec
{
    public bool Loop { get; set; }
    public List<SpriteFrameSpec> Frames { get; set; } = new();
}

/// <summary>
/// 注视方向条目：angleDeg 遵循时钟方位（0°=正上，90°=正右，180°=正下，270°=正左）。
/// </summary>
public sealed class LookDirectionSpec
{
    public double AngleDeg { get; set; }
    public int Row { get; set; }
    public int Column { get; set; }

    public GridCoord ToCoord() => new(Row, Column);
}
