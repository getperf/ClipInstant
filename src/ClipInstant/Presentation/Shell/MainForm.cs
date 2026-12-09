using ClipInstant.Application.Commands;
using ClipInstant.Application.Editing;
using ClipInstant.Application.Files;
using ClipInstant.Application.Ports;
using ClipInstant.Application.Session;
using ClipInstant.Application.Settings;
using ClipInstant.Application.Workspace;
using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Editing;
using ClipInstant.Domain.Workspace;
using ClipInstant.Presentation.Annotations;
using ClipInstant.Presentation.Localization;
using ClipInstant.Presentation.Settings;
using ClipInstant.Presentation.Theming;
using ClipInstant.Presentation.Workspace;

namespace ClipInstant.Presentation.Shell;

public sealed record ShellContext(
    CommandDispatcher Dispatcher,
    WorkspaceService Workspace,
    SettingsService Settings,
    Localizer Text,
    ThemeManager Theme,
    IAppLog Log,
    IFolderLauncher Folders,
    string DataDirectory,
    string LogDirectory,
    string Version, Func<Guid, Bitmap?>? ImageLookup = null,
    ImageEditingCommands? Editing = null, IAnnotationPainter? Painter = null,
    ImageFileService? Files = null, IFileDialogs? FileDialogs = null, SessionService? Session = null);

/// <summary>
/// 初期画面。上からメニュー・小型リボン・ツール設定バー・タブ列・画像／一覧・ステータス。
/// 入力は全て共通窓口（CommandDispatcher）へ渡し、自身では編集状態を持たない。
/// </summary>
public sealed class MainForm : Form
{
    private readonly Icon _applicationIcon;
    private readonly ShellContext _c;
    private readonly MenuStrip _menu = new() { Padding = new Padding(4, 2, 0, 2) };
    private readonly ToolStrip _ribbon = new() { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(4, 2, 4, 2) };
    private readonly ToolPropertyBar _propertyBar = new() { Dock = DockStyle.Top };
    private readonly TabStrip _tabs = new() { Dock = DockStyle.Top };
    private readonly WorkspaceView _view = new() { Dock = DockStyle.Fill };
    private readonly StatusStrip _status = new() { SizingGrip = true };
    /// <summary>一覧の保持の保存を変更から少し遅らせる（暫定K1）。</summary>
    private readonly System.Windows.Forms.Timer _sessionTimer = new() { Interval = SessionService.SaveDelayMs };
    private readonly ToolStripStatusLabel _statusMessage = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel _statusDoc = new() { Tag = ThemeRole.Muted };
    private readonly List<(ToolStripItem Item, string Key, bool Plain, string? Shortcut)> _texts = [];
    private ToolStripMenuItem? _scrollMenuItem; // 「Space+ドラッグ」の表示は言語で変わる
    private readonly List<(ToolStripItem Item, char Glyph)> _glyphItems = [];
    private readonly Dictionary<string, RibbonButton> _ribbonButtons = [];
    private StatusMessage _message = new("status.ready", null, CommandResultKind.Success);
    private SettingsForm? _settingsForm;
    private bool _renderPending;
    private Point? _zoomAnchor; // Ctrl+ホイールのカーソル位置。ズームのコマンドへ1回だけ渡す
    private bool _savingAnnotation; // 注釈の書式・ダイアログの既定値の保存では「設定を変更しました」を出さない
    private bool _fontChecked;
    private bool _mosaicWait; // モザイクの待機（ドラッグするたびにかける）。Esc・再押下・他の操作まで続く
    private bool _rotateWait; // 回転の待機（設定バーの左右90°、2026-11-10）。Esc・再押下・他の操作まで続く

    public MainForm(ShellContext context)
    {
        StartFileDrag = paths => DoDragDrop(new DataObject(DataFormats.FileDrop, paths.ToArray()), DragDropEffects.Copy);
        using (var iconStream = typeof(MainForm).Assembly.GetManifestResourceStream("ClipInstant.AppIcon.ico")
            ?? throw new InvalidOperationException("Missing application icon."))
        {
            _applicationIcon = new Icon(iconStream);
            Icon = _applicationIcon;
        }
        _c = context;
        _view.ImageLookup = context.ImageLookup;
        _view.PendingLookup = tab => context.Editing?.PendingOf(tab.Id);
        _view.ThumbnailPainter = context.Painter;
        _tabs.TabTitle = tab => tab.Source is { } s ? (TabTitle(tab)!, s.Path) : null;
        _view.TabTitle = TabTitle;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        Font = SystemFonts.MessageBoxFont ?? DefaultFont;
        Size = new Size(1000, 700);
        MinimumSize = new Size(480, 360);
        StartPosition = FormStartPosition.WindowsDefaultLocation;

        BuildMenu();
        BuildRibbon();
        _status.Items.AddRange([_statusMessage, _statusDoc]);
        _tabs.TabClicked += (_, id) => Issue(CommandIds.SelectTab, CommandRoute.Tab, id);
        _tabs.TabRightClicked += (_, e) => ShowTargetMenu(e.Id, e.ScreenPoint);
        _tabs.TabCloseRequested += (_, id) => Issue(CommandIds.DeleteTab, CommandRoute.Tab, id);
        _c.Workspace.ConfirmCloseMany = ConfirmCloseMany;
        _tabs.AddClicked += (_, _) => Issue(CommandIds.NewTab, CommandRoute.Tab);
        _tabs.ListClicked += (_, _) => Issue(CommandIds.ToggleList, CommandRoute.Tab);
        _tabs.TabMoveRequested += (_, e) => Issue(CommandIds.MoveTab, CommandRoute.Tab, e.Id, index: e.Index);
        _view.ItemMoveRequested += (_, e) => Issue(CommandIds.MoveTab, CommandRoute.List, e.Id, index: e.Index);
        // 外へ出したタイルが選択に含まれれば選択した全件、含まれなければそのタイルだけを渡す（Explorerと同じ、暫定L3）。
        _view.ItemDragOutRequested += (_, id) => Issue(CommandIds.DragOut, CommandRoute.Drag,
            documentIds: _view.SelectedTiles.Contains(id) ? _view.SelectedTiles : [id]);
        _view.ItemClicked += (_, id) =>
        {
            // ダブルクリックで画像表示へ移った後の2回目のボタン離しは無視する。
            if (_c.Workspace.Model.IsListMode)
            {
                SelectListTile(id, ModifierKeys, CommandRoute.List);
            }
        };
        _view.ItemDoubleClicked += (_, id) => Issue(CommandIds.ShowImage, CommandRoute.List, id);
        _view.ItemRightClicked += (_, e) => ShowTargetMenu(e.Id, e.ScreenPoint, fromList: true);
        _view.SelectionChanged += (_, _) => UpdateDocStatus();
        _view.SelectionCompleted += (_, _) =>
        {
            if (_mosaicWait)
            {
                Issue(CommandIds.Mosaic, CommandRoute.Drag, fromImage: true);
                return;
            }

            if (_propertyBar.Tool != ActiveTool.Crop) return;
            EndCropWait(clearSelection: false);
            Issue(CommandIds.Crop, CommandRoute.Drag, fromImage: true);
        };
        _view.InteractionInterrupted += (_, _) =>
        {
            EndCropWait(clearSelection: true);
            EndMosaicWait();
        };
        // 待機していない押下（新しい範囲の選択・クリック）は直前のモザイクの調整を終える。
        _view.ImagePressed += (_, _) =>
        {
            EndResize();
            if (!_mosaicWait) EndMosaicAdjust();
        };
        _view.ImageContextRequested += (_, p) => ShowImageMenu(p);
        // スクロールのツールは1回動かしたら十字に戻る。動かさないクリックでは戻らない（Space+ドラッグはツールと関係なく使える）。
        _view.Canvas.ScrollEnded += (_, moved) =>
        {
            if (!moved || !_view.Canvas.ScrollArmed) return;
            _view.Canvas.ScrollArmed = false;
            SetMessage(new StatusMessage("status.scroll.done", null, CommandResultKind.Success));
        };
        // 画像を押すとフォーカスが移り、設定バーの欄は入力を確定する。入力途中の値は実行せず元の値に戻す（2026-10-22）。
        _view.Canvas.FocusTaking += (_, _) => _propertyBar.RevertTyping();
        _view.WheelZoomRequested += (_, e) =>
        {
            _zoomAnchor = e.Anchor;
            Issue(e.Direction > 0 ? CommandIds.ZoomIn : CommandIds.ZoomOut, CommandRoute.Wheel);
        };
        ConnectAnnotations();

        // ドッキングは後から追加したものが外側になる。
        Controls.Add(_view);
        Controls.Add(_status);
        Controls.Add(_tabs);
        Controls.Add(_propertyBar);
        Controls.Add(_ribbon);
        Controls.Add(_menu);
        MainMenuStrip = _menu;

        RegisterShellCommands();
        _c.Dispatcher.Executed += OnCommandExecuted;
        _c.Workspace.Changed += OnWorkspaceChanged;
        _c.Text.LanguageChanged += OnLanguageChanged;
        _c.Theme.Changed += OnThemeChanged;
        _c.Settings.Persisted += OnSettingsPersisted;
        _c.Settings.Changed += OnSettingsChanged;
        _view.SetThumbnailStep((int)_c.Settings.Current.ListThumbnailSize);
        _c.Log.OutputFailed += OnLogOutputFailed;
        if (_c.Session is { } session)
        {
            session.Dirty += OnSessionDirty;
            session.Notice += OnSessionNotice;
            _sessionTimer.Tick += (_, _) =>
            {
                _sessionTimer.Stop();
                session.Save("change");
            };
        }

        _propertyBar.SetListMode(_c.Workspace.Model.IsListMode, _c.Text);
        _propertyBar.SetTool(ActiveTool.None, _c.Text);
        RenderWorkspace();
        ApplyTexts();
        ApplyTheme();
    }

