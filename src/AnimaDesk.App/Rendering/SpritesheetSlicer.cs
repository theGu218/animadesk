using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AnimaDesk.App.Native;
using AnimaDesk.Core.Models;

namespace AnimaDesk.App.Rendering;

/// <summary>
/// 精灵图无损切片缓存：启动时一次性把主图集及所有已就绪的外挂动作条带（animations/*.png）
/// 按网格切成 Freeze 后的 CroppedBitmap，渲染切帧零 IO、零 GC 抖动，完整保留 2x 原画清晰度。
/// </summary>
internal sealed class SpritesheetSlicer
{
    private readonly BitmapSource[,] _mainCells;
    private readonly Dictionary<string, BitmapSource[,]> _externalSheets = new(StringComparer.OrdinalIgnoreCase);
    private readonly GridCoord _neutralCoord;
    private readonly string _characterDirectory;
    private readonly HashSet<PetActionState> _availableAnimations = new();

    public int Rows { get; }
    public int Columns { get; }
    public int CellWidth { get; }
    public int CellHeight { get; }

    /// <summary>当前素材真实存在并成功加载的动作集合（供大脑按需解锁新动作）。</summary>
    public IReadOnlySet<PetActionState> AvailableAnimations => _availableAnimations;

    public SpritesheetSlicer(string imagePath, CharacterManifest manifest)
    {
        if (!File.Exists(imagePath))
            throw new FileNotFoundException($"找不到角色精灵图: {imagePath}", imagePath);

        Rows = manifest.Rows;
        Columns = manifest.Columns;
        CellWidth = manifest.CellWidth;
        CellHeight = manifest.CellHeight;
        _neutralCoord = manifest.NeutralFrame.ToCoord();

        _mainCells = SliceBitmap(imagePath, Rows, Columns, CellWidth, CellHeight);

        string characterDir = Path.GetFullPath(Path.GetDirectoryName(imagePath) ?? AppContext.BaseDirectory);
        _characterDirectory = characterDir;
        foreach (var (state, anim) in manifest.Animations)
        {
            if (string.IsNullOrWhiteSpace(anim.Sheet))
            {
                _availableAnimations.Add(state);
                continue;
            }

            if (TryLoadExternalSheet(characterDir, anim, manifest))
                _availableAnimations.Add(state);
        }
    }

    private bool TryLoadExternalSheet(string characterDir, SpriteAnimationSpec anim, CharacterManifest manifest)
    {
        string sheetKey = anim.Sheet!.Trim();
        if (_externalSheets.ContainsKey(sheetKey))
            return true;

        string normalizedRoot = characterDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                + Path.DirectorySeparatorChar;
        string fullPath = Path.GetFullPath(Path.Combine(characterDir, sheetKey));
        // 防路径穿越：外挂动作图必须严格位于当前角色目录内。
        if (!fullPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!File.Exists(fullPath))
            return false;

        int rows = anim.Rows ?? (anim.Frames.Max(f => f.Row) + 1);
        int cols = anim.Columns ?? (anim.Frames.Max(f => f.Column) + 1);
        int cellW = anim.CellWidth ?? manifest.CellWidth;
        int cellH = anim.CellHeight ?? manifest.CellHeight;

        try
        {
            _externalSheets[sheetKey] = SliceBitmap(fullPath, rows, cols, cellW, cellH);
            return true;
        }
        catch
        {
            // 单个外挂动作图损坏或尺寸未对齐时不拖垮主桌宠启动，仅跳过该扩展动作。
            return false;
        }
    }

    // 仅供内置龙娘已知的动作条带使用。缺图时仍可播放原有的骨骼动作。
    internal BitmapSource[]? DragonClip(string file, int columns, int rows)
    {
        var path = Path.Combine(_characterDirectory, "animations", file);
        if (!File.Exists(path)) return null;
        try
        {
            return SliceBitmap(path, rows, columns, 384, 416).Cast<BitmapSource>().ToArray();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException
            or FileFormatException or InvalidDataException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private static BitmapSource[,] SliceBitmap(string filePath, int rows, int columns, int cellWidth, int cellHeight)
    {
        // BitmapCacheOption.OnLoad 保证读入内存后立即释放文件句柄，方便后续热替换素材。
        var fullBitmap = new BitmapImage();
        fullBitmap.BeginInit();
        fullBitmap.CacheOption = BitmapCacheOption.OnLoad;
        fullBitmap.UriSource = new Uri(Path.GetFullPath(filePath), UriKind.Absolute);
        fullBitmap.EndInit();
        fullBitmap.Freeze();

        long expectedW = (long)columns * cellWidth;
        long expectedH = (long)rows * cellHeight;
        if (fullBitmap.PixelWidth < expectedW || fullBitmap.PixelHeight < expectedH)
        {
            throw new InvalidDataException(
                $"精灵图实际尺寸 ({fullBitmap.PixelWidth}x{fullBitmap.PixelHeight}) 小于清单声明 ({expectedW}x{expectedH})。");
        }

        var cells = new BitmapSource[rows, columns];
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < columns; c++)
            {
                var rect = new Int32Rect(c * cellWidth, r * cellHeight, cellWidth, cellHeight);
                var cropped = new CroppedBitmap(fullBitmap, rect);
                cropped.Freeze();
                cells[r, c] = cropped;
            }
        }

        return cells;
    }

    /// <summary>按主图集网格坐标读取已冻结的无损单帧位图。</summary>
    public BitmapSource GetFrame(GridCoord coord)
    {
        int r = Math.Clamp(coord.Row, 0, Rows - 1);
        int c = Math.Clamp(coord.Column, 0, Columns - 1);
        return _mainCells[r, c];
    }

    /// <summary>按帧引用（支持主图集与外挂动作条带）读取无损单帧位图。</summary>
    public BitmapSource GetFrame(SpriteFrameRef frameRef)
    {
        if (string.IsNullOrWhiteSpace(frameRef.Sheet))
            return GetFrame(frameRef.Coord);

        if (_externalSheets.TryGetValue(frameRef.Sheet.Trim(), out var cells))
        {
            int r = Math.Clamp(frameRef.Row, 0, cells.GetLength(0) - 1);
            int c = Math.Clamp(frameRef.Column, 0, cells.GetLength(1) - 1);
            return cells[r, c];
        }

        return GetFrame(_neutralCoord);
    }

    /// <summary>
    /// 从中性帧裁切一张 32x32 清晰头像作为右下角系统托盘图标（克隆句柄，安全释放原生 HICON）。
    /// </summary>
    public Icon CreateTrayIcon(GridCoord coord)
    {
        var source = GetFrame(coord);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        ms.Position = 0;

        using var srcBmp = new Bitmap(ms);
        using var iconBmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(iconBmp))
        {
            g.Clear(System.Drawing.Color.Transparent);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            int cropSize = Math.Min(srcBmp.Width, srcBmp.Height);
            int cropX = (srcBmp.Width - cropSize) / 2;
            int cropY = 0;
            g.DrawImage(srcBmp, new Rectangle(0, 0, 32, 32), new Rectangle(cropX, cropY, cropSize, cropSize), GraphicsUnit.Pixel);
        }

        nint hIcon = iconBmp.GetHicon();
        try
        {
            using var tempIcon = Icon.FromHandle(hIcon);
            return (Icon)tempIcon.Clone();
        }
        finally
        {
            Win32WindowHelper.SafeDestroyIcon(hIcon);
        }
    }
}
