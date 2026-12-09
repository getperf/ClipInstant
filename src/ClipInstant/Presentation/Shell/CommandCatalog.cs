using ClipInstant.Application.Commands;
using ClipInstant.Presentation.Theming;

namespace ClipInstant.Presentation.Shell;

/// <summary>コマンドの表示用メタ情報。表示文字列キーは「command.」＋コマンドID。</summary>
public sealed record CommandUi(string Id, char? Glyph = null, string? ShortcutText = null)
{
    public string TextKey => "command." + Id;
}

/// <summary>メニュー・リボン・ショートカットの割当。どの経路も同じコマンドIDで共通窓口へ届ける。</summary>
public static class CommandCatalog
{
    public static readonly IReadOnlyDictionary<string, CommandUi> All = new[]
    {
        new CommandUi(CommandIds.NewTab, null, "Ctrl+T"),
        new CommandUi(CommandIds.DeleteTab, null, "Ctrl+W"),
        new CommandUi(CommandIds.FileOpen, null, "Ctrl+O"),
        new CommandUi(CommandIds.FileSave, null, "Ctrl+S"),
        new CommandUi(CommandIds.FileSaveAs, null, "Ctrl+Shift+S"),
        new CommandUi(CommandIds.FileSaveAll),
        new CommandUi(CommandIds.OpenSettings, GlyphIcons.Settings, "Ctrl+,"),
        new CommandUi(CommandIds.Exit),
        new CommandUi(CommandIds.Undo, GlyphIcons.Undo, "Ctrl+Z"),
        new CommandUi(CommandIds.Redo, GlyphIcons.Redo, "Ctrl+Y"),
        new CommandUi(CommandIds.Paste, GlyphIcons.Paste, "Ctrl+V"),
        new CommandUi(CommandIds.PasteReplace),
        new CommandUi(CommandIds.Copy, GlyphIcons.Copy, "Ctrl+C"),
        new CommandUi(CommandIds.CopyAll, GlyphIcons.CopyAll, "Ctrl+Shift+C"),
        new CommandUi(CommandIds.SelectAll, null, "Ctrl+A"),
        new CommandUi(CommandIds.Crop, GlyphIcons.Crop),
        new CommandUi(CommandIds.Mosaic, GlyphIcons.Mosaic),
        new CommandUi(CommandIds.ResizeTool, GlyphIcons.Resize),
        new CommandUi(CommandIds.RotateTool, GlyphIcons.Rotate),
        new CommandUi(CommandIds.ToolText, GlyphIcons.Text),
        new CommandUi(CommandIds.ToolArrow, GlyphIcons.Arrow),
        new CommandUi(CommandIds.ToolBox, GlyphIcons.Box),
        new CommandUi(CommandIds.ZoomOut, GlyphIcons.ZoomOut, "Ctrl+-"),
        new CommandUi(CommandIds.ZoomIn, GlyphIcons.ZoomIn, "Ctrl++"),
        new CommandUi(CommandIds.ZoomFit, GlyphIcons.Fit, "Ctrl+0"),
        new CommandUi(CommandIds.Scroll),
        new CommandUi(CommandIds.ToggleList, null, "Ctrl+L"),
        new CommandUi(CommandIds.OpenLogFolder),
        new CommandUi(CommandIds.About),
    }.ToDictionary(c => c.Id);

    /// <summary>メニュー構成（S4）。nullは区切り線。</summary>
    public static readonly IReadOnlyList<(string TextKey, string?[] Items)> Menus =
    [
        // ファイルの導線はメニューと右クリックだけに置き、リボンには置かない（F1、2026-10-20）。一括保存はショートカットなし。
        ("menu.file", [CommandIds.NewTab, CommandIds.DeleteTab, null, CommandIds.FileOpen, null, CommandIds.FileSave, CommandIds.FileSaveAs, CommandIds.FileSaveAll, null, CommandIds.OpenSettings, null, CommandIds.Exit]),
        // 編集メニューはリボンのまとまりに合わせる（2026-10-25）: 貼り付け・コピー・切り抜き｜モザイク・注釈｜リサイズ・回転（2026-11-10）。
        ("menu.edit", [CommandIds.Undo, CommandIds.Redo, null, CommandIds.Paste, CommandIds.PasteReplace, null, CommandIds.Copy, CommandIds.CopyAll, CommandIds.SelectAll, CommandIds.Crop, null, CommandIds.Mosaic, CommandIds.ToolText, CommandIds.ToolArrow, CommandIds.ToolBox, null, CommandIds.ResizeTool, CommandIds.RotateTool]),
        ("menu.view", [CommandIds.ZoomOut, CommandIds.ZoomIn, CommandIds.ZoomFit, CommandIds.Scroll, null, CommandIds.ToggleList]),
        ("menu.help", [CommandIds.OpenLogFolder, CommandIds.About]),
    ];