    /// <summary>終了理由（ログ用）。user / autoExit / crash / windowsShutdown / externalClose（WM_CLOSE等）。</summary>
    public string ExitReason { get; private set; } = "user";

    internal ToolPropertyBar PropertyBar => _propertyBar;

    internal MenuStrip MenuBar => _menu;

    internal TabStrip TabBar => _tabs;

    internal ToolStrip Ribbon => _ribbon;

    internal string StatusText => _statusMessage.Text ?? string.Empty;

    /// <summary>起動時の通知（設定読込の異常・ログ出力不能）を表示する。</summary>
    public void ShowStartupNotices()
    {
        if (_c.Session?.StartupNotice is { } restored)
        {
            SetMessage(new StatusMessage(restored.MessageKey, restored.Args, restored.Kind));
        }

        var notice = SettingsNotice(_c.Settings.LoadResult);
        if (notice is not null)
        {
            SetMessage(notice);
        }

        if (_c.Log.IsFailed)
        {
            SetMessage(new StatusMessage("status.log.failed", null, CommandResultKind.Failure));
        }
    }

    public void RequestClose(string reason)
    {
        ExitReason = reason;
        Close();
    }

    /// <summary>
    /// 切り抜き・コピーには表示中の選択を渡す。タブ・一覧の右クリックは表示していない画像が対象になりうるため渡さない（全体コピー）。
    /// 選択は画面側の一時状態で、他のコマンドへは渡さない。
    /// </summary>
    public CommandResult Issue(string commandId, CommandRoute route, int? documentId = null, bool fromImage = false, PixelSize? size = null, int? index = null, IReadOnlyList<int>? documentIds = null)
    {
        // 一覧で複数を選んでいるときのコピー（キー・メニュー・リボン）は、選んだ画像を順に1枚ずつコピーする（暫定L3）。
        if (commandId is CommandIds.Copy or CommandIds.CopyAll && documentId is null && _c.Workspace.Model.IsListMode && _view.SelectedTiles.Count > 1)
        {
            commandId = CommandIds.CopySequence;
            documentIds = _view.SelectedTiles;
        }
        // 入力中の文字は、どのコマンドの前にも入力を終えて一時注釈にする（コピーにも含める）。
        _view.Canvas.CommitTextEdit();
        // スクロールのツールは他のどのコマンドでも解除する（選び直しは待機を続ける）。
        if (commandId != CommandIds.Scroll) _view.Canvas.ScrollArmed = false;
        // ファイルを開くは貼り付けと同じく画像を差し替えるので、ツール・待機・調整を終える。
        if (commandId == CommandIds.FileOpen) EndForReplace();
        if (commandId is CommandIds.Paste or CommandIds.PasteReplace or CommandIds.RotateLeft or CommandIds.RotateRight or CommandIds.RotateTool or CommandIds.SelectAll or CommandIds.Undo or CommandIds.Redo or CommandIds.Crop or CommandIds.CropWait or CommandIds.Mosaic or CommandIds.MosaicWait
            or CommandIds.NewTab or CommandIds.SelectTab or CommandIds.MoveTab or CommandIds.ToggleList or CommandIds.ShowImage or CommandIds.DeleteTab or CommandIds.DeleteSelectedTabs or CommandIds.CloseTabsLeft or CommandIds.CloseTabsRight or CommandIds.NextTab or CommandIds.PreviousTab or CommandIds.SelectTarget)
            SetAnnotationTool(AnnotationTool.None);
        if (commandId == CommandIds.Crop && route != CommandRoute.Drag &&
            (_propertyBar.Tool == ActiveTool.Crop || _view.Selection is null))
            commandId = CommandIds.CropWait;
        if (commandId == CommandIds.Mosaic && route != CommandRoute.Drag && (_mosaicWait || _view.Selection is null))
            commandId = CommandIds.MosaicWait;
        if (commandId is CommandIds.Paste or CommandIds.PasteReplace or CommandIds.RotateLeft or CommandIds.RotateRight or CommandIds.RotateTool or CommandIds.SelectAll or CommandIds.Undo or CommandIds.Redo or CommandIds.MosaicWait or CommandIds.ResizeTool
            or CommandIds.NewTab or CommandIds.SelectTab or CommandIds.MoveTab or CommandIds.ToggleList or CommandIds.ShowImage or CommandIds.DeleteTab or CommandIds.DeleteSelectedTabs or CommandIds.CloseTabsLeft or CommandIds.CloseTabsRight or CommandIds.NextTab or CommandIds.PreviousTab or CommandIds.SelectTarget
            || IsAnnotationTool(commandId))
            EndCropWait(clearSelection: true);
        // モザイクの待機と直前のモザイクの調整は、別のツール・画像の差し替え・タブの切替で終える（2026-10-19）。
        if (commandId is CommandIds.Paste or CommandIds.PasteReplace or CommandIds.RotateLeft or CommandIds.RotateRight or CommandIds.RotateTool or CommandIds.SelectAll or CommandIds.Undo or CommandIds.Redo or CommandIds.Crop or CommandIds.CropWait or CommandIds.ResizeTool
            or CommandIds.NewTab or CommandIds.SelectTab or CommandIds.MoveTab or CommandIds.ToggleList or CommandIds.ShowImage or CommandIds.DeleteTab or CommandIds.DeleteSelectedTabs or CommandIds.CloseTabsLeft or CommandIds.CloseTabsRight or CommandIds.NextTab or CommandIds.PreviousTab or CommandIds.SelectTarget
            || IsAnnotationTool(commandId))
        {
            EndMosaicWait();
            EndMosaicAdjust();
        }

        // リサイズは他の編集・ツール・タブの操作の前に、その時点の結果で確定する（tool.resizeは自身で切り替える）。
        if (commandId is CommandIds.Paste or CommandIds.PasteReplace or CommandIds.RotateLeft or CommandIds.RotateRight or CommandIds.RotateTool or CommandIds.SelectAll or CommandIds.Undo or CommandIds.Redo or CommandIds.Crop or CommandIds.CropWait or CommandIds.Mosaic or CommandIds.MosaicWait
            or CommandIds.NewTab or CommandIds.SelectTab or CommandIds.MoveTab or CommandIds.ToggleList or CommandIds.ShowImage or CommandIds.DeleteTab or CommandIds.DeleteSelectedTabs or CommandIds.CloseTabsLeft or CommandIds.CloseTabsRight or CommandIds.NextTab or CommandIds.PreviousTab or CommandIds.SelectTarget
            || IsAnnotationTool(commandId))
            EndResize();
        // 回転の待機は、設定バーの左右・元に戻す・やり直し・表示とコピーの操作では続け、他のツール・画像の差し替え・タブの操作で終える。
        if (commandId is CommandIds.Paste or CommandIds.PasteReplace or CommandIds.SelectAll or CommandIds.Crop or CommandIds.CropWait or CommandIds.Mosaic or CommandIds.MosaicWait or CommandIds.ResizeTool or CommandIds.FileOpen
            or CommandIds.NewTab or CommandIds.SelectTab or CommandIds.MoveTab or CommandIds.ToggleList or CommandIds.ShowImage or CommandIds.DeleteTab or CommandIds.DeleteSelectedTabs or CommandIds.CloseTabsLeft or CommandIds.CloseTabsRight or CommandIds.NextTab or CommandIds.PreviousTab or CommandIds.SelectTarget
            || IsAnnotationTool(commandId))
            EndRotateWait();
        var target = documentId ?? _c.Workspace.Model.SelectedId;
        var usesSelection = commandId is CommandIds.Crop or CommandIds.Mosaic or CommandIds.Copy
            && target == _c.Workspace.Model.SelectedId
            && (fromImage || route is CommandRoute.Menu or CommandRoute.Ribbon or CommandRoute.Key);
        return _c.Dispatcher.Execute(new CommandRequest(commandId, route, target, usesSelection ? _view.Selection : null, size, index, documentIds));
    }

