using System.Text.Json;
using System.Text.Json.Serialization;

namespace AnimaDesk.Core.Models;

/// <summary>
/// 角色包清单（characters/&lt;id&gt;/character.json），实现程序引擎与角色素材彻底解耦。
/// </summary>
public sealed class CharacterManifest
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Spritesheet { get; set; } = "spritesheet.png";
    public int Columns { get; set; } = 8;
    public int Rows { get; set; } = 11;
    public int CellWidth { get; set; } = 192;
    public int CellHeight { get; set; } = 208;

    /// <summary>屏幕上的逻辑基准宽高（与高清素材像素 CellWidth/CellHeight 解耦，实现超采样高清渲染）。</summary>
    public int DisplayWidth { get; set; } = 192;
    public int DisplayHeight { get; set; } = 208;
    public SpriteFrameSpec NeutralFrame { get; set; } = new() { Row = 0, Column = 6, DurationMs = 200 };
    public Dictionary<PetActionState, SpriteAnimationSpec> Animations { get; set; } = new();
    public List<LookDirectionSpec> LookDirections { get; set; } = new();

    /// <summary>
    /// 从角色目录加载并校验 character.json。
    /// </summary>
    public static CharacterManifest LoadFromFile(string jsonPath)
    {
        if (!File.Exists(jsonPath))
            throw new FileNotFoundException($"找不到角色清单文件: {jsonPath}", jsonPath);

        var json = File.ReadAllText(jsonPath);
        var manifest = JsonSerializer.Deserialize<CharacterManifest>(json, JsonOptions)
            ?? throw new InvalidDataException($"无法解析角色清单 JSON: {jsonPath}");

        manifest.Validate();
        return manifest;
    }

    /// <summary>
    /// 校验基础维度、必选动画和单元格越界情况。
    /// </summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id))
            throw new InvalidDataException("角色清单缺少 id。");
        if (Columns <= 0 || Rows <= 0 || CellWidth <= 0 || CellHeight <= 0)
            throw new InvalidDataException("精灵图行列与单元格尺寸必须为正整数。");
        if (DisplayWidth <= 0 || DisplayHeight <= 0)
            throw new InvalidDataException("角色逻辑基准显示宽高必须为正整数。");
        if (!Animations.TryGetValue(PetActionState.Idle, out var idle) || idle.Frames.Count == 0)
            throw new InvalidDataException("角色清单必须包含非空的 Idle 动画。");

        ValidateCell(NeutralFrame.Row, NeutralFrame.Column, "NeutralFrame");

        foreach (var (state, anim) in Animations)
        {
            if (anim.Frames.Count == 0)
                throw new InvalidDataException($"动画 {state} 的帧列表为空。");

            bool isExternal = !string.IsNullOrWhiteSpace(anim.Sheet);
            int maxRows = anim.Rows ?? (isExternal ? anim.Frames.Max(f => f.Row) + 1 : Rows);
            int maxCols = anim.Columns ?? (isExternal ? anim.Frames.Max(f => f.Column) + 1 : Columns);
            int cellW = anim.CellWidth ?? CellWidth;
            int cellH = anim.CellHeight ?? CellHeight;

            if (maxRows <= 0 || maxCols <= 0 || cellW <= 0 || cellH <= 0)
                throw new InvalidDataException($"动画 {state} 的网格或单格尺寸配置非法。");

            if (anim.TakeoffFrames is not null &&
                (state != PetActionState.Fly || !anim.Loop || anim.TakeoffFrames.Count == 0 ||
                 isExternal && (anim.Rows == null || anim.Columns == null)))
                throw new InvalidDataException("起飞段需要循环的 Fly 动作、非空帧和明确的图集网格。");

            foreach (var f in anim.Frames.Concat(anim.TakeoffFrames ?? []))
            {
                if (f.Row < 0 || f.Row >= maxRows || f.Column < 0 || f.Column >= maxCols)
                    throw new InvalidDataException(
                        $"{state} 网格坐标越界: ({f.Row}, {f.Column})，范围应为 0..{maxRows - 1}, 0..{maxCols - 1}。");
                if (f.DurationMs <= 0)
                    throw new InvalidDataException($"动画 {state} 存在非法帧时长: {f.DurationMs}ms。");
            }
        }

        foreach (var look in LookDirections)
        {
            ValidateCell(look.Row, look.Column, $"LookDirection({look.AngleDeg})");
        }
    }

    private void ValidateCell(int row, int col, string context)
    {
        if (row < 0 || row >= Rows || col < 0 || col >= Columns)
            throw new InvalidDataException($"{context} 网格坐标越界: ({row}, {col})，范围应为 0..{Rows - 1}, 0..{Columns - 1}。");
    }
}
