using ClipInstant.Domain.Workspace;
using ClipInstant.Presentation.Localization;

namespace ClipInstant.Presentation.Shell;

/// <summary>開く・保存のダイアログと確認（F1、2026-10-20）。内部確認では差し替える。</summary>
public interface IFileDialogs
{
    /// <summary>複数選択できる開くダイアログ。取消ならnull。</summary>
    IReadOnlyList<string>? PickOpen(IWin32Window owner, string? folder);

    /// <summary>保存ダイアログ。既存ファイルの上書き確認はダイアログが行う（overwritePrompt）。取消ならnull。</summary>
    (string Path, ImageFileFormat Format)? PickSave(IWin32Window owner, string? folder, string fileName, ImageFileFormat format, string titleKey, bool overwritePrompt);

    bool Confirm(IWin32Window owner, string message);
}

public sealed class WinFormsFileDialogs(Localizer text) : IFileDialogs
{
    public IReadOnlyList<string>? PickOpen(IWin32Window owner, string? folder)
    {
        using var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Title = text.Plain("dialog.open.title"),
            Filter = $"{text.Plain("dialog.filter.images")}|*.png;*.jpg;*.jpeg;*.jpe;*.gif;*.bmp;*.dib|{text.Plain("dialog.filter.all")}|*.*",
            InitialDirectory = FolderOrPictures(folder),
            RestoreDirectory = true,
        };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileNames : null;
    }

    public (string Path, ImageFileFormat Format)? PickSave(IWin32Window owner, string? folder, string fileName, ImageFileFormat format, string titleKey, bool overwritePrompt)
    {
        var formats = ImageFileFormats.All;
        using var dialog = new SaveFileDialog
        {
            Title = text.Plain(titleKey),
            Filter = string.Join("|", formats.Select(f => $"{text.Plain("dialog.filter." + ImageFileFormats.ToValue(f))}|{Patterns(f)}")),
            FilterIndex = formats.ToList().IndexOf(format) + 1,
            InitialDirectory = FolderOrPictures(folder),
            FileName = fileName,
            AddExtension = true,
            DefaultExt = ImageFileFormats.Extension(format).TrimStart('.'),
            OverwritePrompt = overwritePrompt,
            RestoreDirectory = true,
        };
        if (dialog.ShowDialog(owner) != DialogResult.OK) return null;
        // 入力した拡張子が対応形式ならそれを優先し、なければ選んだ種類の拡張子を付ける。
        var chosen = ImageFileFormats.FromExtension(dialog.FileName) ?? formats[Math.Clamp(dialog.FilterIndex - 1, 0, formats.Count - 1)];
        var path = ImageFileFormats.FromExtension(dialog.FileName) is null ? dialog.FileName + ImageFileFormats.Extension(chosen) : dialog.FileName;
        return (path, chosen);
    }

    public bool Confirm(IWin32Window owner, string message) =>
        MessageBox.Show(owner, message, text.Plain("app.title"), MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1) == DialogResult.OK;

    private static string Patterns(ImageFileFormat format) => format switch
    {
        ImageFileFormat.Jpeg => "*.jpg;*.jpeg;*.jpe",
        ImageFileFormat.Gif => "*.gif",
        ImageFileFormat.Bmp => "*.bmp;*.dib",
        _ => "*.png",
    };

    /// <summary>保存したフォルダがなくなっていればピクチャを使う（保存値は書き換えない）。</summary>
    internal static string FolderOrPictures(string? folder) =>
        folder is not null && Directory.Exists(folder) ? folder : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
}