    /// <summary>注釈ツール（文字・矢印・四角）。待機・リサイズ・モザイクの終え方を同じにするため、条件ではこの一覧を使う。</summary>
    private static bool IsAnnotationTool(string commandId) => commandId is CommandIds.ToolText or CommandIds.ToolArrow or CommandIds.ToolBox;

    internal WorkspaceView View => _view;

    internal static StatusMessage? SettingsNotice(SettingsLoadResult load) => load.Status switch
    {
        SettingsLoadStatus.InvalidValues => new("status.settings.load.invalid", [string.Join(", ", load.InvalidKeys)], CommandResultKind.Rejected),
        SettingsLoadStatus.CorruptRecovered => new("status.settings.load.corrupt", null, CommandResultKind.Rejected),
        SettingsLoadStatus.CorruptBackupFailed => new("status.settings.load.corruptBackupFailed", null, CommandResultKind.Failure),
        SettingsLoadStatus.FutureVersion => new("status.settings.load.future", null, CommandResultKind.Rejected),
        SettingsLoadStatus.ReadFailed => new("status.settings.load.readFailed", null, CommandResultKind.Failure),
        _ => null,
    };

    /// <summary>ショートカットを共通窓口へ渡す。割当がなければfalse。</summary>
    internal bool HandleShortcut(Keys keyData)
    {
        var canvas = _view.Canvas;
        // 文字入力中のキーは入力欄のもの（Ctrl+V・Ctrl+Zも入力欄で扱う）。Escだけ取消に使う。
        if (canvas.IsEditingText)
        {
            if (keyData != Keys.Escape) return false;
            canvas.CancelTextEdit();
            return true;
        }

        // 数値欄・フォント欄の入力中は、Enter・Delete・Backspaceを一時注釈の操作にしない。
        if (_propertyBar.TypingInField && keyData is Keys.Enter or Keys.Delete or Keys.Back) return false;
        if (_c.Workspace.Model.IsListMode && !_propertyBar.TypingInField && ListKey(keyData)) return true;
        if (!_c.Workspace.Model.IsListMode && !_propertyBar.TypingInField && keyData is Keys.Left or Keys.Right) return ImageTabKey(keyData == Keys.Right);
        if (keyData == Keys.Escape && canvas.ScrollArmed)
        {
            canvas.ScrollArmed = false;
            SetMessage(new StatusMessage("status.scroll.cancelled", null, CommandResultKind.Success));
            return true;
        }

        if (keyData == Keys.Escape && canvas.Tool != AnnotationTool.None)
        {
            SetAnnotationTool(AnnotationTool.None);
            SetMessage(new StatusMessage("status.tool.cancelled", null, CommandResultKind.Success));
            return true;
        }

        if (canvas.PendingSelected && keyData == Keys.Delete && _c.Editing is { } editing)
        {
            editing.SetPending(_c.Workspace.Model.SelectedId, null);
            SetMessage(new StatusMessage("status.annotation.discarded", null, CommandResultKind.Success));
            return true;
        }

        // Enter・Escは選択を解くだけで焼き込まない。
        if (canvas.PendingSelected && keyData is Keys.Enter or Keys.Escape)
        {
            canvas.SelectPending(false);
            return true;
        }

        if (keyData == Keys.Escape && EndResize())
        {
            SetMessage(new StatusMessage("status.resize.confirmed", null, CommandResultKind.Success));
            return true;
        }

        if (keyData == Keys.Escape && _rotateWait)
        {
            Issue(CommandIds.RotateTool, CommandRoute.Key);
            return true;
        }

        if (keyData == Keys.Escape && _mosaicWait)
        {
            Issue(CommandIds.MosaicWait, CommandRoute.Key);
            return true;
        }

        if (keyData == Keys.Escape && EndMosaicAdjust())
        {
            SetMessage(new StatusMessage("status.mosaic.fixed", null, CommandResultKind.Success));
            return true;
        }

        if (keyData == Keys.Escape && _propertyBar.Tool == ActiveTool.Crop)
        {
            Issue(CommandIds.CropWait, CommandRoute.Key);
            return true;
        }
        if (keyData == Keys.Escape && _view.Selection is not null)
        {
            _view.ClearSelection();
            return true;
        }

        // 取り消すものが残っていない画像表示のEscは一覧へ戻る（一覧のEnterの逆、L1）。数値欄・フォント欄の入力中は除く。
        if (keyData == Keys.Escape && !_c.Workspace.Model.IsListMode && !_propertyBar.TypingInField)
        {
            Issue(CommandIds.ToggleList, CommandRoute.Key);
            return true;
        }

        // 数値欄・フォント欄の入力中のCtrl+Aは欄の全選択に使う。
        if (_propertyBar.TypingInField && keyData == (Keys.Control | Keys.A)) return false;
        if (!CommandCatalog.Shortcuts.TryGetValue(keyData, out var commandId))
        {
            return false;
        }

        Issue(commandId, CommandRoute.Key);
        return true;
    }

