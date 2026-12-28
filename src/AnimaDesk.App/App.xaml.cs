using System.IO;
using System.Windows;
using AnimaDesk.Core.Logic;
using AnimaDesk.Core.Models;
using WpfApp = System.Windows.Application;
using WpfMessageBox = System.Windows.MessageBox;

namespace AnimaDesk.App;

public partial class App : WpfApp
{
    private SettingsStore? _settingsStore;
    private PetSettings? _settings;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            _settingsStore = new SettingsStore();
            _settings = _settingsStore.Load();

            var characterDir = ResolveCharacterDirectory("gpt-dragon");
            var manifestPath = Path.Combine(characterDir, "character.json");
            var manifest = CharacterManifest.LoadFromFile(manifestPath);
            var spritesheetPath = Path.Combine(characterDir, manifest.Spritesheet);

            _mainWindow = new MainWindow(manifest, spritesheetPath, _settings, _settingsStore);
            MainWindow = _mainWindow;
            _mainWindow.Show();
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"AnimaDesk 启动失败：\n{ex.Message}",
                "AnimaDesk",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mainWindow?.CleanupBeforeExit();
        base.OnExit(e);
    }

    /// <summary>
    /// 按优先顺序查找 characters/&lt;id&gt; 目录（支持直接双击发布目录 exe，也支持 dotnet run 开发运行）。
    /// </summary>
    private static string ResolveCharacterDirectory(string characterId)
    {
        var searchRoots = new List<string>
        {
            AppContext.BaseDirectory,
            Environment.CurrentDirectory
        };

        // 向上回溯最多 5 层父目录，方便从 bin/Debug/net10.0-windows 找到仓库根的 characters/
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 5 && dir.Parent is not null; i++)
        {
            dir = dir.Parent;
            searchRoots.Add(dir.FullName);
        }

        foreach (var root in searchRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var candidate = Path.Combine(root, "characters", characterId);
            if (File.Exists(Path.Combine(candidate, "character.json")))
                return candidate;
        }

        throw new DirectoryNotFoundException(
            $"未找到角色目录 characters\\{characterId}（需包含 character.json 与 spritesheet.png）。");
    }
}
