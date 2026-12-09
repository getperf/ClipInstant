using ClipInstant.Domain.Editing;

namespace ClipInstant.Application.Commands;

/// <summary>メニュー・リボン・キー・右クリックが共通で使う言語非依存のコマンドID。</summary>
public static class CommandIds
{
    /// <summary>貼り付け。対象が空タブならそこへ、画像があれば新しいタブへ（2026-10-25）。</summary>
    public const string Paste = "edit.paste";
    /// <summary>置き換えて貼り付け。対象タブの画像をクリップボードの画像で置き換える（従来の貼り付け）。</summary>
    public const string PasteReplace = "edit.pasteReplace";
    /// <summary>すべて選択（Ctrl+A、2026-10-25）。画面の選択を画像全体にする。選択は画面の一時状態で、画像・履歴は変えない。</summary>
    public const string SelectAll = "edit.selectAll";
    public const string Copy = "edit.copy";
    /// <summary>選択の有無にかかわらず画像全体をコピーする。Copyは選択があれば選択範囲。</summary>
    public const string CopyAll = "edit.copyAll";
    /// <summary>
    /// 順にコピー（暫定L3、2026-11-09）。一覧で選んだ複数の画像を、一覧の順に1回1枚ずつ画像全体でコピーする。
    /// 選んだ組が前回と同じなら続きから、最後の次は先頭へ戻る。DocumentIdsに選んだ画像を渡す。
    /// </summary>
    public const string CopySequence = "edit.copySequence";
    public const string Undo = "edit.undo";
    public const string Redo = "edit.redo";
    public const string Crop = "edit.crop";
    public const string CropWait = "tool.crop";
    /// <summary>選択範囲へモザイクをかける。選択がなければ画面がMosaicWaitへ切り替える。</summary>
    public const string Mosaic = "edit.mosaic";
    /// <summary>モザイクの待機（ドラッグするたびにかける、Esc・再押下まで続く）。</summary>
    public const string MosaicWait = "tool.mosaic";
    /// <summary>直前のモザイクを現在のブロックで作り直す（設定バーの変更）。</summary>
    public const string MosaicAdjust = "mosaic.adjust";
    /// <summary>リサイズの開始・確定（リボンの押下表示）。開始時に一時注釈を焼き込み、基準画像を記録する。</summary>
    public const string ResizeTool = "tool.resize";
    /// <summary>リサイズ中の寸法を反映する（設定バーの変更）。基準から作り直し、履歴の最上段を置き換える。</summary>
    public const string ResizeApply = "resize.apply";
    /// <summary>回転の待機（2026-11-10、リボン・メニューの1つのボタン）。設定バーに左右90°を出し、Esc・再押下・他の操作まで続く。</summary>
    public const string RotateTool = "tool.rotate";
    /// <summary>画像全体を左（反時計回り）へ90°回す（2026-11-10、設定バーから）。1回で1段積む。一時注釈は先に焼き込む。</summary>
    public const string RotateLeft = "edit.rotateLeft";
    /// <summary>画像全体を右（時計回り）へ90°回す（2026-11-10）。</summary>
    public const string RotateRight = "edit.rotateRight";
    public const string ToolText = "tool.text";
    public const string ToolArrow = "tool.arrow";
    /// <summary>四角い枠の待機（2026-10-22）。矢印と同じく1回描いたら戻る。</summary>
    public const string ToolBox = "tool.box";
    /// <summary>表示中タブの一時注釈を焼き込む（ツール選択の前などに使う）。</summary>
    public const string BakeAnnotation = "annotation.bake";
    public const string ZoomIn = "view.zoomIn";
    public const string ZoomOut = "view.zoomOut";
    public const string ZoomFit = "view.zoomFit";
    /// <summary>画像のスクロール（2026-10-22）。1回のドラッグだけ左ドラッグを表示のスクロールにする。Space+左ドラッグは常に使える。</summary>
    public const string Scroll = "view.scroll";
    public const string ToggleList = "view.list";
    /// <summary>ファイルを開く（複数選択、2026-10-20）。開いていないファイルは新しいタブ、開いているファイルはそのタブを置き換える。</summary>
    public const string FileOpen = "file.open";
    /// <summary>上書き保存。結び付けのないタブでは名前を付けて保存になる。</summary>
    public const string FileSave = "file.save";
    public const string FileSaveAs = "file.saveAs";
    /// <summary>一括保存。変更した結び付け済みのタブは上書き、新規のタブは連番で保存する。</summary>
    public const string FileSaveAll = "file.saveAll";
    /// <summary>
    /// 一覧から他のアプリへファイルとしてドラッグする（暫定L3、2026-11-09）。DocumentIdsの完成画像を一時フォルダへPNGで書き出し、
    /// OSのドラッグ＆ドロップでファイルの一覧として渡す。並べ替えのドラッグがウィンドウの外へ出たときに画面が発行する。
    /// </summary>
    public const string DragOut = "file.dragOut";
    public const string NewTab = "tab.new";
    public const string SelectTab = "tab.select";
    public const string SelectInList = "list.select";
    public const string SelectTarget = "tab.target";
    /// <summary>タブ列・一覧のドラッグでの並べ替え（L1）。履歴に入れない。</summary>
    public const string MoveTab = "tab.move";
    public const string ShowImage = "tab.showImage";
    /// <summary>タブを閉じる（2026-10-20に「タブ削除」から改名、IDは変えない）。確認しない。</summary>
    public const string DeleteTab = "tab.delete";
    public const string DeleteSelectedTabs = "tab.deleteSelected";
    /// <summary>対象より左・右のタブをすべて閉じる。変更ありのファイルを含むときだけ確認する。</summary>
    public const string CloseTabsLeft = "tab.closeLeft";
    public const string CloseTabsRight = "tab.closeRight";
    /// <summary>隣のタブへ移る（Ctrl+Tab・Ctrl+PageDown等、端で回る）。</summary>
    public const string NextTab = "tab.next";
    public const string PreviousTab = "tab.previous";
    public const string OpenSettings = "app.settings";
    public const string OpenLogFolder = "app.openLogFolder";
    public const string About = "app.about";
    public const string Exit = "app.exit";
}

