using System.Drawing.Imaging;
using ClipInstant.Application.Memory;
using System.Runtime.InteropServices;
using ClipInstant.Application.Ports;
using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Editing;

namespace ClipInstant.Infrastructure.Imaging;

public sealed class BitmapPixels(Bitmap bitmap) : IImagePixels
{
    public Bitmap Bitmap { get; } = bitmap;
    public int Width => Bitmap.Width;
    public int Height => Bitmap.Height;
    public void Dispose() => Bitmap.Dispose();
}

/// <summary>画素の所有・解放。容量判定は確保前に共通の受付へ問い合わせる。</summary>
public sealed class BitmapImageStore(long budgetBytes = long.MaxValue, IMemoryAdmission? memory = null) : IImageStore
{
    private readonly Dictionary<Guid, IImagePixels> _images = [];
    private long _bytes;
    public int Count => _images.Count;
    public long Bytes => _bytes;
    public bool TryAdd(IImagePixels image, IReadOnlySet<Guid> retained, out Guid id)
    {
        id = Guid.Empty;
        if (image.Width <= 0 || image.Height <= 0) return false;
        if (!MemoryPolicy.AllowsImage(image.Width, image.Height)) return false;
        var bytes = SizeOf(image);
        // 追加後に解放される画像（履歴の上限外・Redo分岐）は数えない。
        var kept = _images.Where(p => retained.Contains(p.Key)).Sum(p => SizeOf(p.Value));
        if (bytes > budgetBytes - kept) return false;
        id = Guid.NewGuid();
        _images.Add(id, image);
        _bytes += bytes;
        return true;
    }
    public IImagePixels Crop(Guid id, PixelRect rect)
    {
        var source = FindBitmap(id) ?? throw new ArgumentException("Unknown image.", nameof(id));
        if (!new PixelRect(0, 0, source.Width, source.Height).Contains(rect)) throw new ArgumentOutOfRangeException(nameof(rect));
        Demand("crop", rect.Width, rect.Height, checked((long)rect.Width * 4));
        return new BitmapPixels(Copy(source, rect));
    }
    /// <summary>
    /// 保持画像の複製へ注釈を描いた新しい画素。areaがあれば合成後にその範囲を切り出す（コピー用）。元画像は変更しない。
    /// 透過を保つ（32bppArgbのまま描く）。
    /// </summary>
    public IImagePixels Render(Guid id, Annotation annotation, PixelRect? area = null)
    {
        var source = FindBitmap(id) ?? throw new ArgumentException("Unknown image.", nameof(id));
        var bounds = new PixelRect(0, 0, source.Width, source.Height);
        if (area is { } a && !bounds.Contains(a)) throw new ArgumentOutOfRangeException(nameof(area));
        Demand("render", source.Width, source.Height, checked((long)source.Width * 4 + (area is { } cut ? (long)cut.Width * cut.Height * 4 : 0)));
        var composed = Copy(source, bounds);
        try
        {
            using (var g = Graphics.FromImage(composed)) AnnotationRenderer.Draw(g, annotation);
            if (area is not { } part || part == bounds) return new BitmapPixels(composed);
            using (composed) return new BitmapPixels(Copy(composed, part));
        }
        catch { composed.Dispose(); throw; }
    }
    /// <summary>
    /// 保持画像の複製の範囲内へモザイクをかける（2026-10-19）。ブロックは範囲の左上を起点に並べ、端の半端なブロックは範囲内の画素だけで平均する。
    /// 平均は透過値で重み付けし（透明部分の色を混ぜない）、範囲外の画素は変えない。
    /// </summary>
    public IImagePixels Mosaic(Guid id, PixelRect area, int block)
    {
        var source = FindBitmap(id) ?? throw new ArgumentException("Unknown image.", nameof(id));
        var bounds = new PixelRect(0, 0, source.Width, source.Height);
        if (!bounds.Contains(area)) throw new ArgumentOutOfRangeException(nameof(area));
        ArgumentOutOfRangeException.ThrowIfLessThan(block, 1);
        Demand("mosaic", source.Width, source.Height, checked((long)area.Width * area.Height * 4 + (long)source.Width * 4));
        var result = Copy(source, bounds);
        try
        {
            var data = result.LockBits(new Rectangle(area.X, area.Y, area.Width, area.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                var row = data.Width * 4;
                var bytes = new byte[row * data.Height];
                for (var y = 0; y < data.Height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, bytes, y * row, row);
                Pixelate(bytes, data.Width, data.Height, block);
                for (var y = 0; y < data.Height; y++) Marshal.Copy(bytes, y * row, data.Scan0 + y * data.Stride, row);
            }
            finally { result.UnlockBits(data); }
            return new BitmapPixels(result);
        }
        catch { result.Dispose(); throw; }
    }
    /// <summary>
    /// 保持画像を指定の寸法へ描き直す（2026-10-19、補間は高品質bicubic固定）。端の外側に背景色が混ざらないよう端の画素を折り返して補間する。
    /// GDI+は乗算済みの透過で補間するため、半透明の縁で色が黒ずまない。元画像は変更しない。
    /// </summary>
    public IImagePixels Resize(Guid id, PixelSize size)
    {
        var source = FindBitmap(id) ?? throw new ArgumentException("Unknown image.", nameof(id));
        if (size.Width < 1 || size.Height < 1) throw new ArgumentOutOfRangeException(nameof(size));
        Demand("resize", size.Width, size.Height);
        var result = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        try
        {
            result.SetResolution(source.HorizontalResolution, source.VerticalResolution);
            using var g = Graphics.FromImage(result);
            using var edges = new ImageAttributes();
            edges.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.DrawImage(source, new Rectangle(0, 0, size.Width, size.Height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, edges);
            return new BitmapPixels(result);
        }
        catch { result.Dispose(); throw; }
    }
    /// <summary>
    /// 保持画像を90°回す（2026-11-10）。画素を並べ替えるだけで補間せず、透過を保つ。解像度情報は縦横を入れ替えて引き継ぐ。元画像は変更しない。
    /// </summary>
    public IImagePixels Rotate(Guid id, bool clockwise)
    {
        var source = FindBitmap(id) ?? throw new ArgumentException("Unknown image.", nameof(id));
        Demand("rotate", source.Height, source.Width);
        var result = Copy(source, new PixelRect(0, 0, source.Width, source.Height));
        try
        {
            result.RotateFlip(clockwise ? RotateFlipType.Rotate90FlipNone : RotateFlipType.Rotate270FlipNone);
            result.SetResolution(source.VerticalResolution, source.HorizontalResolution);
            return new BitmapPixels(result);
        }
        catch { result.Dispose(); throw; }
    }
    /// <summary>BGRA（非乗算）の画素をblock四方ごとに平均で塗る。色は透過値で重み付けし、全透明のブロックは透明のまま。</summary>
    internal static void Pixelate(byte[] bgra, int width, int height, int block)
    {
        for (var by = 0; by < height; by += block)
        {
            var bottom = Math.Min(by + block, height);
            for (var bx = 0; bx < width; bx += block)
            {
                var right = Math.Min(bx + block, width);
                long a = 0, r = 0, g = 0, b = 0;
                for (var y = by; y < bottom; y++)
                    for (var x = bx; x < right; x++)
                    {
                        var i = (y * width + x) * 4;
                        var alpha = bgra[i + 3];
                        a += alpha;
                        b += bgra[i] * alpha;
                        g += bgra[i + 1] * alpha;
                        r += bgra[i + 2] * alpha;
                    }
                var count = (right - bx) * (bottom - by);
                byte pa = (byte)((a + count / 2) / count);
                byte pb = a == 0 ? (byte)0 : (byte)((b + a / 2) / a), pg = a == 0 ? (byte)0 : (byte)((g + a / 2) / a), pr = a == 0 ? (byte)0 : (byte)((r + a / 2) / a);
                for (var y = by; y < bottom; y++)
                    for (var x = bx; x < right; x++)
                    {
                        var i = (y * width + x) * 4;
                        bgra[i] = pb;
                        bgra[i + 1] = pg;
                        bgra[i + 2] = pr;
                        bgra[i + 3] = pa;
                    }
            }
        }
    }
    private static Bitmap Copy(Bitmap source, PixelRect rect)
    {
        // 補間・合成を通さず行単位で画素を写す（透過値も含めて元と一致させる）。
        var result = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        try
        {
            result.SetResolution(source.HorizontalResolution, source.VerticalResolution);
            var from = source.LockBits(new Rectangle(rect.X, rect.Y, rect.Width, rect.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var to = result.LockBits(new Rectangle(0, 0, rect.Width, rect.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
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
            finally { source.UnlockBits(from); }
            return result;
        }
        catch { result.Dispose(); throw; }
    }
    public IImagePixels? Find(Guid id) => _images.GetValueOrDefault(id);
    public Bitmap? FindBitmap(Guid id) => _images.GetValueOrDefault(id) is BitmapPixels pixels ? pixels.Bitmap : null;
    public void RetainOnly(IReadOnlySet<Guid> ids)
    {
        foreach (var id in _images.Keys.Where(id => !ids.Contains(id)).ToArray())
        {
            var image = _images[id];
            _bytes -= SizeOf(image);
            _images.Remove(id);
            image.Dispose();
        }
    }
    public void Dispose() => RetainOnly(new HashSet<Guid>());
    private void Demand(string operation, int width, int height, long temporary = 0)
    {
        if (!MemoryPolicy.AllowsImage(width, height)) throw new MemoryAdmissionException("image.tooLarge");
        memory?.Demand(operation, checked((long)width * height * 4 + temporary));
    }
    private static long SizeOf(IImagePixels image) => checked((long)image.Width * image.Height * 4);
}
