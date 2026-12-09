using System.Text.RegularExpressions;
using ClipInstant.Domain.Annotations;

namespace ClipInstant.Domain.Workspace;

/// <summary>読み書きする画像ファイルの形式（F1、2026-10-20）。BMPは非圧縮のビットマップ（RAWとは呼ばない）。</summary>
public enum ImageFileFormat
{
    Png,
    Jpeg,
    Gif,
    Bmp,
}

public static class ImageFileFormats
{
    public static readonly IReadOnlyList<ImageFileFormat> All = [ImageFileFormat.Png, ImageFileFormat.Jpeg, ImageFileFormat.Gif, ImageFileFormat.Bmp];

    public static string Extension(ImageFileFormat format) => format switch
    {
        ImageFileFormat.Jpeg => ".jpg",
        ImageFileFormat.Gif => ".gif",
        ImageFileFormat.Bmp => ".bmp",
        _ => ".png",
    };

    public static ImageFileFormat? FromExtension(string? pathOrExtension) => Path.GetExtension(pathOrExtension)?.ToLowerInvariant() switch
    {
        ".png" => ImageFileFormat.Png,
        ".jpg" or ".jpeg" or ".jpe" => ImageFileFormat.Jpeg,
        ".gif" => ImageFileFormat.Gif,
        ".bmp" or ".dib" => ImageFileFormat.Bmp,
        _ => null,
    };

    /// <summary>settings.jsonの値。</summary>
    public static string ToValue(ImageFileFormat format) => format switch
    {
        ImageFileFormat.Jpeg => "jpeg",
        ImageFileFormat.Gif => "gif",
        ImageFileFormat.Bmp => "bmp",
        _ => "png",
    };

    public static ImageFileFormat? Parse(string? value) => value switch
    {
        "png" => ImageFileFormat.Png,
        "jpeg" => ImageFileFormat.Jpeg,
        "gif" => ImageFileFormat.Gif,
        "bmp" => ImageFileFormat.Bmp,
        _ => null,
    };

    /// <summary>同じファイルかどうかの比較用。完全パスへ正規化し、大文字・小文字を区別しない（ドライブ記号とUNC・リンクの違いは見分けない）。</summary>
    public static string Normalize(string path) => Path.GetFullPath(path);

    public static bool SamePath(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// タブと読み込み元・保存先ファイルの結び付け（2026-10-20）。履歴の各状態が参照し、貼り付けは結び付けを外す（Undoで戻る）。
/// SavedImage・SavedPendingは最後に読み込んだ・保存した時点の現在画像と一時注釈で、変更ありの判定に使う。
/// LastWriteUtcは外部での変更の検出に使う。
/// </summary>
public sealed record FileBinding(string Path, ImageFileFormat Format, Guid SavedImage, Annotation? SavedPending, DateTime LastWriteUtc)
{
    public string FileName => System.IO.Path.GetFileName(Path);
}

/// <summary>一括保存の新規ファイルの連番（image-001.png）。既存のファイルは上書きせず、同じ基本名の最大番号の次から振る。</summary>
public static class SerialFileNames
{
    public const int MinDigits = 3;

    /// <summary>basePathの拡張子を除いた名前を基本名にする。末尾の「-数字」は番号とみなして外す。</summary>
    public static string Stem(string basePath)
    {
        var name = Path.GetFileNameWithoutExtension(basePath);
        var match = Regex.Match(name, @"^(.*\S)-\d+$");
        return match.Success ? match.Groups[1].Value : name;
    }

    /// <summary>existingNames（フォルダ内のファイル名）を見て、count件の連番のパスを返す。拡張子が違っても同じ番号は使わない。</summary>
    public static IReadOnlyList<string> Next(string basePath, ImageFileFormat format, int count, IEnumerable<string> existingNames)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(basePath)) ?? "";
        var stem = Stem(basePath);
        var pattern = new Regex("^" + Regex.Escape(stem) + @"-(\d+)\.[^.]+$", RegexOptions.IgnoreCase);
        var max = 0;
        foreach (var name in existingNames)
        {
            var m = pattern.Match(name);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n > max) max = n;
        }

        var extension = ImageFileFormats.Extension(format);
        return Enumerable.Range(max + 1, count)
            .Select(n => Path.Combine(folder, $"{stem}-{n.ToString().PadLeft(MinDigits, '0')}{extension}"))
            .ToList();
    }
}

/// <summary>ファイル名の自然順（image2 &lt; image10）。開く順に使う。</summary>
public sealed class NaturalFileNameComparer : IComparer<string>
{
    public static readonly NaturalFileNameComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        var a = Path.GetFileName(x) ?? "";
        var b = Path.GetFileName(y) ?? "";
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                var si = i;
                var sj = j;
                while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                var na = a[si..i].TrimStart('0');
                var nb = b[sj..j].TrimStart('0');
                var c = na.Length != nb.Length ? na.Length.CompareTo(nb.Length) : string.CompareOrdinal(na, nb);
                if (c != 0) return c;
                continue;
            }

            var d = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
            if (d != 0) return d;
            i++;
            j++;
        }

        var rest = (a.Length - i).CompareTo(b.Length - j);
        return rest != 0 ? rest : string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
    }
}