public enum CommandRoute
{
    Menu,
    Ribbon,
    Key,
    Context,
    Tab,
    List,
    Settings,
    /// <summary>Ctrl+マウスホイール（ズーム）。</summary>
    Wheel,
    Drag,
}

public enum CommandResultKind
{
    /// <summary>実処理が成功した。</summary>
    Success,
    /// <summary>未実装のモック。実画像・クリップボードを変更していない。成功として扱わない。</summary>
    Mock,
    /// <summary>前提を満たさないため実行しなかった。</summary>
    Rejected,
    /// <summary>処理中に失敗した。</summary>
    Failure,
}

/// <summary>Selectionは範囲を使うコマンド（切り抜き）へ渡す画像座標の選択。選択自体は一時的なUI状態で履歴に入れない。</summary>
/// <summary>Sizeはリサイズの寸法（resize.applyだけが使う）。</summary>
/// <param name="Index">並べ替えの移した後の位置（tab.move）。</param>
public sealed record CommandRequest(string CommandId, CommandRoute Route, int? DocumentId = null, PixelRect? Selection = null, PixelSize? Size = null, int? Index = null, IReadOnlyList<int>? DocumentIds = null);

/// <summary>表示言語に依存しない結果。表示はメッセージキーと引数から都度生成する。</summary>
public sealed record CommandResult(CommandResultKind Kind, string MessageKey, IReadOnlyList<object>? Args = null, string? ErrorCode = null)
{
    public static CommandResult Success(string messageKey, params object[] args) => new(CommandResultKind.Success, messageKey, args);

    public static CommandResult Mock(string messageKey, params object[] args) => new(CommandResultKind.Mock, messageKey, args);

    public static CommandResult Rejected(string messageKey, string errorCode, params object[] args) =>
        new(CommandResultKind.Rejected, messageKey, args, errorCode);
}

/// <summary>メッセージ引数のうち、表示時に翻訳する文字列キー。</summary>
public sealed record TextRef(string Key);

public sealed record CommandExecutedEventArgs(CommandRequest Request, CommandResult Result);

public static class CommandNames
{
    public static string ToLogValue(this CommandRoute route) => route switch
    {
        CommandRoute.Menu => "menu",
        CommandRoute.Ribbon => "ribbon",
        CommandRoute.Key => "key",
        CommandRoute.Context => "context",
        CommandRoute.Tab => "tab",
        CommandRoute.List => "list",
        CommandRoute.Wheel => "wheel",
        CommandRoute.Drag => "drag",
        _ => "settings",
    };

    public static string ToLogValue(this CommandResultKind kind) => kind switch
    {
        CommandResultKind.Success => "success",
        CommandResultKind.Mock => "mock",
        CommandResultKind.Rejected => "rejected",
        _ => "failure",
    };
}
