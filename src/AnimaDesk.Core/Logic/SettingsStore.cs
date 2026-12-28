using System.Text.Json;
using System.Text.Json.Serialization;
using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Logic;

/// <summary>
/// 桌宠偏好设置的本地持久化：默认存于 %APPDATA%\AnimaDesk\settings.json。
/// 读取对缺失 / 损坏文件完全容错；写入采用「临时文件 + 原子替换」避免半截配置。
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>设置文件的完整路径。</summary>
    public string FilePath { get; }

    /// <summary>
    /// 构造存储器。<paramref name="filePath"/> 为 null 时使用默认路径
    /// %APPDATA%\AnimaDesk\settings.json。
    /// </summary>
    public SettingsStore(string? filePath = null)
    {
        FilePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AnimaDesk",
            "settings.json");
    }

    /// <summary>
    /// 加载设置。文件不存在、JSON 损坏或读取失败时返回归一化后的默认设置，绝不抛出未捕获异常。
    /// 成功加载时同样会 Normalize()，以钳制手改配置导致的越界参数。
    /// </summary>
    public PetSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return Default();

            string json = File.ReadAllText(FilePath);
            var settings = JsonSerializer.Deserialize<PetSettings>(json, ReadOptions);
            if (settings is null)
                return Default();

            settings.Normalize();
            return settings;
        }
        catch (Exception)
        {
            // 故意吞掉所有 IO / JSON / 权限异常：设置加载必须永不崩溃，回退默认即可。
            return Default();
        }
    }

    /// <summary>
    /// 保存设置：先 Normalize()，自动创建父目录，写临时文件后原子替换目标文件。
    /// JSON 格式化输出（缩进 + 枚举转字符串）。
    /// </summary>
    public void Save(PetSettings settings)
    {
        if (settings is null)
            throw new ArgumentNullException(nameof(settings));

        settings.Normalize();

        string? dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string json = JsonSerializer.Serialize(settings, WriteOptions);

        // 临时文件与目标同目录，确保 File.Move 为同卷原子替换。
        string tmp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, json);
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch
        {
            // 替换失败时尽量清理残留临时文件，再向上抛出。
            try
            {
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
            catch
            {
                // 忽略清理失败，不影响原始异常的传播。
            }
            throw;
        }
    }

    private static PetSettings Default()
    {
        var settings = new PetSettings();
        settings.Normalize();
        return settings;
    }
}
