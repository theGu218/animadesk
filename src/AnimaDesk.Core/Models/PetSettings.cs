namespace AnimaDesk.Core.Models;

public enum ActivityFrequency { Relaxed, Moderate, Energetic, VeryEnergetic, Custom }
internal enum AttentionFrequency { Occasional, Moderate, Frequent }

public enum ParkingMode { FreeHover, StandInPlace }

// 复用原地站立的收翅和拖放规则，旧设置仍按原来的两种停放方式加载。
internal enum ParkingChoice { Hover, Stand, Nearby }

/// <summary>
/// 用户的本地桌宠偏好设置（保存在 %APPDATA%\AnimaDesk\settings.json，不进入代码仓库）。
/// </summary>
public sealed class PetSettings
{
    public const double MinScale = 0.5;
    public const double MaxScale = 2.0;

    /// <summary>缩放倍率（1.0 = 原始 192x208 逻辑像素）。</summary>
    public double Scale { get; set; } = 1.0;

    /// <summary>陪伴模式：默认活泼自由。</summary>
    public CompanionMode Mode { get; set; } = CompanionMode.Lively;

    /// <summary>松手后的停放方式，旧配置继续使用自由悬停。</summary>
    public ParkingMode Parking { get; set; } = ParkingMode.FreeHover;

    [System.Text.Json.Serialization.JsonInclude]
    internal bool RoamNearby { get; set; }

    [System.Text.Json.Serialization.JsonInclude]
    internal bool AllowNearbyFlight { get; set; } = true;

    internal ParkingChoice Choice
    {
        get => Parking == ParkingMode.FreeHover ? ParkingChoice.Hover :
            RoamNearby ? ParkingChoice.Nearby : ParkingChoice.Stand;
        set
        {
            Parking = value == ParkingChoice.Hover ? ParkingMode.FreeHover : ParkingMode.StandInPlace;
            RoamNearby = value == ParkingChoice.Nearby;
        }
    }

    /// <summary>原地动作与自主移动的决策间隔，独立于陪伴模式。</summary>
    public ActivityFrequency Frequency { get; set; } = ActivityFrequency.Moderate;

    [System.Text.Json.Serialization.JsonInclude]
    internal AttentionFrequency Attention { get; set; } = AttentionFrequency.Moderate;

    internal (int Min, int Max) AttentionMinutes => Attention switch
    {
        AttentionFrequency.Occasional => (20, 40),
        AttentionFrequency.Frequent => (3, 8),
        _ => (8, 20)
    };

    public const int MinIdleSeconds = 2;
    public const int MaxIdleSeconds = 120;
    public const int DefaultIdleMin = 3;
    public const int DefaultIdleMax = 8;
    public int CustomIdleMinSeconds { get; set; } = DefaultIdleMin;
    public int CustomIdleMaxSeconds { get; set; } = DefaultIdleMax;

    public static bool ValidIdleRange(int min, int max)
        => min >= MinIdleSeconds && min <= max && max <= MaxIdleSeconds;

    /// <summary>是否开启 16 方向眼神跟随鼠标。</summary>
    public bool GazeFollowEnabled { get; set; } = true;

    [System.Text.Json.Serialization.JsonInclude]
    internal bool BubblesEnabled { get; set; }

    [System.Text.Json.Serialization.JsonInclude]
    internal bool NightSleepEnabled { get; set; } = true;

    [System.Text.Json.Serialization.JsonInclude]
    internal bool RememberStudy { get; set; } = true;

    // 仅保存一个偏好值，正值偏阅读，负值偏编程。没有时刻或逐条操作记录。
    [System.Text.Json.Serialization.JsonInclude]
    internal int StudyBalance { get; private set; }

    internal void RememberSelection(PetActionState action)
    {
        if (!RememberStudy) return;
        int delta = action switch { PetActionState.ReadBook => 1, PetActionState.Coding => -1, _ => 0 };
        StudyBalance = Math.Clamp(StudyBalance + delta, -3, 3);
    }

    /// <summary>是否允许停靠在其他软件窗口上沿。</summary>
    public bool WindowPerchEnabled { get; set; } = true;

    /// <summary>自由悬停的自主飞行偏好，兼容旧设置。</summary>
    public bool AllowRandomFlight { get; set; } = true;

    /// <summary>原地站立单独记忆自主飞行，旧设置升级时默认留在原处。</summary>
    public bool AllowStandingFlight { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool ActiveFlightPreference
    {
        get => Choice switch
        {
            ParkingChoice.Nearby => AllowNearbyFlight,
            ParkingChoice.Stand => AllowStandingFlight,
            _ => AllowRandomFlight
        };
        set
        {
            if (Choice == ParkingChoice.Nearby) AllowNearbyFlight = value;
            else if (Parking == ParkingMode.StandInPlace) AllowStandingFlight = value;
            else AllowRandomFlight = value;
        }
    }

    /// <summary>是否开启窗口鼠标穿透（开启后可从托盘菜单恢复）。</summary>
    public bool ClickThroughEnabled { get; set; } = false;

    /// <summary>点击“打开 ChatGPT”时跳转的网页地址。</summary>
    public string ChatUrl { get; set; } = "https://chatgpt.com/";

    /// <summary>上次记忆的窗口左上角位置（单位：WPF 逻辑像素；null 表示首次启动自动定位）。</summary>
    public double? LastLeft { get; set; }
    public double? LastTop { get; set; }

    /// <summary>归一化并钳制越界参数，避免手改配置导致显示异常。</summary>
    public void Normalize()
    {
        StudyBalance = RememberStudy ? Math.Clamp(StudyBalance, -3, 3) : 0;
        if (!Enum.IsDefined(Mode))
            Mode = CompanionMode.Lively;
        if (!Enum.IsDefined(Parking))
            Parking = ParkingMode.FreeHover;
        if (Parking == ParkingMode.FreeHover) RoamNearby = false;
        if (!Enum.IsDefined(Frequency))
            Frequency = ActivityFrequency.Moderate;
        if (!Enum.IsDefined(Attention))
            Attention = AttentionFrequency.Moderate;
        if (!ValidIdleRange(CustomIdleMinSeconds, CustomIdleMaxSeconds))
        {
            CustomIdleMinSeconds = DefaultIdleMin;
            CustomIdleMaxSeconds = DefaultIdleMax;
        }

        if (double.IsNaN(Scale) || double.IsInfinity(Scale))
            Scale = 1.0;
        Scale = Math.Clamp(Scale, MinScale, MaxScale);

        if (string.IsNullOrWhiteSpace(ChatUrl) ||
            (!ChatUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
             !ChatUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
        {
            ChatUrl = "https://chatgpt.com/";
        }
    }
}
