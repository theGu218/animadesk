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
    Notify,
    /// <summary>专属展翅持续飞行/滑翔动作（未配外挂图时自动回退 DragHover）。</summary>
    Fly,
    /// <summary>坐在窗口上沿晃腿。</summary>
    SitDangle,
    /// <summary>蜷尾巴打盹/睡觉。</summary>
    Sleep,
    /// <summary>捧书安静看书。</summary>
    ReadBook,
    /// <summary>敲代码陪伴学习/工作。</summary>
    Coding,
    /// <summary>飞行时覆盖眼部的透明眨眼层，独立于双翼循环。</summary>
    FlyBlink,
    /// <summary>从当前翼角收翅落地。</summary>
    Land,
    /// <summary>困倦地闭眼、打哈欠、伸展龙翼。</summary>
    Yawn,
    /// <summary>趴下蜷尾，与起身共用同一组过渡姿势。</summary>
    CurlUp,
    Wake,
    /// <summary>歪头托腮放空，与夹下巴认真思考的 Think 独立。</summary>
    Daydream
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
/// 支持多图集/外挂动作条带的帧引用：Sheet 为 null 或空串表示主 spritesheet，
/// 非空表示角色目录下的相对路径（例如 animations/fly.png）。
/// </summary>
public readonly record struct SpriteFrameRef(string? Sheet, int Row, int Column)
{
    public GridCoord Coord => new(Row, Column);
}

/// <summary>
/// 单个动画帧：指定精灵图位置与停留毫秒数。
/// </summary>
public sealed class SpriteFrameSpec
{
    public int Row { get; set; }
    public int Column { get; set; }
    public int DurationMs { get; set; } = 150;

    public GridCoord ToCoord() => new(Row, Column);
    public SpriteFrameRef ToFrameRef(string? sheet) => new(string.IsNullOrWhiteSpace(sheet) ? null : sheet, Row, Column);
}

/// <summary>
/// 一组连续动画的描述（是否循环 + 逐帧列表 + 可选外挂条带图集覆盖）。
/// </summary>
public sealed class SpriteAnimationSpec
{
    public bool Loop { get; set; }

    /// <summary>可选。每个 Fly 帧对应的收翅起始帧，来自该角色两张图集的翼形比对。</summary>
    [System.Text.Json.Serialization.JsonInclude]
    internal int[]? LandingFrames { get; set; }

    // 从站姿自主起飞或被托起时播放一次，与 Fly 循环共用图集。
    [System.Text.Json.Serialization.JsonInclude]
    internal List<SpriteFrameSpec>? TakeoffFrames { get; set; }

    // 视频画面已包含眼皮与垂直起伏，不再叠加旧的固定眼睛和悬停正弦。
    [System.Text.Json.Serialization.JsonInclude]
    internal bool BakedMotion { get; set; }

    // 使用原画中的格子编号，重复引用同一个格子的帧共享安全姿势。
    [System.Text.Json.Serialization.JsonInclude]
    internal int[]? PatCells { get; set; }
    [System.Text.Json.Serialization.JsonInclude]
    internal int? ClosedEyesCell { get; set; }

    /// <summary>可选外挂图像相对路径（例如 animations/fly.png）；留空表示使用主 spritesheet。</summary>
    public string? Sheet { get; set; }

    /// <summary>外挂图的网格列数；留空时按主清单 Columns 或帧最大列自动推断。</summary>
    public int? Columns { get; set; }

    /// <summary>外挂图的网格行数；留空时按主清单 Rows 或帧最大行自动推断。</summary>
    public int? Rows { get; set; }

    /// <summary>外挂图的单格像素宽度；留空时继承主清单 CellWidth。</summary>
    public int? CellWidth { get; set; }

    /// <summary>外挂图的单格像素高度；留空时继承主清单 CellHeight。</summary>
    public int? CellHeight { get; set; }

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
