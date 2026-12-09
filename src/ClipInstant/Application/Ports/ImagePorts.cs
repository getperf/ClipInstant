using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Editing;
using ClipInstant.Domain.Workspace;

namespace ClipInstant.Application.Ports;

/// <summary>取得元から独立した画素。所有者がDisposeする。</summary>
public interface IImagePixels : IDisposable
{
    int Width { get; }
    int Height { get; }
}
/// <summary>クリップボードから読んだ画像。Filesはファイルの一覧（Explorerでのコピー）のうち対応する拡張子の画像で、あればImageは読まない。</summary>
public sealed record ClipboardImageResult(IImagePixels? Image, string? ErrorCode = null, IReadOnlyList<string>? Files = null);
public interface IClipboardImages
{
    /// <summary>画像ファイルの一覧があればその一覧、なければ透過を保つPNG、なければ標準の画像を読む。</summary>
    ClipboardImageResult ReadImage();
    /// <summary>画素をクリップボードへ書く。成功ならnull、失敗ならエラーコード。画素の所有は移さない。</summary>
    string? WriteImage(IImagePixels image);
}
/// <summary>読み込んだ画素と、中身から判定した形式。Animatedはアニメーションの先頭コマだけを読んだこと。</summary>
public sealed record ImageFileReadResult(IImagePixels? Image, ImageFileFormat Format, DateTime LastWriteUtc, bool Animated = false, string? ErrorCode = null);

/// <summary>画像ファイルの読み書き（F1、2026-10-20）。読み込みは元ファイルをつかんだままにしない。</summary>
public interface IImageFiles
{
    ImageFileReadResult Read(string path);
    /// <summary>同じフォルダの一時ファイルへ書いてから置き換える。成功なら書いた後の更新日時、失敗ならエラーコード。画素の所有は移さない。</summary>
    (DateTime? LastWriteUtc, string? ErrorCode) Write(string path, IImagePixels image, ImageFileFormat format);
    /// <summary>ファイルの中身をそのまま写す（作り直さない）。既にあれば失敗。成功時null、失敗時はエラーコード。</summary>
    string? CopyFile(string source, string destination);
    /// <summary>ファイルの更新日時。ファイルがなければnull。</summary>
    DateTime? LastWriteUtc(string path);
    /// <summary>フォルダ内のファイル名（連番の判定用）。読めなければ空。</summary>
    IReadOnlyList<string> FileNames(string folder);
    /// <summary>フォルダを作る（既にあればそのまま）。成功時null、失敗時はエラーコード。</summary>
    string? CreateFolder(string folder);
    /// <summary>フォルダを中身ごと消す。なければ何もしない。消せなかったものは残す（例外を投げない）。</summary>
    void DeleteFolder(string folder);
}
public interface IImageStore : IDisposable
{
    /// <summary>retainedと追加画像だけが残る前提で予算を判定し、成功時だけ所有を引き取る。</summary>
    bool TryAdd(IImagePixels image, IReadOnlySet<Guid> retained, out Guid id);
    /// <summary>保持画像の範囲を独立した新しい画素へ複製する。元画像は変更しない。</summary>
    IImagePixels Crop(Guid id, PixelRect rect);
    /// <summary>保持画像の複製へ注釈を描いた独立した新しい画素。areaがあれば合成後に切り出す。元画像は変更しない。</summary>
    IImagePixels Render(Guid id, Annotation annotation, PixelRect? area = null);
    /// <summary>保持画像の複製の範囲内へモザイクをかけた独立した新しい画素。寸法は変えず、元画像は変更しない。</summary>
    IImagePixels Mosaic(Guid id, PixelRect area, int block);
    /// <summary>保持画像を指定の寸法へ拡大・縮小した独立した新しい画素。元画像は変更しない。</summary>
    IImagePixels Resize(Guid id, PixelSize size);
    /// <summary>保持画像を90°回した独立した新しい画素（clockwiseで右、そうでなければ左）。幅と高さが入れ替わり、補間しない。元画像は変更しない。</summary>
    IImagePixels Rotate(Guid id, bool clockwise);
    /// <summary>保持画像を借用する。所有はストアに残る。</summary>
    IImagePixels? Find(Guid id);
    void RetainOnly(IReadOnlySet<Guid> ids);
}