    /// <summary>一覧のキー（L1）。矢印・Home・Endで選択を移し、Enterで画像表示、Deleteで閉じる。</summary>
    private bool ListKey(Keys keyData)
    {
        var model = _c.Workspace.Model;
        switch (keyData)
        {
            case Keys.Control | Keys.A:
                _view.SelectAllTiles();
                return true;
            case Keys.Enter:
                Issue(CommandIds.ShowImage, CommandRoute.Key, model.SelectedId);
                return true;
            case Keys.Delete:
                Issue(CommandIds.DeleteSelectedTabs, CommandRoute.Key, documentIds: _view.SelectedTiles);
                return true;
            case Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End:
            case (Keys.Shift | Keys.Left) or (Keys.Shift | Keys.Right) or (Keys.Shift | Keys.Up) or (Keys.Shift | Keys.Down):
                if (_view.TileNeighbor(model.SelectedId, keyData & Keys.KeyCode) is int id)
                    SelectListTile(id, keyData & Keys.Modifiers, CommandRoute.Key);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// 画像表示の← →（2026-11-06）。前・次のタブへ移り、端では止まる（Ctrl+Tabと違い回らない）。
    /// 一時注釈の選択中（矢印キーでの微移動と取り違えない）と、画像上・タブ列のドラッグの途中は移さない。
    /// 移さないときもキーを使ったことにし、フォーカスの移動に使わせない。
    /// </summary>
    private bool ImageTabKey(bool next)
    {
        if (_view.Canvas.PendingSelected || _view.Canvas.Capture || _tabs.Reordering) return true;
        var model = _c.Workspace.Model;
        var index = model.IndexOf(model.SelectedId) + (next ? 1 : -1);
        if (index < 0 || index >= model.Tabs.Count) return true;
        Issue(next ? CommandIds.NextTab : CommandIds.PreviousTab, CommandRoute.Key);
        return true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        HandleShortcut(keyData) || base.ProcessCmdKey(ref msg, keyData);

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        UpdateIcons();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateIcons();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        DwmTitleBar.SetDark(this, _c.Theme.Palette.IsDark);
        _c.Theme.ObserveSystem(this);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        ExitReason = e.CloseReason switch
        {
            CloseReason.WindowsShutDown => "windowsShutdown",
            CloseReason.TaskManagerClosing => "externalClose",
            _ => ExitReason,
        };
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        Detach();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Detach();
            Icon = null;
            _applicationIcon.Dispose();
            _sessionTimer.Dispose();
        }

        base.Dispose(disposing);
    }

    private void Detach()
    {
        _c.Theme.StopObserving();
        _c.Dispatcher.Executed -= OnCommandExecuted;
        _c.Workspace.Changed -= OnWorkspaceChanged;
        _c.Text.LanguageChanged -= OnLanguageChanged;
        _c.Theme.Changed -= OnThemeChanged;
        _c.Settings.Persisted -= OnSettingsPersisted;
        _c.Settings.Changed -= OnSettingsChanged;
        _c.Log.OutputFailed -= OnLogOutputFailed;
        if (_c.Session is { } session)
        {
            session.Dirty -= OnSessionDirty;
            session.Notice -= OnSessionNotice;
            _sessionTimer.Stop();
        }

        if (_c.Workspace.ConfirmCloseMany == ConfirmCloseMany) _c.Workspace.ConfirmCloseMany = null;
        if (_c.Editing is not null)
        {
            _c.Editing.PendingChanged -= OnPendingChanged;
        }
    }

    private void BuildMenu()
    {
        foreach (var (menuKey, items) in CommandCatalog.Menus)
        {
            var top = new ToolStripMenuItem();
            _texts.Add((top, menuKey, false, null));
            foreach (var id in items)
            {
                if (id is null)
                {
                    top.DropDownItems.Add(new ToolStripSeparator());
                    continue;
                }

                var ui = CommandCatalog.All[id];
                var item = new ToolStripMenuItem { ShortcutKeyDisplayString = ui.ShortcutText };
                var commandId = id;
                item.Click += (_, _) => Issue(commandId, CommandRoute.Menu);
                _texts.Add((item, ui.TextKey, false, null));
                if (id == CommandIds.Scroll) _scrollMenuItem = item;
                top.DropDownItems.Add(item);
            }

            _menu.Items.Add(top);
        }
    }

    private void BuildRibbon()
    {
        foreach (var id in CommandCatalog.Ribbon)
        {
            if (id is null)
            {
                _ribbon.Items.Add(new ToolStripSeparator());
                continue;
            }

            _ribbon.Items.Add(CreateRibbonButton(id));
        }

        var settings = CreateRibbonButton(CommandIds.OpenSettings);
        settings.Alignment = ToolStripItemAlignment.Right;
        _ribbon.Items.Add(settings);
    }

    private RibbonButton CreateRibbonButton(string id)
    {
        var ui = CommandCatalog.All[id];
        var button = new RibbonButton();
        button.Click += (_, _) => Issue(id, CommandRoute.Ribbon);
        _texts.Add((button, ui.TextKey, true, ui.ShortcutText));
        if (ui.Glyph is char glyph)
        {
            _glyphItems.Add((button, glyph));
        }

        _ribbonButtons[id] = button;
        return button;
    }

    private void EndCropWait(bool clearSelection)
    {
        if (_propertyBar.Tool != ActiveTool.Crop) return;
        _propertyBar.SetTool(ActiveTool.None, _c.Text);
        UpdateToolBar();
        _ribbonButtons[CommandIds.Crop].Checked = false;
        if (clearSelection) _view.ClearSelection();
        SetMessage(new StatusMessage("status.crop.cancelled", null, CommandResultKind.Success));
    }

    /// <summary>モザイクの待機を終える（直前のモザイクの調整は残す）。</summary>
    private void EndMosaicWait()
    {
        if (!_mosaicWait) return;
        _mosaicWait = false;
        _ribbonButtons[CommandIds.Mosaic].Checked = false;
        UpdateToolBar();
    }

    /// <summary>直前のモザイクの調整を終え、その時点の結果で確定する。調整中でなければfalse。</summary>
    private bool EndMosaicAdjust()
    {
        if (_c.Editing?.EndMosaicAdjust() != true) return false;
        _view.Canvas.MosaicFrame = null;
        UpdateToolBar();
        return true;
    }

    /// <summary>リサイズを終え、その時点の結果で確定する。リサイズ中でなければfalse。</summary>
    private bool EndResize()
    {
        if (_c.Editing?.EndResize() != true) return false;
        _ribbonButtons[CommandIds.ResizeTool].Checked = false;
        _view.KeepScrollOnResize = false;
        UpdateToolBar();
        return true;
    }

    /// <summary>回転の待機を終える。画像・履歴は変えない。</summary>
    private void EndRotateWait()
    {
        if (!_rotateWait) return;
        _rotateWait = false;
        _ribbonButtons[CommandIds.RotateTool].Checked = false;
        UpdateToolBar();
    }

    private void EndForReplace()
    {
        SetAnnotationTool(AnnotationTool.None);
        EndCropWait(clearSelection: true);
        EndMosaicWait();
        EndMosaicAdjust();
        EndResize();
    }

    private ResizeSession? ActiveResize() =>
        _c.Workspace.Model.IsListMode ? null : _c.Editing?.ResizeOf(_c.Workspace.Model.SelectedId);

    private MosaicEdit? AdjustableMosaic() =>
        _c.Workspace.Model.IsListMode ? null : _c.Editing?.AdjustableMosaic(_c.Workspace.Model.SelectedId);

    protected override void OnDeactivate(EventArgs e)
    {
        EndCropWait(clearSelection: true);
        EndMosaicWait();
        base.OnDeactivate(e);
    }

    private void RegisterShellCommands()
    {
        _c.Dispatcher.Register(CommandIds.CropWait, _ =>
        {
            if (_propertyBar.Tool == ActiveTool.Crop)
            {
                EndCropWait(clearSelection: true);
                return CommandResult.Success("status.crop.cancelled");
            }
            if (_c.Workspace.Model.IsListMode || _c.Workspace.Model.Selected.Image is null)
                return CommandResult.Rejected("status.crop.unavailable", "crop.unavailable");
            SetAnnotationTool(AnnotationTool.None);
            _propertyBar.SetTool(ActiveTool.Crop, _c.Text);
            _ribbonButtons[CommandIds.Crop].Checked = true;
            return CommandResult.Success("status.crop.waiting");
        });
        _c.Dispatcher.Register(CommandIds.MosaicWait, _ =>
        {
            if (_mosaicWait)
            {
                EndMosaicWait();
                EndMosaicAdjust();
                return CommandResult.Success("status.mosaic.cancelled");
            }

            if (_c.Editing is null) return CommandResult.Mock("status.tool.mock", new TextRef("command." + CommandIds.Mosaic));
            if (_c.Workspace.Model.IsListMode || _c.Workspace.Model.Selected.Image is null)
                return CommandResult.Rejected("status.mosaic.unavailable", "mosaic.unavailable");
            SetAnnotationTool(AnnotationTool.None);
            _view.ClearSelection();
            _mosaicWait = true;
            _ribbonButtons[CommandIds.Mosaic].Checked = true;
            UpdateToolBar();
            return CommandResult.Success("status.mosaic.waiting");
        });
        _c.Dispatcher.Register(CommandIds.ResizeTool, _ =>
        {
            if (EndResize()) return CommandResult.Success("status.resize.confirmed");
            if (_c.Editing is not { } editing) return CommandResult.Mock("status.tool.mock", new TextRef("command." + CommandIds.ResizeTool));
            var model = _c.Workspace.Model;
            if (model.IsListMode || model.Selected.Image is null)
                return CommandResult.Rejected("status.resize.unavailable", "resize.unavailable");
            SetAnnotationTool(AnnotationTool.None);
            var result = editing.BeginResize(model.Selected);
            if (result.Kind != CommandResultKind.Success) return result;
            _view.ClearSelection();
            _propertyBar.ResizeLocked = true;
            _ribbonButtons[CommandIds.ResizeTool].Checked = true;
            _view.KeepScrollOnResize = true;
            UpdateToolBar();
            return result;
        });
        _c.Dispatcher.Register(CommandIds.RotateTool, _ =>
        {
            if (_rotateWait)
            {
                EndRotateWait();
                return CommandResult.Success("status.rotate.ended");
            }

            var model = _c.Workspace.Model;
            if (model.IsListMode || model.Selected.Image is null)
                return CommandResult.Rejected("status.rotate.unavailable", "rotate.unavailable");
            SetAnnotationTool(AnnotationTool.None);
            _view.ClearSelection();
            _rotateWait = true;
            _ribbonButtons[CommandIds.RotateTool].Checked = true;
            UpdateToolBar();
            return CommandResult.Success("status.rotate.waiting");
        });
        _c.Dispatcher.Register(CommandIds.FileOpen, _ => OpenFiles());
        _c.Dispatcher.Register(CommandIds.FileSave, r => SaveFile(r, saveAs: false));
        _c.Dispatcher.Register(CommandIds.FileSaveAs, r => SaveFile(r, saveAs: true));
        _c.Dispatcher.Register(CommandIds.FileSaveAll, _ => SaveAllFiles());
        _c.Dispatcher.Register(CommandIds.DragOut, DragOutFiles);
        _c.Dispatcher.Register(CommandIds.ToolText, _ => SelectTool(ActiveTool.Text, CommandIds.ToolText));
        _c.Dispatcher.Register(CommandIds.ToolArrow, _ => SelectTool(ActiveTool.Arrow, CommandIds.ToolArrow));
        _c.Dispatcher.Register(CommandIds.ToolBox, _ => SelectTool(ActiveTool.Box, CommandIds.ToolBox));
        _c.Dispatcher.Register(CommandIds.ZoomIn, _ => Zoom(+1));
        _c.Dispatcher.Register(CommandIds.ZoomOut, _ => Zoom(-1));
        _c.Dispatcher.Register(CommandIds.ZoomFit, _ => Zoom(0));
        _c.Dispatcher.Register(CommandIds.Scroll, _ => SelectScroll());
        // すべて選択（2026-10-25）。選択は画面の一時状態なので画面側で扱う。一覧・空タブでは拒否する。
        _c.Dispatcher.Register(CommandIds.SelectAll, _ => _view.SelectAll() && _view.Selection is { } all
            ? CommandResult.Success("status.selectAll.done", all.Width, all.Height)
            : CommandResult.Rejected("status.selectAll.unavailable", "select.unavailable"));
        _c.Dispatcher.Register(CommandIds.OpenSettings, _ =>
        {
            if (_settingsForm is null || _settingsForm.IsDisposed)
            {
                _settingsForm = new SettingsForm(_c);
                _settingsForm.Show(this);
            }
            else
            {
                _settingsForm.Activate();
            }

            return CommandResult.Success("status.settings.opened");
        });
        _c.Dispatcher.Register(CommandIds.OpenLogFolder, _ =>
        {
            var error = _c.Folders.Open(_c.LogDirectory);
            return error is null
                ? CommandResult.Success("status.folder.opened")
                : new CommandResult(CommandResultKind.Failure, "status.folder.openFailed", null, error);
        });
        _c.Dispatcher.Register(CommandIds.About, _ =>
        {
            MessageBox.Show(this, _c.Text.T("about.message", [_c.Version]), _c.Text.Plain("about.title"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return CommandResult.Success("status.ready");
        });
        _c.Dispatcher.Register(CommandIds.Exit, _ =>
        {
            BeginInvoke(() => RequestClose("user"));
            return CommandResult.Success("status.ready");
        });
    }

    /// <summary>タブ・一覧の表示名。ファイルを結び付けたタブはファイル名（変更ありは「 *」）、新規はnull（「画像 n」）。</summary>
    private string? TabTitle(TabDocument tab)
    {
        if (tab.Source is not { } source) return null;
        // 共通の先頭（「スクリーンショット 2025-06-18 …」等）で見分けがつかなくならないよう、途中を省略して末尾と拡張子を残す。
        const int max = 24, head = 10;
        var file = source.FileName;
        var name = file.Length > max ? file[..head] + "…" + file[^(max - head - 1)..] : file;
        return _c.Editing?.IsModified(tab) == true ? name + " *" : name;
    }

    /// <summary>
    /// まとめて閉じる前の確認（案B、2026-10-20利用者決定）。変更ありのファイルを含むときだけ確認する。
    /// 保存していない貼り付けの画像は対象にしない（まとめて閉じるたびに確認が出るのを避ける）。1つだけ閉じるときは確認しない。
    /// </summary>
    private bool ConfirmCloseMany(IReadOnlyList<TabDocument> tabs)
    {
        var modified = tabs.Where(t => _c.Editing?.IsModified(t) == true && t.Source is not null).Select(t => t.Source!.FileName).ToList();
        if (modified.Count == 0 || _c.FileDialogs is not { } dialogs) return true;
        var names = modified.Count <= 3 ? string.Join(", ", modified) : string.Join(", ", modified.Take(3)) + ", …";
        return dialogs.Confirm(this, _c.Text.T("confirm.tab.closeModified", [tabs.Count, modified.Count, names]));
    }

    /// <summary>複数選択の開くダイアログ（2026-10-20）。取消は何も変えない。</summary>
    /// <summary>OSのファイルのドラッグを始め、終わるまで待つ。結果の効果（取り消しはNone）。試験で差し替える。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<IReadOnlyList<string>, DragDropEffects> StartFileDrag { get; set; }

    /// <summary>
    /// 他のアプリへファイルとしてドラッグ（暫定L3）。完成画像をPNGで書き出し、ファイルの一覧（CF_HDROP）だけを渡す。
    /// 画像そのもの（ビットマップ）を一緒に載せると、受け取る側がそれを優先して1枚しか入らないおそれがあるため載せない。
    /// </summary>
    private CommandResult DragOutFiles(CommandRequest request)
    {
        if (_c.Files is not { } files) return CommandResult.Mock("status.mock", new TextRef("command." + CommandIds.DragOut));
        var (result, paths) = files.ExportForDrag(request.DocumentIds ?? []);
        if (result.Kind != CommandResultKind.Success) return result;
        return StartFileDrag(paths) == DragDropEffects.None
            ? CommandResult.Success("status.drag.cancelled", paths.Count)
            : CommandResult.Success("status.drag.done", paths.Count);
    }

    private CommandResult OpenFiles()
    {
        if (_c.Files is not { } files || _c.FileDialogs is not { } dialogs)
            return CommandResult.Mock("status.mock", new TextRef("command." + CommandIds.FileOpen));
        var paths = dialogs.PickOpen(this, _c.Settings.Current.Files.Folder);
        if (paths is not { Count: > 0 }) return CommandResult.Success("status.file.cancelled");
        RememberFiles(f => f with { Folder = Path.GetDirectoryName(paths[0]) });
        return files.Open(paths);
    }

    /// <summary>
    /// 上書き保存・名前を付けて保存。結び付けのないタブの上書き保存は名前を付けて保存になる。
    /// 外部で更新されたファイルの上書きは確認してから行う。
    /// </summary>
    private CommandResult SaveFile(CommandRequest request, bool saveAs)
    {
        var commandId = saveAs ? CommandIds.FileSaveAs : CommandIds.FileSave;
        if (_c.Files is not { } files || _c.FileDialogs is not { } dialogs)
            return CommandResult.Mock("status.mock", new TextRef("command." + commandId));
        if (_c.Workspace.Model.Find(request.DocumentId ?? _c.Workspace.Model.SelectedId) is not { } tab)
            return CommandResult.Rejected("status.tab.notFound", "tab.notFound");
        if (files.Unsavable(tab) is { } rejected) return rejected;
        if (!saveAs && tab.Source is { } bound)
        {
            var result = files.Save(tab, confirmed: false);
            if (result.ErrorCode != "file.changedExternally") return result;
            return dialogs.Confirm(this, _c.Text.T("confirm.file.changedExternally", [bound.FileName]))
                ? files.Save(tab, confirmed: true)
                : CommandResult.Success("status.file.cancelled");
        }

        var defaults = _c.Settings.Current.Files;
        var format = tab.Source?.Format ?? defaults.Format;
        var name = tab.Source?.FileName ?? $"ClipInstant_{DateTime.Now:yyyyMMdd_HHmmss}{ImageFileFormats.Extension(format)}";
        var folder = tab.Source is { } s ? Path.GetDirectoryName(s.Path) : defaults.Folder;
        if (dialogs.PickSave(this, folder, name, format, "dialog.saveAs.title", overwritePrompt: true) is not { } pick)
            return CommandResult.Success("status.file.cancelled");
        var saved = files.SaveAs(tab, pick.Path, pick.Format);
        if (saved.Kind == CommandResultKind.Success)
            RememberFiles(f => f with { Folder = Path.GetDirectoryName(pick.Path), Format = pick.Format });
        return saved;
    }

    /// <summary>
    /// 一括保存（2026-10-20）。新規のタブがあれば保存ダイアログで基本名・フォルダ・形式を1回だけ聞き、件数と保存先を確認してから書く。
    /// 変更のない結び付け済みのタブは書かない。ショートカットは割り当てない（元のファイルを書き換えるため）。
    /// </summary>
    private CommandResult SaveAllFiles()
    {
        if (_c.Files is not { } files || _c.FileDialogs is not { } dialogs)
            return CommandResult.Mock("status.mock", new TextRef("command." + CommandIds.FileSaveAll));
        var defaults = _c.Settings.Current.Files;
        string? basePath = null;
        var format = defaults.Format;
        if (files.NewCount() > 0)
        {
            var name = defaults.BaseName + ImageFileFormats.Extension(format);
            if (dialogs.PickSave(this, defaults.Folder, name, format, "dialog.saveAll.title", overwritePrompt: false) is not { } pick)
                return CommandResult.Success("status.file.cancelled");
            basePath = pick.Path;
            format = pick.Format;
        }

        var plan = files.PlanSaveAll(basePath, format);
        if (plan.Items.Count == 0) return files.SaveAll(plan);
        if (!dialogs.Confirm(this, SaveAllMessage(plan))) return CommandResult.Success("status.file.cancelled");
        var result = files.SaveAll(plan);
        if (basePath is not null && plan.News.Any(i => i.Tab.Source is { } s && ImageFileFormats.SamePath(s.Path, i.Path)))
        {
            var stem = SerialFileNames.Stem(basePath);
            RememberFiles(f => f with
            {
                Folder = Path.GetDirectoryName(Path.GetFullPath(basePath)),
                Format = format,
                BaseName = FileDialogDefaults.IsValidBaseName(stem) ? stem : f.BaseName,
            });
        }

        return result;
    }

    private string SaveAllMessage(SavePlan plan)
    {
        static string Names(IEnumerable<SaveItem> items)
        {
            var names = items.Select(i => Path.GetFileName(i.Path)).ToList();
            return names.Count <= 3 ? string.Join(", ", names) : string.Join(", ", names.Take(3)) + ", …";
        }

        var lines = new List<string> { _c.Text.T("confirm.saveAll.title") };
        var overwrites = plan.Overwrites.ToList();
        var news = plan.News.ToList();
        if (overwrites.Count > 0) lines.Add(_c.Text.T("confirm.saveAll.overwrite", [overwrites.Count, Names(overwrites)]));
        if (news.Count > 0)
        {
            var range = news.Count == 1 ? Path.GetFileName(news[0].Path) : $"{Path.GetFileName(news[0].Path)} – {Path.GetFileName(news[^1].Path)}";
            lines.Add(_c.Text.T("confirm.saveAll.new", [news.Count, range, Path.GetDirectoryName(news[0].Path) ?? ""]));
        }

        if (overwrites.Count(i => i.ChangedExternally) is var changed and > 0) lines.Add(_c.Text.T("confirm.saveAll.changed", [changed]));
        if (plan.Unchanged > 0) lines.Add(_c.Text.T("confirm.saveAll.unchanged", [plan.Unchanged]));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>開く・保存のダイアログの既定値を保存する。「設定を変更しました」は出さない（失敗は通知）。</summary>
    private void RememberFiles(Func<FileDialogDefaults, FileDialogDefaults> change)
    {
        var current = _c.Settings.Current;
        _savingAnnotation = true;
        try
        {
            _c.Settings.Update(current with { Files = change(current.Files) });
        }
        finally
        {
            _savingAnnotation = false;
        }
    }

    /// <summary>
    /// 表示倍率（表示状態だけ。画像・履歴・選択・コピー寸法は変えない）。direction 0は全体表示（100%を超えない）。
    /// 拡大・縮小はCtrl+ホイールならカーソル位置、それ以外は表示域の中央を保つ。
    /// </summary>
    private CommandResult Zoom(int direction)
    {
        var anchor = _zoomAnchor;
        _zoomAnchor = null;
        // 一覧では同じ操作（リボン・Ctrl+±・Ctrl+0・Ctrl+ホイール）で縮小画像の大きさを変える。全体表示は既定（中）に戻す（L1）。
        if (_c.Workspace.Model.IsListMode)
        {
            var size = new TextRef("list.size." + _view.ThumbnailStep);
            if (!_view.StepThumbnail(direction))
            {
                return direction == 0
                    ? CommandResult.Success("status.list.size", size)
                    : CommandResult.Rejected("status.list.sizeLimit", "list.sizeLimit", size);
            }

            // 設定画面と同じ値として保存する。
            _c.Settings.Update(_c.Settings.Current with { ListThumbnailSize = (ThumbnailSize)_view.ThumbnailStep });
            return CommandResult.Success("status.list.size", new TextRef("list.size." + _view.ThumbnailStep));
        }

        if (!_view.CanZoom)
        {
            return CommandResult.Rejected("status.zoom.unavailable", "zoom.unavailable");
        }

        var current = _view.Zoom;
        var next = direction == 0 ? _view.FitZoom : ZoomSteps.Next(current, direction);
        if (direction != 0 && Math.Abs(next - current) < 0.001f)
        {
            return CommandResult.Rejected("status.zoom.limit", "zoom.limit", ZoomSteps.Percent(current));
        }

        _view.SetZoom(next, direction == 0 ? null : anchor);
        UpdateDocStatus();
        return CommandResult.Success("status.zoom.changed", ZoomSteps.Percent(next));
    }

    /// <summary>
    /// 画像のスクロールのツール（2026-10-22）。表示の操作なので、選択・一時注釈・履歴を変えず焼き込まない。
    /// 待機中のツール（切り抜き・モザイク・文字・矢印）は終える。リサイズ・直前のモザイクの調整は続ける。
    /// </summary>
    private CommandResult SelectScroll()
    {
        var model = _c.Workspace.Model;
        if (model.IsListMode || model.Selected.Image is null)
            return CommandResult.Rejected("status.scroll.unavailable", "scroll.unavailable");
        if (!_view.Canvas.CanScroll) return CommandResult.Rejected("status.scroll.none", "scroll.none");
        SetAnnotationTool(AnnotationTool.None);
        EndCropWait(clearSelection: false);
        EndMosaicWait();
        _view.Canvas.ScrollArmed = true;
        return CommandResult.Success("status.scroll.armed");
    }

    /// <summary>
    /// 注釈ツールの待機（ツール先行）。既存の一時注釈を先に焼き込み、選択を解除する。同じツールをもう一度選ぶと取消。
    /// 注釈が接続されていない構成（内部確認の一部）では従来どおりmock。
    /// </summary>
    private CommandResult SelectTool(ActiveTool tool, string commandId)
    {
        EndCropWait(clearSelection: true);
        if (_c.Editing is not { } editing || _c.Painter is null)
        {
            _propertyBar.SetTool(tool, _c.Text);
            _ribbonButtons[CommandIds.ToolText].Checked = tool == ActiveTool.Text;
            _ribbonButtons[CommandIds.ToolArrow].Checked = tool == ActiveTool.Arrow;
            _ribbonButtons[CommandIds.ToolBox].Checked = tool == ActiveTool.Box;
            return CommandResult.Mock("status.tool.mock", new TextRef("command." + commandId));
        }

        var model = _c.Workspace.Model;
        if (model.IsListMode || model.Selected.Image is null)
            return CommandResult.Rejected("status.tool.unavailable", "tool.unavailable");
        var target = tool switch
        {
            ActiveTool.Text => AnnotationTool.Text,
            ActiveTool.Box => AnnotationTool.Box,
            _ => AnnotationTool.Arrow,
        };
        if (_view.Canvas.Tool == target)
        {
            SetAnnotationTool(AnnotationTool.None);
            return CommandResult.Success("status.tool.cancelled");
        }

        if (editing.Bake(model.Selected) is { Kind: not CommandResultKind.Success } blocked) return blocked;
        _view.ClearSelection();
        if (target == AnnotationTool.Text) CheckFont();
        SetAnnotationTool(target);
        return CommandResult.Success("status.tool.armed." + target.ToString().ToLowerInvariant());
    }

    private void ConnectAnnotations()
    {
        var canvas = _view.Canvas;
        canvas.SetPainter(_c.Painter, _c.Text.T("annotation.text.hint"));
        canvas.ArrowDefaults = () => _c.Settings.Current.Annotation.Arrow;
        canvas.BoxDefaults = () => _c.Settings.Current.Annotation.Box;
        canvas.TextDefaults = () => _c.Settings.Current.Annotation.Text;
        _propertyBar.Painter = _c.Editing is null ? null : _c.Painter;
        _propertyBar.CurrentArrow = () => canvas.PendingSelected && canvas.Pending is ArrowAnnotation a ? a.Style : _c.Settings.Current.Annotation.Arrow;
        _propertyBar.CurrentBox = () => canvas.PendingSelected && canvas.Pending is BoxAnnotation b ? b.Style : _c.Settings.Current.Annotation.Box;
        _propertyBar.CurrentText = () => canvas.EditingStyle ?? (canvas.PendingSelected && canvas.Pending is TextAnnotation t ? t.Style : _c.Settings.Current.Annotation.Text);
        _propertyBar.RecentColors = () => _c.Settings.Current.Annotation.RecentColors;
        _propertyBar.ArrowStyleChosen += (_, style) =>
        {
            SaveAnnotation(d => d with { Arrow = style });
            if (!canvas.IsEditingText && canvas.PendingSelected && canvas.Pending is ArrowAnnotation a)
                _c.Editing?.SetPending(_c.Workspace.Model.SelectedId, a with { Style = style });
        };
        _propertyBar.BoxStyleChosen += (_, style) =>
        {
            SaveAnnotation(d => d with { Box = style });
            if (!canvas.IsEditingText && canvas.PendingSelected && canvas.Pending is BoxAnnotation b)
                _c.Editing?.SetPending(_c.Workspace.Model.SelectedId, b with { Style = style });
        };
        _propertyBar.TextStyleChosen += (_, style) =>
        {
            SaveAnnotation(d => d with { Text = style });
            if (canvas.IsEditingText) canvas.EditingStyle = style;
            else if (canvas.PendingSelected && canvas.Pending is TextAnnotation t)
                _c.Editing?.SetPending(_c.Workspace.Model.SelectedId, t with { Style = style });
        };
        _propertyBar.ColorPicked += (_, argb) => SaveAnnotation(d => d.Remember(argb));
        _propertyBar.CurrentMosaic = () => AdjustableMosaic()?.Block ?? _c.Settings.Current.Annotation.MosaicBlock;
        _propertyBar.MosaicBlockChosen += (_, block) =>
        {
            // 既定値を保存し、直前のモザイクがあれば作り直す。作り直せなければ既定値も戻す（表示は直前のモザイクの値に戻る）。
            var previous = _c.Settings.Current.Annotation.MosaicBlock;
            SaveAnnotation(d => d with { MosaicBlock = block });
            if (AdjustableMosaic() is not null && Issue(CommandIds.MosaicAdjust, CommandRoute.Settings).Kind != CommandResultKind.Success)
                SaveAnnotation(d => d with { MosaicBlock = previous });
        };
        _propertyBar.CurrentResize = ActiveResize;
        _propertyBar.ResizeChosen += (_, size) => Issue(CommandIds.ResizeApply, CommandRoute.Settings, size: size);
        _propertyBar.RotateChosen += (_, clockwise) => Issue(clockwise ? CommandIds.RotateRight : CommandIds.RotateLeft, CommandRoute.Settings);
        if (_c.Editing is not null)
        {
            _c.Editing.MosaicBlock = () => _c.Settings.Current.Annotation.MosaicBlock;
        }

        _propertyBar.FocusReturnRequested += (_, _) =>
        {
            if (canvas.Editor is { } editor) editor.FocusBox();
            else canvas.Focus();
        };
        canvas.PendingUpdated += (_, annotation) => _c.Editing?.SetPending(_c.Workspace.Model.SelectedId, annotation);
        canvas.ToolConsumed += (_, _) => SetAnnotationTool(AnnotationTool.None);
        canvas.AnnotationStateChanged += (_, _) =>
        {
            UpdateToolBar();
            ShowAnnotationGuide();
        };
        if (_c.Editing is not null)
        {
            _c.Editing.PendingChanged += OnPendingChanged;
        }
    }

    private void OnPendingChanged(object? sender, int tabId)
    {
        // 一時注釈は保存内容に含むので、変更ありの印を更新する。
        _tabs.Render(_c.Workspace.Model, _c.Text);
        // 一覧の縮小画像は一時注釈を合成するので描き直す（2026-11-15）。
        if (_c.Workspace.Model.IsListMode) _view.Render(_c.Workspace.Model, _c.Text);
        if (tabId != _c.Workspace.Model.SelectedId) return;
        SyncPending(keepSelection: true);
        UpdateToolBar();
    }

    /// <summary>表示中タブの一時注釈を画面へ渡す。タブ・一覧の切替では焼き込まず、タブごとに保持する。</summary>
    private void SyncPending(bool keepSelection)
    {
        var canvas = _view.Canvas;
        var model = _c.Workspace.Model;
        var pending = model.IsListMode ? null : _c.Editing?.PendingOf(model.SelectedId);
        if (!keepSelection) canvas.SelectPending(false);
        canvas.Pending = pending;
    }

    private void SetAnnotationTool(AnnotationTool tool)
    {
        var canvas = _view.Canvas;
        if (canvas.Tool == tool && _propertyBar.Tool == BarTool()) return;
        canvas.Tool = tool;
        _ribbonButtons[CommandIds.ToolText].Checked = tool == AnnotationTool.Text;
        _ribbonButtons[CommandIds.ToolArrow].Checked = tool == AnnotationTool.Arrow;
        _ribbonButtons[CommandIds.ToolBox].Checked = tool == AnnotationTool.Box;
        UpdateToolBar();
    }

    /// <summary>設定バーの表示: モザイク（待機・調整中）、切り抜き待機、入力中の文字、ツールの待機、選択中の一時注釈の順。</summary>
    private ActiveTool BarTool()
    {
        var canvas = _view.Canvas;
        if (ActiveResize() is not null) return ActiveTool.Resize;
        if (_rotateWait) return ActiveTool.Rotate;
        if (_mosaicWait || canvas.MosaicFrame is not null) return ActiveTool.Mosaic;
        if (_propertyBar.Tool == ActiveTool.Crop && canvas.Tool == AnnotationTool.None && !canvas.IsEditingText) return ActiveTool.Crop;
        if (canvas.IsEditingText || canvas.Tool == AnnotationTool.Text) return ActiveTool.Text;
        if (canvas.Tool == AnnotationTool.Arrow) return ActiveTool.Arrow;
        if (canvas.Tool == AnnotationTool.Box) return ActiveTool.Box;
        if (!canvas.PendingSelected) return ActiveTool.None;
        return canvas.Pending switch
        {
            TextAnnotation => ActiveTool.Text,
            BoxAnnotation => ActiveTool.Box,
            _ => ActiveTool.Arrow,
        };
    }

    private void UpdateToolBar()
    {
        if (_c.Editing is null) return;
        _propertyBar.SetTool(BarTool(), _c.Text);
    }

    private void ShowAnnotationGuide()
    {
        var canvas = _view.Canvas;
        var key = canvas.IsEditingText ? "status.annotation.editing"
            : canvas.PendingSelected ? canvas.Pending switch { TextAnnotation => "status.annotation.text", BoxAnnotation => "status.annotation.box", _ => "status.annotation.arrow" }
            : canvas.Pending is not null ? "status.annotation.unselected" : null;
        if (key is not null) SetMessage(new StatusMessage(key, null, CommandResultKind.Success));
    }

    /// <summary>注釈の書式を設定へ保存する（2026-10-17利用者決定）。保存失敗の通知は通常の設定と同じ。</summary>
    private void SaveAnnotation(Func<AnnotationDefaults, AnnotationDefaults> change)
    {
        var current = _c.Settings.Current;
        _savingAnnotation = true;
        try
        {
            _c.Settings.Update(current with { Annotation = change(current.Annotation) });
        }
        finally
        {
            _savingAnnotation = false;
        }
    }

    /// <summary>保存したフォントがない場合は既定フォントで描く。保存値は書き換えず、ログへ1回記録する。</summary>
    private void CheckFont()
    {
        if (_fontChecked || _c.Painter is null) return;
        _fontChecked = true;
        var family = _c.Settings.Current.Annotation.Text.FontFamily;
        if (!_c.Painter.IsInstalled(family))
        {
            _c.Log.Write(new LogEvent(LogLevel.Warning, "annotation", "annotation.font.fallback")
            {
                Result = "rejected",
                ErrorCode = "font.missing",
                Data = new Dictionary<string, object?> { ["fontFamily"] = family, ["fallback"] = TextStyle.DefaultFontFamily },
            });
        }
    }

    private void SelectListTile(int id, Keys modifiers, CommandRoute route)
    {
        _view.SelectTile(id, modifiers);
        Issue(CommandIds.SelectInList, route, id);
    }

    private void ShowTargetMenu(int id, Point screenPoint, bool fromList = false)
    {
        // 一覧の複数選択を保ち、単独コマンドには右クリックしたタブを渡す。
        var selected = fromList && _view.SelectedTiles.Contains(id) ? _view.SelectedTiles : new[] { id };
        if (fromList && selected.Count == 1) _view.SelectTile(id, Keys.None);
        var target = selected.Count > 1 ? _c.Workspace.Model.SelectedId : id;
        if (Issue(CommandIds.SelectTarget, CommandRoute.Context, target).Kind != CommandResultKind.Success)
        {
            return;
        }

        var menu = new ContextMenuStrip();
        if (selected.Count > 1)
        {
            var sequence = new ToolStripMenuItem(_c.Text.T("context.copySequence", [selected.Count])) { ShortcutKeyDisplayString = "Ctrl+C" };
            sequence.Click += (_, _) => Issue(CommandIds.CopySequence, CommandRoute.Context, documentIds: selected);
            menu.Items.Add(sequence);
        }
        else
        {
            menu.Items.Add(ContextItem("context.copy", CommandIds.Copy, id));
        }
        menu.Items.Add(ContextItem("context.showImage", CommandIds.ShowImage, id));
        menu.Items.Add(new ToolStripSeparator());
        // ファイルの導線（2026-10-20）。開くは対象タブに関係なく、開いていないファイルを新しいタブ（空なら対象タブ）へ開く。
        var tab = _c.Workspace.Model.Find(id);
        var canSave = tab is { Image: not null };
        menu.Items.Add(ContextItem("context.open", CommandIds.FileOpen, id));
        var save = ContextItem("context.save", CommandIds.FileSave, id);
        var saveAs = ContextItem("context.saveAs", CommandIds.FileSaveAs, id);
        save.Enabled = saveAs.Enabled = canSave;
        menu.Items.Add(save);
        menu.Items.Add(saveAs);
        menu.Items.Add(new ToolStripSeparator());
        if (fromList)
        {
            var close = new ToolStripMenuItem(_c.Text.T("context.closeSelected", [selected.Count]))
            {
                ShortcutKeyDisplayString = "Delete",
            };
            close.Click += (_, _) => Issue(CommandIds.DeleteSelectedTabs, CommandRoute.Context, documentIds: selected);
            menu.Items.Add(close);
        }
        else
        {
            var close = ContextItem("context.deleteTab", CommandIds.DeleteTab, id);
            close.ShortcutKeyDisplayString = "Ctrl+W";
            menu.Items.Add(close);
        }
        var left = ContextItem("context.closeLeft", CommandIds.CloseTabsLeft, id);
        var right = ContextItem("context.closeRight", CommandIds.CloseTabsRight, id);
        left.Enabled = _c.Workspace.Model.SideOf(id, left: true).Count > 0;
        right.Enabled = _c.Workspace.Model.SideOf(id, left: false).Count > 0;
        menu.Items.Add(left);
        menu.Items.Add(right);
        ThemeApplier.ApplyToolStrip(menu, _c.Theme.Palette);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(screenPoint);
    }

    /// <summary>画像上の右クリック（選択先行）。範囲がなければ切り抜き・選択範囲のコピーは無効。</summary>
    private void ShowImageMenu(Point screenPoint)
    {
        var menu = new ContextMenuStrip();
        var id = _c.Workspace.Model.SelectedId;
        var hasSelection = _view.Selection is not null;
        var crop = ContextItem("command.edit.crop", CommandIds.Crop, id, fromImage: true);
        var mosaic = ContextItem("command.edit.mosaic", CommandIds.Mosaic, id, fromImage: true);
        var copy = ContextItem("context.copySelection", CommandIds.Copy, id, fromImage: true);
        crop.Enabled = mosaic.Enabled = copy.Enabled = hasSelection;
        menu.Items.Add(crop);
        menu.Items.Add(mosaic);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(copy);
        menu.Items.Add(ContextItem("command.edit.copyAll", CommandIds.CopyAll, id, fromImage: true));
        // スクロールは最後の段。スクロールできないときは無効表示（メニューは理由を出して拒否する）。
        menu.Items.Add(new ToolStripSeparator());
        var scroll = ContextItem("command.view.scroll", CommandIds.Scroll, id, fromImage: true);
        scroll.ShortcutKeyDisplayString = _c.Text.T("shortcut.view.scroll");
        scroll.Enabled = _view.Canvas.CanScroll;
        menu.Items.Add(scroll);
        ThemeApplier.ApplyToolStrip(menu, _c.Theme.Palette);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(screenPoint);
    }

    private ToolStripMenuItem ContextItem(string textKey, string commandId, int documentId, bool fromImage = false)
    {
        var item = new ToolStripMenuItem(_c.Text.T(textKey));
        item.Click += (_, _) => Issue(commandId, CommandRoute.Context, documentId, fromImage);
        return item;
    }

    private void OnCommandExecuted(object? sender, CommandExecutedEventArgs e)
    {
        if (e.Request.CommandId != CommandIds.Exit)
        {
            SetMessage(new StatusMessage(e.Result.MessageKey, e.Result.Args, e.Result.Kind));
        }

        // 表示中の画像の全体をコピーしたら、全体を囲む枠を短く示す（2026-10-25）。
        var model = _c.Workspace.Model;
        if (e.Result is { Kind: CommandResultKind.Success, MessageKey: "status.copy.done" }
            && e.Request.DocumentId == model.SelectedId && !model.IsListMode)
            _view.Canvas.FlashWholeFrame();
    }

    /// <summary>設定画面で縮小画像の大きさを変えたら一覧へ反映する（L1）。</summary>
    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Previous.ListThumbnailSize != e.Current.ListThumbnailSize) _view.SetThumbnailStep((int)e.Current.ListThumbnailSize);
    }

    private void OnWorkspaceChanged(object? sender, EventArgs e)
    {
        EndCropWait(clearSelection: true);
        // 入力イベント中に発生元のコントロールを作り直さないよう、描画は後回しにしてまとめる。
        if (!IsHandleCreated)
        {
            RenderWorkspace();
            return;
        }

        if (!_renderPending)
        {
            _renderPending = true;
            BeginInvoke(() =>
            {
                _renderPending = false;
                RenderWorkspace();
            });
        }
    }

    private void RenderWorkspace()
    {
        var model = _c.Workspace.Model;
        var resizing = ActiveResize() is not null;
        _view.KeepScrollOnResize = resizing;
        _ribbonButtons[CommandIds.ResizeTool].Checked = resizing;
        _tabs.Render(model, _c.Text);
        _view.Render(model, _c.Text);
        SyncPending(keepSelection: false);
        if (_c.Editing is not null && (model.IsListMode || model.Selected.Image is null))
        {
            SetAnnotationTool(AnnotationTool.None);
            EndMosaicWait();
            EndRotateWait();
        }

        _view.Canvas.MosaicFrame = AdjustableMosaic()?.Area;
        _propertyBar.SetListMode(model.IsListMode, _c.Text);
        UpdateToolBar();
        UpdateDocStatus();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => ApplyTexts();

    private void OnThemeChanged(object? sender, EventArgs e) => ApplyTheme();

    private void OnSettingsPersisted(object? sender, SettingsPersistOutcome outcome)
    {
        if (_savingAnnotation && outcome is SettingsPersistOutcome.Saved or SettingsPersistOutcome.Unchanged) return;
        SetMessage(outcome switch
        {
            SettingsPersistOutcome.SaveFailed => new StatusMessage("status.settings.saveFailed", null, CommandResultKind.Failure),
            SettingsPersistOutcome.NotSavedReadOnly => new StatusMessage("status.settings.readOnly", null, CommandResultKind.Rejected),
            _ => new StatusMessage("status.settings.changed", null, CommandResultKind.Success),
        });
    }

    private void OnSessionDirty(object? sender, EventArgs e)
    {
        _sessionTimer.Stop();
        _sessionTimer.Start();
    }

    private void OnSessionNotice(object? sender, CommandResult result) =>
        SetMessage(new StatusMessage(result.MessageKey, result.Args, result.Kind));

    private void OnLogOutputFailed(object? sender, EventArgs e)
    {
        void Show() => SetMessage(new StatusMessage("status.log.failed", null, CommandResultKind.Failure));
        if (InvokeRequired)
        {
            BeginInvoke(Show);
        }
        else
        {
            Show();
        }
    }

    /// <summary>表示文字列だけを作り直す。編集・タブ・選択・表示モード・スクロールは変更しない。</summary>
    private void ApplyTexts()
    {
        var text = _c.Text;
        Text = text.T("app.title");
        foreach (var (item, key, plain, shortcut) in _texts)
        {
            // リボンは操作名だけを表示するので、メニュー用の「...」を外す。
            item.Text = plain ? text.Plain(key).TrimEnd('.', '…') : text.T(key);
            if (plain)
            {
                item.ToolTipText = shortcut is null ? item.Text : $"{item.Text} ({shortcut})";
            }
        }

        if (_scrollMenuItem is not null) _scrollMenuItem.ShortcutKeyDisplayString = text.T("shortcut.view.scroll");
        _tabs.Render(_c.Workspace.Model, text);
        _view.ApplyTexts(text);
        _view.Canvas.SetPainter(_c.Painter, text.T("annotation.text.hint"));
        _propertyBar.Rebuild(text);
        UpdateDocStatus();
        RenderMessage();
    }

    private void ApplyTheme()
    {
        var palette = _c.Theme.Palette;
        ThemeApplier.Apply(this, palette);
        UpdateIcons();
        RenderMessage();
    }

    private void UpdateIcons()
    {
        var size = LogicalToDeviceUnits(24);
        _ribbon.ImageScalingSize = new Size(size, size);
        foreach (var button in _ribbonButtons.Values)
        {
            button.MinimumWidth = LogicalToDeviceUnits(RibbonButton.LogicalMinimumWidth);
        }

        var color = _c.Theme.Palette.Text;
        foreach (var (item, glyph) in _glyphItems)
        {
            var old = item.Image;
            item.Image = GlyphIcons.Render(glyph, color, size);
            old?.Dispose();
        }
    }

    private void UpdateDocStatus()
    {
        var model = _c.Workspace.Model;
        var tab = model.Selected;
        var number = model.IndexOf(tab.Id) + 1;
        var dimensions = tab.Image is { } image ? new Size(image.Width, image.Height) : (Size?)null;
        var doc = dimensions is { } s
            ? _c.Text.T("status.doc", [number, model.Tabs.Count, s.Width, s.Height])
            : _c.Text.T("status.doc.empty", [number, model.Tabs.Count]);
        if (!model.IsListMode && dimensions is not null)
        {
            doc += " · " + _c.Text.T("status.doc.zoom", [ZoomSteps.Percent(_view.Zoom)]);
        }

        if (_view.Selection is { } selection)
        {
            doc += " · " + _c.Text.T("status.doc.selection", [selection.Width, selection.Height]);
        }

        _statusDoc.Text = model.IsListMode ? $"{_c.Text.T("status.doc.list")} · {doc}" : doc;
    }

    private void SetMessage(StatusMessage message)
    {
        _message = message;
        RenderMessage();
    }

    /// <summary>状態メッセージは翻訳済み文字列を保持せず、キーと値から再表示する。</summary>
    private void RenderMessage()
    {
        var palette = _c.Theme.Palette;
        _statusMessage.Text = _c.Text.T(_message.Key, _message.Args);
        _statusMessage.ForeColor = _message.Kind switch
        {
            CommandResultKind.Mock => palette.IsDark ? palette.MockText : palette.Warning,
            CommandResultKind.Rejected or CommandResultKind.Failure => palette.Warning,
            _ => palette.Text,
        };
    }
}

internal sealed record StatusMessage(string Key, IReadOnlyList<object>? Args, CommandResultKind Kind);

/// <summary>アイコンの下にラベルを置くリボンボタン。幅をそろえるため最小幅を持つ。</summary>
internal sealed class RibbonButton : ToolStripButton
{
    public const int LogicalMinimumWidth = 56;

    public RibbonButton()
    {
        DisplayStyle = ToolStripItemDisplayStyle.ImageAndText;
        TextImageRelation = TextImageRelation.ImageAboveText;
        Padding = new Padding(4, 2, 4, 1);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int MinimumWidth { get; set; } = LogicalMinimumWidth;

    public override Size GetPreferredSize(Size constrainingSize)
    {
        var size = base.GetPreferredSize(constrainingSize);
        return size with { Width = Math.Max(size.Width, MinimumWidth) };
    }
}
