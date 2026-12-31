using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AnimaDesk.App.Native;
using AnimaDesk.Core.Logic;
using AnimaDesk.Core.Models;

namespace AnimaDesk.App.Rendering;

/// <summary>主图常驻。外挂启动时只登记网格，首次取帧时解码并冻结整套切片。</summary>
internal sealed class SpritesheetSlicer
{
    private const int Capacity = 2;
    private const int IdleMs = 30_000;
    private readonly record struct Grid(int Columns, int Rows, int Width, int Height);

    private sealed class Sheet(string path, Grid grid)
    {
        internal readonly string Path = path;
        internal Grid Grid = grid;
        internal readonly List<PetActionState> Actions = [];
        internal BitmapSource[]? Cells;
        internal long LastUsed;
        internal bool Failed;
    }

    private readonly BitmapSource[] _mainCells;
    private readonly GridCoord _neutralCoord;
    private readonly string _root;
    private readonly Dictionary<string, Sheet> _sheets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Sheet? _walk, _stretch, _turnLeft, _turnRight;
    // 从最久未用到最新。只在锁内移动引用，命中时不创建节点或重新切图。
    private readonly List<Sheet> _cache = new(Capacity);
    private Sheet? _playing;
    private volatile HashSet<PetActionState> _availableAnimations = [];

    public int Rows { get; }
    public int Columns { get; }
    public int CellWidth { get; }
    public int CellHeight { get; }

    /// <summary>通过轻校验的动作。首次解码发现坏图后，同时撤销共用该图的动作。</summary>
    public IReadOnlySet<PetActionState> AvailableAnimations => _availableAnimations;
    internal int CachedSheetCount { get { lock (_cache) return _cache.Count; } }
    internal int LoadAttempts { get; private set; }
    internal bool HasWalkClip => _walk is { Failed: false };
    internal BitmapSource[]? WalkFrames => GetCells(_walk, playing: true);
    internal BitmapSource[]? StretchFrames => GetCells(_stretch, playing: true);
    // 停步回正的真实转身图集：左 turn-left-v1、右为它的镜像 turn-right-v1。文件缺失时 Register 返回 null，走旧序列回退。
    internal bool HasTurnLeftClip => _turnLeft is { Failed: false };
    internal BitmapSource[]? TurnLeftFrames => GetCells(_turnLeft, playing: true);
    internal bool HasTurnRightClip => _turnRight is { Failed: false };
    internal BitmapSource[]? TurnRightFrames => GetCells(_turnRight, playing: true);

    public SpritesheetSlicer(string imagePath, CharacterManifest manifest)
    {
        if (!File.Exists(imagePath))
            throw new FileNotFoundException($"找不到角色精灵图: {imagePath}", imagePath);

        Rows = manifest.Rows;
        Columns = manifest.Columns;
        CellWidth = manifest.CellWidth;
        CellHeight = manifest.CellHeight;
        _neutralCoord = manifest.NeutralFrame.ToCoord();
        _root = Path.GetDirectoryName(Path.GetFullPath(imagePath))!.TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        using (var file = File.OpenRead(imagePath))
            _mainCells = SliceBitmap(file, new(Columns, Rows, CellWidth, CellHeight));

        foreach (var (state, anim) in manifest.Animations)
        {
            if (!string.IsNullOrWhiteSpace(anim.Sheet))
            {
                var grid = new Grid(anim.Columns ?? anim.Frames.Max(f => f.Column) + 1,
                    anim.Rows ?? anim.Frames.Max(f => f.Row) + 1,
                    anim.CellWidth ?? CellWidth, anim.CellHeight ?? CellHeight);
                var sheet = Register(anim.Sheet.Trim(), grid);
                if (sheet == null) continue;
                sheet.Actions.Add(state);
            }
            _availableAnimations.Add(state);
        }

        if (manifest.Id == "gpt-dragon")
        {
            _walk = Register("animations/walk-v1.png", new(16, 8, 384, 416));
            _stretch = Register("animations/stretch-v1.png", new(10, 10, 384, 416));
            _turnLeft = Register("animations/turn-left-v1.png", new(16, 8, 384, 416));
            _turnRight = Register("animations/turn-right-v1.png", new(16, 8, 384, 416));
        }
    }

