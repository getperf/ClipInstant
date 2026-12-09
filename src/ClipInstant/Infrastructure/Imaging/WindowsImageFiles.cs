using System.Drawing.Imaging;
using ClipInstant.Application.Memory;
using System.Runtime.InteropServices;
using ClipInstant.Application.Ports;
using ClipInstant.Domain.Workspace;
using ClipInstant.Infrastructure.Clipboard;

namespace ClipInstant.Infrastructure.Imaging;

/// <summary>
/// 画像ファイルの読み書き（F1、2026-10-20）。読み込みはファイルをメモリへ読んでから復号し、元ファイルをつかまない。
/// 形式は拡張子ではなく中身で判定する。保存はPNGだけ透過を保ち、JPEG・GIF・BMPは白背景へ合成する。
/// </summary>
public sealed class WindowsImageFiles : IImageFiles
{
    /// <summary>JPEGの品質（固定、設定には出さない）。</summary>
    public const long JpegQuality = 90;
    private const int OrientationTag = 0x0112;

    private readonly long _inputBudgetBytes;
    private readonly IMemoryAdmission? _memory;

    public WindowsImageFiles(long inputBudgetBytes = MemoryPolicy.MaxImageBytes, IMemoryAdmission? memory = null)
    {
        _inputBudgetBytes = inputBudgetBytes;
        _memory = memory;
    }

    public ImageFileReadResult Read(string path)
    {
        byte[] bytes;
        DateTime lastWrite;
        try
        {
            _memory?.Demand("file.read", checked(new FileInfo(path).Length + _inputBudgetBytes * 2));
            bytes = File.ReadAllBytes(path);
            lastWrite = File.GetLastWriteTimeUtc(path);
        }
        catch (MemoryAdmissionException ex) { return Failed(ex.ErrorCode); }
        catch (OutOfMemoryException) { return Failed("memory.allocationFailed"); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return Failed("file.notFound"); }
        catch (UnauthorizedAccessException) { return Failed("file.accessDenied"); }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { return Failed("file.readFailed"); }

        try
        {
            using var stream = new MemoryStream(bytes);
            using var source = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
            if (FormatOf(source.RawFormat) is not { } format) return Failed("image.unsupported");
            var animated = source.FrameDimensionsList.Contains(FrameDimension.Time.Guid) && source.GetFrameCount(FrameDimension.Time) > 1;
            if (animated) source.SelectActiveFrame(FrameDimension.Time, 0);
            if (!MemoryPolicy.AllowsImage(source.Width, source.Height) || (long)source.Width * source.Height * 4 > _inputBudgetBytes) return Failed("image.tooLarge", format);
            _memory?.Demand("file.decode", checked((long)source.Width * source.Height * 8));
            var bitmap = Copy(source);
            try
            {
                ApplyOrientation(source, bitmap);
            }
            catch { bitmap.Dispose(); throw; }
            return new(new BitmapPixels(bitmap), format, lastWrite, animated);
        }
        catch (MemoryAdmissionException ex) { return Failed(ex.ErrorCode); }
        // GDI+は復号できない画像でOutOfMemoryExceptionを投げる。
        catch (Exception ex) when (ex is ArgumentException or ExternalException or OutOfMemoryException) { return Failed("image.unsupported"); }
    }

