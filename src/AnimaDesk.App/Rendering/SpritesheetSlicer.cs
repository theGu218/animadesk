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
/// 精灵图无损切片缓存：启动时一次性把整张 PNG 按网格切成 Freeze 后的 CroppedBitmap，
/// 渲染切帧零 IO、零 GC 抖动，完整保留 8x11 原画清晰度。
/// </summary>
internal sealed class SpritesheetSlicer
{
    private readonly BitmapSource[,] _cells;

    public int Rows { get; }
    public int Columns { get; }
    public int CellWidth { get; }
    public int CellHeight { get; }

    public SpritesheetSlicer(string imagePath, CharacterManifest manifest)
    {
        if (!File.Exists(imagePath))
            throw new FileNotFoundException($"找不到角色精灵图: {imagePath}", imagePath);

        Rows = manifest.Rows;
        Columns = manifest.Columns;
        CellWidth = manifest.CellWidth;
        CellHeight = manifest.CellHeight;

        // BitmapCacheOption.OnLoad 保证读入内存后立即释放文件句柄，方便后续热替换素材。
        var fullBitmap = new BitmapImage();
        fullBitmap.BeginInit();
        fullBitmap.CacheOption = BitmapCacheOption.OnLoad;
        fullBitmap.UriSource = new Uri(Path.GetFullPath(imagePath), UriKind.Absolute);
        fullBitmap.EndInit();
        fullBitmap.Freeze();

        long expectedW = (long)Columns * CellWidth;
        long expectedH = (long)Rows * CellHeight;
        if (fullBitmap.PixelWidth < expectedW || fullBitmap.PixelHeight < expectedH)
        {
            throw new InvalidDataException(
                $"精灵图实际尺寸 ({fullBitmap.PixelWidth}x{fullBitmap.PixelHeight}) 小于清单声明 ({expectedW}x{expectedH})。");
        }

        _cells = new BitmapSource[Rows, Columns];
        for (int r = 0; r < Rows; r++)
        {
            for (int c = 0; c < Columns; c++)
            {
                var rect = new Int32Rect(c * CellWidth, r * CellHeight, CellWidth, CellHeight);
                var cropped = new CroppedBitmap(fullBitmap, rect);
                cropped.Freeze();
                _cells[r, c] = cropped;
            }
        }
    }

    /// <summary>
    /// 按网格坐标读取已冻结的无损单帧位图。
    /// </summary>
    public BitmapSource GetFrame(GridCoord coord)
    {
        int r = Math.Clamp(coord.Row, 0, Rows - 1);
        int c = Math.Clamp(coord.Column, 0, Columns - 1);
        return _cells[r, c];
    }

    /// <summary>
    /// 从中性帧裁切一张 32x32 清晰头像作为右下角系统托盘图标（克隆句柄，安全释放原生 HICON）。
    /// </summary>
    public Icon CreateTrayIcon(GridCoord coord)
    {
        var source = GetFrame(coord);

        // 先通过 PngBitmapEncoder 转入内存流，再高质量缩放到 32x32 GDI Bitmap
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

            // 略微聚焦上半身（头与龙角），托盘里更醒目可爱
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