    private Sheet? Register(string key, Grid grid)
    {
        if (Path.IsPathRooted(key) || key.Contains(':') ||
            grid.Columns <= 0 || grid.Rows <= 0 || grid.Width <= 0 || grid.Height <= 0)
            return null;
        try
        {
            string path = Path.GetFullPath(key, _root);
            if (!path.StartsWith(_root, StringComparison.OrdinalIgnoreCase)) return null;
            // 同一文件可以被不同动作、路径拼写或不同的帧子集引用。只在登记时解析路径。
            var sheet = _sheets.Values.FirstOrDefault(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase));
            if (sheet != null)
            {
                var old = sheet.Grid;
                if (old.Width != grid.Width || old.Height != grid.Height) return null;
                grid = grid with { Columns = Math.Max(old.Columns, grid.Columns), Rows = Math.Max(old.Rows, grid.Rows) };
            }
            if (sheet == null || grid != sheet.Grid)
            {
                using var file = OpenSheet(path, grid);
                sheet ??= new Sheet(path, grid);
                sheet.Grid = grid;
            }
            _sheets[key] = sheet;
            return sheet;
        }
        catch (Exception ex) when (IsAssetError(ex)) { return null; }
    }

    private FileStream OpenSheet(string filePath, Grid grid)
    {
        // 每次冷加载重新核对文件和中间目录，防止热替换后通过链接跳出角色目录。
        for (string path = filePath; path.Length > _root.Length; path = Path.GetDirectoryName(path)!)
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("外挂图集路径不能经过链接。");

        var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, bufferSize: 1);
        try
        {
            if (!PngSheet.Fits(file, (long)grid.Columns * grid.Width, (long)grid.Rows * grid.Height))
                throw new InvalidDataException("外挂图集不是有效 PNG 或尺寸不足。");
            file.Position = 0;
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static bool IsAssetError(Exception ex) => ex is IOException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or InvalidOperationException or FormatException
        or InvalidDataException or OverflowException or System.Runtime.InteropServices.COMException;

    private BitmapSource[]? GetCells(Sheet? sheet, bool playing)
    {
        lock (_cache)
        {
            if (playing) _playing = sheet;
            if (sheet == null || sheet.Failed) return null;
            if (sheet.Cells == null)
            {
                LoadAttempts++;
                try
                {
                    using var file = OpenSheet(sheet.Path, sheet.Grid);
                    sheet.Cells = SliceBitmap(file, sheet.Grid);
                }
                catch (Exception ex) when (IsAssetError(ex))
                {
                    // 坏图不逐帧重试。替换快照，避免影响正在枚举可用动作的读者。
                    sheet.Failed = true;
                    _availableAnimations = _availableAnimations.Except(sheet.Actions).ToHashSet();
                    return null;
                }
                // 眼皮等附加层不得挤走当前身体图集，即使身体停在同一格很久。
                if (_cache.Count == Capacity) Evict(_cache[0] == _playing ? 1 : 0);
                _cache.Add(sheet);
            }
            else if (_cache[^1] != sheet)
            {
                _cache.Remove(sheet);
                _cache.Add(sheet);
            }
            sheet.LastUsed = Environment.TickCount64;
            return sheet.Cells;
        }
    }

    internal void TrimIdle(long now, bool immediate = false)
    {
        lock (_cache)
        {
            for (int i = _cache.Count - 1; i >= 0; i--)
                if (_cache[i] != _playing && (immediate || now - _cache[i].LastUsed >= IdleMs))
                    Evict(i);
        }
    }

    private void Evict(int index)
    {
        _cache[index].Cells = null;
        _cache.RemoveAt(index);
    }

    private static BitmapSource[] SliceBitmap(Stream file, Grid grid)
    {
        // OnLoad 后立即关闭流。重新载入时不复用 WPF 按 URI 缓存的旧像素。
        var fullBitmap = new BitmapImage();
        fullBitmap.BeginInit();
        fullBitmap.CacheOption = BitmapCacheOption.OnLoad;
        fullBitmap.StreamSource = file;
        fullBitmap.EndInit();
        fullBitmap.Freeze();

        var (columns, rows, cellWidth, cellHeight) = grid;
        long expectedW = (long)columns * cellWidth;
        long expectedH = (long)rows * cellHeight;
        if (fullBitmap.PixelWidth < expectedW || fullBitmap.PixelHeight < expectedH)
        {
            throw new InvalidDataException(
                $"精灵图实际尺寸 ({fullBitmap.PixelWidth}x{fullBitmap.PixelHeight}) 小于清单声明 ({expectedW}x{expectedH})。");
        }

        var cells = new BitmapSource[checked(rows * columns)];
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < columns; c++)
            {
                var rect = new Int32Rect(c * cellWidth, r * cellHeight, cellWidth, cellHeight);
                var cropped = new CroppedBitmap(fullBitmap, rect);
                cropped.Freeze();
                cells[r * columns + c] = cropped;
            }
        }

        return cells;
    }

    /// <summary>按主图集网格坐标读取已冻结的无损单帧位图。</summary>
    public BitmapSource GetFrame(GridCoord coord)
    {
        int r = Math.Clamp(coord.Row, 0, Rows - 1);
        int c = Math.Clamp(coord.Column, 0, Columns - 1);
        return _mainCells[r * Columns + c];
    }

    /// <summary>按播放帧更新当前图集。单独读取主图坐标（设置头像、骨骼参考等）不切换播放状态。</summary>
    public BitmapSource GetFrame(SpriteFrameRef frameRef) => ReadFrame(frameRef, playing: true) ?? GetFrame(_neutralCoord);

    // 附加层损坏时不盖住身体。
    internal BitmapSource? GetOverlayFrame(SpriteFrameRef frameRef) => ReadFrame(frameRef, playing: false);

    private BitmapSource? ReadFrame(SpriteFrameRef frameRef, bool playing)
    {
        if (string.IsNullOrWhiteSpace(frameRef.Sheet))
        {
            if (playing)
            {
                lock (_cache) _playing = null;
            }
            return GetFrame(frameRef.Coord);
        }

        _sheets.TryGetValue(frameRef.Sheet.Trim(), out var sheet);
        if (GetCells(sheet, playing) is not { } cells || sheet == null) return null;
        var grid = sheet.Grid;
        int r = Math.Clamp(frameRef.Row, 0, grid.Rows - 1);
        int c = Math.Clamp(frameRef.Column, 0, grid.Columns - 1);
        return cells[r * grid.Columns + c];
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