    /// <summary>
    /// 1段の小型リボン。nullは区切り線。スクロールはリボンに置かない（表示メニュー・画像上の右クリック・Space+ドラッグ、2026-10-22）。設定（歯車）は右端に別途置く。各ボタンはアイコンの下にラベルを置く。
    /// 2026-10-25: 切り抜きをコピーのまとまりへ、モザイクを注釈のまとまりの先頭へ、リサイズを右端の単独のまとまりへ移した（狭い幅では先にあふれる）。同日、表示（全体表示・縮小・拡大）を元に戻すの前へ移した。
    /// 2026-11-10: 回転（1つのボタン、左右90°は設定バー）をリサイズの右（同じまとまり）に置いた。狭い幅では回転から先にあふれる。
    /// </summary>
    public static readonly IReadOnlyList<string?> Ribbon =
    [
        CommandIds.Paste, CommandIds.Copy, CommandIds.CopyAll, CommandIds.Crop, null,
        CommandIds.ZoomFit, CommandIds.ZoomOut, CommandIds.ZoomIn, null,
        CommandIds.Undo, CommandIds.Redo, null,
        CommandIds.Mosaic, CommandIds.ToolText, CommandIds.ToolArrow, CommandIds.ToolBox, null,
        CommandIds.ResizeTool, CommandIds.RotateTool,
    ];

    public static readonly IReadOnlyDictionary<Keys, string> Shortcuts = new Dictionary<Keys, string>
    {
        [Keys.Control | Keys.T] = CommandIds.NewTab,
        [Keys.Control | Keys.W] = CommandIds.DeleteTab,
        [Keys.Control | Keys.L] = CommandIds.ToggleList,
        [Keys.Control | Keys.Tab] = CommandIds.NextTab,
        [Keys.Control | Keys.Shift | Keys.Tab] = CommandIds.PreviousTab,
        [Keys.Control | Keys.Next] = CommandIds.NextTab,
        [Keys.Control | Keys.PageUp] = CommandIds.PreviousTab,
        [Keys.Control | Keys.O] = CommandIds.FileOpen,
        [Keys.Control | Keys.S] = CommandIds.FileSave,
        [Keys.Control | Keys.Shift | Keys.S] = CommandIds.FileSaveAs,
        [Keys.Control | Keys.Oemcomma] = CommandIds.OpenSettings,
        [Keys.Control | Keys.Z] = CommandIds.Undo,
        [Keys.Control | Keys.Y] = CommandIds.Redo,
        [Keys.Control | Keys.V] = CommandIds.Paste,
        [Keys.Control | Keys.C] = CommandIds.Copy,
        [Keys.Control | Keys.Shift | Keys.C] = CommandIds.CopyAll,
        [Keys.Control | Keys.A] = CommandIds.SelectAll,
        [Keys.Control | Keys.OemMinus] = CommandIds.ZoomOut,
        [Keys.Control | Keys.Subtract] = CommandIds.ZoomOut,
        [Keys.Control | Keys.Oemplus] = CommandIds.ZoomIn,
        [Keys.Control | Keys.Shift | Keys.Oemplus] = CommandIds.ZoomIn,
        [Keys.Control | Keys.Add] = CommandIds.ZoomIn,
        [Keys.Control | Keys.D0] = CommandIds.ZoomFit,
        [Keys.Control | Keys.NumPad0] = CommandIds.ZoomFit,
    };
}