    public (DateTime? LastWriteUtc, string? ErrorCode) Write(string path, IImagePixels image, ImageFileFormat format)
    {
        if (image is not BitmapPixels pixels) return (null, "image.encodeFailed");
        string temp;
        try
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? throw new DirectoryNotFoundException();
            if (!Directory.Exists(folder)) return (null, "file.folderNotFound");
            temp = Path.Combine(folder, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or DirectoryNotFoundException) { return (null, "file.invalidPath"); }

        try
        {
            _memory?.Demand("file.encode", checked((long)image.Width * image.Height * 8 + 1024 * 1024));
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                Encode(pixels.Bitmap, stream, format);
            }

            File.Move(temp, path, overwrite: true);
            return (File.GetLastWriteTimeUtc(path), null);
        }
        catch (MemoryAdmissionException ex) { TryDelete(temp); return (null, ex.ErrorCode); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ExternalException or ArgumentException or OutOfMemoryException)
        {
            TryDelete(temp);
            return ex switch
            {
                UnauthorizedAccessException => (null, "file.accessDenied"),
                DirectoryNotFoundException => (null, "file.folderNotFound"),
                IOException => (null, "file.writeFailed"),
                _ => (null, "image.encodeFailed"),
            };
        }
    }

    public string? CopyFile(string source, string destination)
    {
        try
        {
            File.Copy(source, destination, overwrite: false);
            return null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return "file.notFound"; }
        catch (UnauthorizedAccessException) { return "file.accessDenied"; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return "file.invalidPath"; }
        catch (IOException) { return "file.writeFailed"; }
    }

    public DateTime? LastWriteUtc(string path)
    {
        try
        {
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public IReadOnlyList<string> FileNames(string folder)
    {
        try
        {
            return Directory.Exists(folder) ? Directory.EnumerateFiles(folder).Select(f => Path.GetFileName(f)).ToList() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    public string? CreateFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return "file.invalidPath"; }
        catch (UnauthorizedAccessException) { return "file.accessDenied"; }
        catch (IOException) { return "file.writeFailed"; }
    }

    public void DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    internal static void Encode(Bitmap bitmap, Stream stream, ImageFileFormat format)
    {
        if (format == ImageFileFormat.Png)
        {
            bitmap.Save(stream, ImageFormat.Png);
            return;
        }

        // 透過を扱えない形式は白背景へ合成する（GIFは256色へ減色される）。
        using var opaque = WindowsClipboardImages.Opaque(bitmap);
        if (format == ImageFileFormat.Jpeg)
        {
            var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, JpegQuality);
            opaque.Save(stream, codec, parameters);
            return;
        }

        opaque.Save(stream, format == ImageFileFormat.Gif ? ImageFormat.Gif : ImageFormat.Bmp);
    }

    private static ImageFileFormat? FormatOf(ImageFormat raw) =>
        raw.Guid == ImageFormat.Png.Guid ? ImageFileFormat.Png
        : raw.Guid == ImageFormat.Jpeg.Guid ? ImageFileFormat.Jpeg
        : raw.Guid == ImageFormat.Gif.Guid ? ImageFileFormat.Gif
        : raw.Guid == ImageFormat.Bmp.Guid || raw.Guid == ImageFormat.MemoryBmp.Guid ? ImageFileFormat.Bmp
        : null;

    /// <summary>
    /// 画素を32bppArgbへ写す。描画を通さず行単位で写すため、半透明の色が乗算済みの丸めで変わらない。解像度による拡大・縮小はしない。
    /// </summary>
    internal static Bitmap Copy(Image source)
    {
        var bitmap = source as Bitmap ?? throw new ArgumentException("Not a raster image.", nameof(source));
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var result = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        try
        {
            result.SetResolution(bitmap.HorizontalResolution, bitmap.VerticalResolution);
            var from = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var to = result.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    var row = new byte[rect.Width * 4];
                    for (var y = 0; y < rect.Height; y++)
                    {
                        Marshal.Copy(from.Scan0 + y * from.Stride, row, 0, row.Length);
                        Marshal.Copy(row, 0, to.Scan0 + y * to.Stride, row.Length);
                    }
                }
                finally { result.UnlockBits(to); }
            }
            finally { bitmap.UnlockBits(from); }
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    /// <summary>EXIFの向き（主にカメラのJPEG）を画素へ反映する。保存時は向きの情報を書かない。</summary>
    private static void ApplyOrientation(Image source, Bitmap bitmap)
    {
        if (!source.PropertyIdList.Contains(OrientationTag)) return;
        var value = source.GetPropertyItem(OrientationTag)?.Value;
        if (value is not { Length: >= 2 }) return;
        var flip = BitConverter.ToUInt16(value, 0) switch
        {
            2 => RotateFlipType.RotateNoneFlipX,
            3 => RotateFlipType.Rotate180FlipNone,
            4 => RotateFlipType.Rotate180FlipX,
            5 => RotateFlipType.Rotate90FlipX,
            6 => RotateFlipType.Rotate90FlipNone,
            7 => RotateFlipType.Rotate270FlipX,
            8 => RotateFlipType.Rotate270FlipNone,
            _ => (RotateFlipType?)null,
        };
        if (flip is { } f) bitmap.RotateFlip(f);
    }

    private static ImageFileReadResult Failed(string code, ImageFileFormat format = ImageFileFormat.Png) => new(null, format, default, false, code);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 一時ファイルが残っても保存先は変更していない。
        }
    }
}
