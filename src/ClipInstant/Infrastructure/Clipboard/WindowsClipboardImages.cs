using System.Drawing.Imaging;
using ClipInstant.Application.Memory;
using System.Runtime.InteropServices;
using ClipInstant.Application.Ports;
using ClipInstant.Domain.Workspace;
using ClipInstant.Infrastructure.Imaging;

namespace ClipInstant.Infrastructure.Clipboard;

public sealed class WindowsClipboardImages(IMemoryAdmission? memory = null) : IClipboardImages
{
    // 取得元に加え、独立した画素を複製する前にも判定する。
    public const long InputBudgetBytes = MemoryPolicy.MaxImageBytes;
    /// <summary>PNGを置くときの形式名。ブラウザ等は"image/png"で置くこともある。</summary>
    private static readonly string[] PngFormats = ["PNG", "image/png"];

    public ClipboardImageResult ReadImage()
    {
        try
        {
            // Explorerでコピーした画像ファイルは、ファイルを開くのと同じに扱う（元の形式と結び付けを保つ）。
            if (ImageFiles() is { Count: > 0 } files) return new(null, Files: files);
            memory?.Demand("clipboard.acquire", InputBudgetBytes);
            if (ReadPng() is { } png) return png;
            using var source = System.Windows.Forms.Clipboard.GetImage();
            if (source is null) return new(null, "clipboard.noImage");
            if (!MemoryPolicy.AllowsImage(source.Width, source.Height))
                return new(null, "image.tooLarge");
            memory?.Demand("clipboard.clone", checked((long)source.Width * source.Height * 4));
            return new(new BitmapPixels(new Bitmap(source)));
        }
        catch (MemoryAdmissionException ex) { return new(null, ex.ErrorCode); }
        catch (ExternalException) { return new(null, "clipboard.busy"); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OutOfMemoryException)
        { return new(null, "clipboard.readFailed"); }
    }

    /// <summary>ファイルの一覧のうち、対応する拡張子の画像ファイル（一覧の順）。フォルダ・ほかのファイルは除く。</summary>
    private static List<string> ImageFiles()
    {
        if (!System.Windows.Forms.Clipboard.ContainsFileDropList()) return [];
        return System.Windows.Forms.Clipboard.GetFileDropList().Cast<string>()
            .Where(p => ImageFileFormats.FromExtension(p) is not null && File.Exists(p)).ToList();
    }

    /// <summary>
    /// 置かれたPNG（透過を保つ）を読む。なければ、または復号できなければnullで標準の画像へ戻る。
    /// 透過値を乗算済みの丸めで変えないよう、描画を通さずに32bppArgbへ写す。
    /// </summary>
    private ClipboardImageResult? ReadPng()
    {
        foreach (var name in PngFormats)
        {
            if (!System.Windows.Forms.Clipboard.ContainsData(name)) continue;
            if (System.Windows.Forms.Clipboard.GetData(name) is not MemoryStream stream) continue;
            using (stream)
            {
                if (DecodePng(stream, memory) is { } result) return result;
            }
        }

        return null;
    }

    /// <summary>PNGのストリームを独立した32bppArgbの画素へ。PNGでない・復号できなければnull。</summary>
    internal static ClipboardImageResult? DecodePng(Stream stream, IMemoryAdmission? memory)
    {
        if (stream.Length > InputBudgetBytes) return new(null, "image.tooLarge");
        try
        {
            stream.Position = 0;
            using var source = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
            if (source.RawFormat.Guid != ImageFormat.Png.Guid) return null;
            if (!MemoryPolicy.AllowsImage(source.Width, source.Height))
                return new(null, "image.tooLarge");
            memory?.Demand("clipboard.clone", checked((long)source.Width * source.Height * 4));
            return new(new BitmapPixels(WindowsImageFiles.Copy(source)));
        }
        // GDI+は復号できない画像でArgumentException・OutOfMemoryExceptionを投げる。標準の画像を試す。
        catch (Exception ex) when (ex is ArgumentException or ExternalException or OutOfMemoryException) { return null; }
    }

    /// <summary>
    /// 試作: 透過を保持したPNGと、白背景へ合成した標準の画像を同時に置く。透過を扱えない貼り付け先で黒くならないようにする。
    /// 透過の製品契約は未決。copy=trueでクリップボードへ書き切るため、終了後も貼り付けられる。
    /// </summary>
    public string? WriteImage(IImagePixels image)
    {
        if (image is not BitmapPixels pixels) return "clipboard.writeFailed";
        try
        {
            // 白背景、PNGストリームの成長・OS転送用複製を含む保守的な見積り。
            memory?.Demand("clipboard.write", checked((long)image.Width * image.Height * 16 + 1024 * 1024));
            using var opaque = Opaque(pixels.Bitmap);
            using var png = new MemoryStream();
            pixels.Bitmap.Save(png, ImageFormat.Png);
            var data = new DataObject();
            data.SetImage(opaque);
            data.SetData("PNG", false, png);
            System.Windows.Forms.Clipboard.SetDataObject(data, copy: true, retryTimes: 5, retryDelay: 100);
            return null;
        }
        catch (MemoryAdmissionException ex) { return ex.ErrorCode; }
        catch (ExternalException) { return "clipboard.busy"; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OutOfMemoryException)
        { return "clipboard.writeFailed"; }
    }

    /// <summary>白背景へ合成した不透明の複製。寸法は元と同じ。</summary>
    internal static Bitmap Opaque(Bitmap source)
    {
        var result = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
        try
        {
            result.SetResolution(source.HorizontalResolution, source.VerticalResolution);
            using var g = Graphics.FromImage(result);
            g.Clear(Color.White);
            g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel);
            return result;
        }
        catch { result.Dispose(); throw; }
    }
}
