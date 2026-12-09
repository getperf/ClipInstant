using ClipInstant.Application.Commands;
using ClipInstant.Application.Editing;
using ClipInstant.Application.Files;
using ClipInstant.Application.Ports;
using ClipInstant.Application.Settings;
using ClipInstant.Application.Workspace;
using ClipInstant.Bootstrap;
using ClipInstant.Domain.Editing;
using ClipInstant.Domain.Workspace;
using ClipInstant.Infrastructure.Configuration;
using ClipInstant.Infrastructure.Imaging;
using ClipInstant.Presentation.Localization;
using ClipInstant.Presentation.Settings;
using ClipInstant.Presentation.Shell;
using ClipInstant.Presentation.Theming;
using ClipInstant.Presentation.Workspace;

namespace ClipInstant.Tests;

/// <summary>画面を表示せずに組み立て、経路・言語/テーマ切替時の状態保持を内部確認する。実機表示の確認ではない。</summary>
public class ShellTests
{
    private sealed class Harness : IDisposable
    {
        private readonly TempDir _dir = new();

        private readonly ImageEditingCommands? _imaging;

        public Harness(string language = "ja", IClipboardImages? clipboard = null, IFileDialogs? dialogs = null)
        {
            Log = new MemoryLog();
            var store = new JsonSettingsStore(_dir.Path);
            Settings = new SettingsService(store, Log, store.Load());
            Text = new Localizer(Log, language);
            ThemeSource = new FakeThemeSource();
            Theme = new ThemeManager(ThemeSource, Settings.Current.Theme);
            AppHost.ConnectSettings(Settings, Log, Text, Theme, "ja-JP");
            Dispatcher = new CommandDispatcher(Log);
            Workspace = new WorkspaceService();
            Workspace.Register(Dispatcher);
            // 画像表示の試験は画像表示から始める（起動時は一覧、L1）。
            Workspace.Model.ToggleList();
            if (clipboard is not null)
            {
                _imaging = new ImageEditingCommands(Workspace, clipboard, Store);
                _imaging.Register(Dispatcher);
            }
            else
            {
                MockEditingCommands.Register(Dispatcher, Workspace.Model);
            }

            var files = _imaging is not null && dialogs is not null ? new ImageFileService(Workspace, _imaging, new WindowsImageFiles(), Log, _dir.File("drag")) : null;
            Context = new ShellContext(Dispatcher, Workspace, Settings, Text, Theme, Log, Folders, _dir.Path, _dir.File("logs"), "test", Store.FindBitmap,
                _imaging, null, files, dialogs);
            Form = new MainForm(Context);
        }

        public MemoryLog Log { get; }
        public SettingsService Settings { get; }
        public Localizer Text { get; }
        public FakeThemeSource ThemeSource { get; }
        public ThemeManager Theme { get; }
        public CommandDispatcher Dispatcher { get; }
        public WorkspaceService Workspace { get; }
        public MainForm Form { get; }
        public ShellContext Context { get; }
        public FakeFolderLauncher Folders { get; } = new();
        public BitmapImageStore Store { get; } = new();

        public void Dispose()
        {
            Form.Dispose();
            _imaging?.Dispose();
            Store.Dispose();
            _dir.Dispose();
        }
    }

    private sealed class FakeDialogs : IFileDialogs
    {
        public IReadOnlyList<string>? Open { get; set; }
        public (string Path, ImageFileFormat Format)? Save { get; set; }
        public bool Answer { get; set; } = true;
        public List<string> Asked { get; } = [];
        public List<(string? Folder, string Name, string Title)> SaveRequests { get; } = [];
        public IReadOnlyList<string>? PickOpen(IWin32Window owner, string? folder) => Open;
        public (string Path, ImageFileFormat Format)? PickSave(IWin32Window owner, string? folder, string fileName, ImageFileFormat format, string titleKey, bool overwritePrompt)
        {
            SaveRequests.Add((folder, fileName, titleKey));
            return Save;
        }
        public bool Confirm(IWin32Window owner, string message)
        {
            Asked.Add(message);
            return Answer;
        }
    }

    [Fact]
    public void File_menu_has_open_save_entries_and_no_ribbon_buttons()
    {
        Assert.Equal(new string?[] { CommandIds.NewTab, CommandIds.DeleteTab, null, CommandIds.FileOpen, null, CommandIds.FileSave, CommandIds.FileSaveAs, CommandIds.FileSaveAll, null, CommandIds.OpenSettings, null, CommandIds.Exit }.AsEnumerable(),
            CommandCatalog.Menus[0].Items);
        Assert.DoesNotContain(CommandCatalog.Ribbon, id => id is not null && id.StartsWith("file.", StringComparison.Ordinal));
        Assert.Equal(CommandIds.FileOpen, CommandCatalog.Shortcuts[Keys.Control | Keys.O]);
        Assert.Equal(CommandIds.FileSave, CommandCatalog.Shortcuts[Keys.Control | Keys.S]);
        Assert.DoesNotContain(CommandIds.FileSaveAll, CommandCatalog.Shortcuts.Values);
    }

    [Fact]
    public void Ctrl_O_opens_files_shows_the_file_name_on_the_tab_and_remembers_the_folder()
    {
        Sta.Run(() =>
        {
            using var dir = new TempDir();
            var path = dir.File("shot.png");
            using (var b = new Bitmap(6, 4)) b.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            var dialogs = new FakeDialogs { Open = [path] };
            using var h = new Harness(clipboard: new OneImageClipboard(5, 5), dialogs: dialogs);

            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.O));

            Assert.Equal("shot.png", h.Workspace.Model.Selected.Source!.FileName);
            Assert.Equal(dir.Path, h.Settings.Current.Files.Folder);
            Assert.Equal(h.Text.T("status.file.opened", ["shot.png", 6, 4]), h.Form.StatusText);
            var result = h.Log.Events.Last(e => e.EventId == "command.result");
            Assert.Equal((CommandIds.FileOpen, "key", "success"), (result.CommandId, result.Route, result.Result));

            // 貼り付けで結び付けが外れ、Ctrl+Sは名前を付けて保存になる（取消は何も変えない）。
            h.Dispatcher.Execute(new CommandRequest(CommandIds.Paste, CommandRoute.Key));
            Assert.Null(h.Workspace.Model.Selected.Source);
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.S));
            Assert.Equal("dialog.saveAs.title", dialogs.SaveRequests.Single().Title);
            Assert.StartsWith("ClipInstant_", dialogs.SaveRequests[0].Name);
            Assert.Equal(h.Text.T("status.file.cancelled"), h.Form.StatusText);
        });
    }

    [Fact]
    public void Save_asks_before_overwriting_a_file_changed_by_another_app()
    {
        Sta.Run(() =>
        {
            using var dir = new TempDir();
            var path = dir.File("a.png");
            using (var b = new Bitmap(8, 8)) b.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            var dialogs = new FakeDialogs { Open = [path], Answer = false };
            using var h = new Harness(clipboard: new OneImageClipboard(5, 5), dialogs: dialogs);
            h.Form.HandleShortcut(Keys.Control | Keys.O);
            h.Dispatcher.Execute(new CommandRequest(CommandIds.Mosaic, CommandRoute.Ribbon, null, new PixelRect(0, 0, 4, 4)));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(3));

            h.Form.HandleShortcut(Keys.Control | Keys.S);
            Assert.Single(dialogs.Asked);
            Assert.True(h.Context.Files!.IsModified(h.Workspace.Model.Selected));

            dialogs.Answer = true;
            h.Form.HandleShortcut(Keys.Control | Keys.S);
            Assert.False(h.Context.Files.IsModified(h.Workspace.Model.Selected));
            Assert.Equal(h.Text.T("status.file.saved", ["a.png"]), h.Form.StatusText);
        });
    }

    [Fact]
    public void Save_all_asks_the_base_name_once_and_confirms_counts()
    {
        Sta.Run(() =>
        {
            using var dir = new TempDir();
            var dialogs = new FakeDialogs { Save = (dir.File("capture.jpg"), ImageFileFormat.Jpeg) };
            using var h = new Harness(clipboard: new OneImageClipboard(5, 5), dialogs: dialogs);
            h.Dispatcher.Execute(new CommandRequest(CommandIds.Paste, CommandRoute.Key));
            h.Dispatcher.Execute(new CommandRequest(CommandIds.NewTab, CommandRoute.Key));
            h.Dispatcher.Execute(new CommandRequest(CommandIds.Paste, CommandRoute.Key));

            h.Form.Issue(CommandIds.FileSaveAll, CommandRoute.Menu);

            Assert.Equal("dialog.saveAll.title", dialogs.SaveRequests.Single().Title);
            Assert.Contains("capture-001.jpg", dialogs.Asked.Single());
            Assert.True(File.Exists(dir.File("capture-002.jpg")));
            Assert.Equal(new FileDialogDefaults(dir.Path, ImageFileFormat.Jpeg, "capture"), h.Settings.Current.Files);
            Assert.Equal(h.Text.T("status.file.savedAll", [2, 0]), h.Form.StatusText);
        });
    }

    [Fact]
    public void Close_left_and_right_keep_the_target_and_ctrl_w_closes_without_asking()
    {
        Sta.Run(() =>
        {
            var dialogs = new FakeDialogs();
            using var h = new Harness(clipboard: new OneImageClipboard(5, 5), dialogs: dialogs);
            for (var i = 0; i < 4; i++) h.Dispatcher.Execute(new CommandRequest(CommandIds.NewTab, CommandRoute.Key));
            var ids = h.Workspace.Model.Tabs.Select(t => t.Id).ToList();

            Assert.Equal(CommandResultKind.Success, h.Form.Issue(CommandIds.CloseTabsLeft, CommandRoute.Context, ids[2]).Kind);
            Assert.Equal(ids[2..], h.Workspace.Model.Tabs.Select(t => t.Id));
            Assert.Equal(ids[2], h.Workspace.Model.SelectedId);
            Assert.Equal(CommandResultKind.Rejected, h.Form.Issue(CommandIds.CloseTabsLeft, CommandRoute.Context, ids[2]).Kind);
            h.Form.Issue(CommandIds.CloseTabsRight, CommandRoute.Context, ids[2]);
            Assert.Equal([ids[2]], h.Workspace.Model.Tabs.Select(t => t.Id));
            Assert.Empty(dialogs.Asked); // 変更ありのファイルがなければ確認しない

            h.Dispatcher.Execute(new CommandRequest(CommandIds.Paste, CommandRoute.Key));
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.W));
            Assert.Empty(dialogs.Asked);
            Assert.False(h.Workspace.Model.Selected.HasContent);
            Assert.Equal(h.Text.T("command.tab.delete"), AllMenuItems(h.Form.MenuBar.Items).Single(i => i.ShortcutKeyDisplayString == "Ctrl+W").Text);
        });
    }

    [Fact]
    public void Esc_returns_to_the_list_after_cancelling_and_ctrl_l_toggles_the_list()
    {
        Sta.Run(() =>
        {
            using var h = new Harness(clipboard: new OneImageClipboard(5, 5));
            var model = h.Workspace.Model;
            h.Dispatcher.Execute(new CommandRequest(CommandIds.Paste, CommandRoute.Key));
            Assert.False(model.IsListMode);
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.A));
            Assert.True(h.Form.HandleShortcut(Keys.Escape)); // 先に選択を解く
            Assert.False(model.IsListMode);
            Assert.Null(h.Form.View.Selection);
            Assert.True(h.Form.HandleShortcut(Keys.Escape)); // 取り消すものがなければ一覧へ
            Assert.True(model.IsListMode);
            Assert.False(h.Form.HandleShortcut(Keys.Escape)); // 一覧のEscは何もしない

            Assert.True(h.Form.HandleShortcut(Keys.Enter)); // Enterで開き直す
            Assert.False(model.IsListMode);
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.L));
            Assert.True(model.IsListMode);
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.L));
            Assert.False(model.IsListMode);
            Assert.Equal(h.Text.T("command.view.list"), AllMenuItems(h.Form.MenuBar.Items).Single(i => i.ShortcutKeyDisplayString == "Ctrl+L").Text);
        });
    }

    [Fact]
    public void Arrow_keys_step_tabs_in_image_view_and_stop_at_the_ends()
    {
        Sta.Run(() =>
        {
            using var h = new Harness(clipboard: new OneImageClipboard(200, 100));
            var model = h.Workspace.Model;
            for (var i = 0; i < 3; i++) h.Dispatcher.Execute(new CommandRequest(CommandIds.Paste, CommandRoute.Key));
            if (model.IsListMode) model.ToggleList();
            Assert.Equal(3, model.Tabs.Count);
            Assert.Equal(2, model.IndexOf(model.SelectedId));

            Assert.True(h.Form.HandleShortcut(Keys.Right)); // 右端では止まる（回らない）
            Assert.Equal(2, model.IndexOf(model.SelectedId));
            Assert.True(h.Form.HandleShortcut(Keys.Left));
            Assert.True(h.Form.HandleShortcut(Keys.Left));
            Assert.Equal(0, model.IndexOf(model.SelectedId));
            Assert.False(model.IsListMode);
            Assert.True(h.Form.HandleShortcut(Keys.Left)); // 左端でも止まる
            Assert.Equal(0, model.IndexOf(model.SelectedId));
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.Shift | Keys.Tab)); // Ctrl+Tab系は今どおり回る
            Assert.Equal(2, model.IndexOf(model.SelectedId));

            Assert.True(h.Form.HandleShortcut(Keys.Left));
            Assert.Equal(1, model.IndexOf(model.SelectedId));

            // 一覧では従来の選択の移動。
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.L));
            Assert.True(model.IsListMode);
            Assert.True(h.Form.HandleShortcut(Keys.Right));
            Assert.Equal(2, model.IndexOf(model.SelectedId));
            Assert.True(model.IsListMode);
        });
    }

    private sealed class QueuedClipboard(params Size[] sizes) : IClipboardImages
    {
        private int _next;
        public ClipboardImageResult ReadImage()
        {
            var size = sizes[Math.Min(_next++, sizes.Length - 1)];
            return new(new BitmapPixels(new Bitmap(size.Width, size.Height)));
        }
        public string? WriteImage(IImagePixels image) => null;
    }

    [Fact]
    public void Switching_tabs_in_image_view_fits_an_overflowing_image_and_keeps_a_fitting_zoom()
    {
        Sta.Run(() =>
        {
            using var h = new Harness(clipboard: new QueuedClipboard(new Size(4000, 3000), new Size(10, 10), new Size(4000, 3000)));
            var model = h.Workspace.Model;
            h.Form.Issue(CommandIds.Paste, CommandRoute.Key);
            h.Form.Issue(CommandIds.Paste, CommandRoute.Key);
            if (model.IsListMode) model.ToggleList();
            h.Form.Issue(CommandIds.ZoomIn, CommandRoute.Ribbon); // 小さい画像を拡大しても収まる
            var small = h.Form.View.Zoom;
            Assert.True(small > 1f);

            Assert.True(h.Form.HandleShortcut(Keys.Left)); // 大きい画像は100%のままではあふれるので全体表示
            Assert.True(h.Form.View.Zoom < 1f);
            Assert.Equal(h.Form.View.FitZoom, h.Form.View.Zoom);
            h.Form.Issue(CommandIds.ZoomIn, CommandRoute.Ribbon);
            h.Form.Issue(CommandIds.ZoomIn, CommandRoute.Ribbon);
            Assert.True(h.Form.View.Zoom > h.Form.View.FitZoom);

            Assert.True(h.Form.HandleShortcut(Keys.Right)); // 収まる倍率は保つ
            Assert.Equal(small, h.Form.View.Zoom);
            h.Form.Issue(CommandIds.SelectTab, CommandRoute.Tab, model.Tabs[0].Id); // タブのクリックでも同じ
            Assert.Equal(h.Form.View.FitZoom, h.Form.View.Zoom);

            // 新しいタブへの貼り付けは切替ではないので倍率100%のまま（あふれても全体表示にしない）。
            h.Form.Issue(CommandIds.Paste, CommandRoute.Key);
            Assert.Equal(3, model.Tabs.Count);
            Assert.Equal(1f, h.Form.View.Zoom);
            Assert.False(model.IsListMode);
        });
    }

    [Fact]
    public void Tool_bar_shows_mode_specific_key_hint_only_without_a_tool()
    {
        Sta.Run(() =>
        {
            using var h = new Harness(clipboard: new OneImageClipboard(40, 30));
            var bar = h.Form.PropertyBar;
            h.Form.Issue(CommandIds.Paste, CommandRoute.Key);
            Assert.False(h.Workspace.Model.IsListMode);
            Assert.Equal(["Esc 一覧へ", "· ←→ タブ", "· Ctrl+Z/Y 戻す/やり直し", "· Ctrl+Shift+C 全体コピー", "· 右ドラッグ スクロール", "· Ctrl+C/V コピー/貼り付け", "· Ctrl+A すべて選択", "· Ctrl+ホイール ズーム"], bar.HintForCheck);

            Assert.True(h.Form.HandleShortcut(Keys.Escape));
            Assert.True(h.Workspace.Model.IsListMode);
            Assert.Equal(["Enter 開く", "· Delete 閉じる", "· Ctrl+Z/Y 戻す/やり直し", "· Ctrl+ホイール 大きさ", "· Ctrl+C/V コピー/貼り付け", "· ドラッグ 並べ替え"], bar.HintForCheck);
            Assert.True(h.Form.HandleShortcut(Keys.Enter));

            // ツールの設定中は案内を出さず、終えたら画像表示の案内に戻る。
            Assert.Equal("status.crop.waiting", h.Form.Issue(CommandIds.Crop, CommandRoute.Ribbon).MessageKey);
            Assert.Equal(ActiveTool.Crop, bar.Tool);
            Assert.Empty(bar.HintForCheck);
            Assert.True(h.Form.HandleShortcut(Keys.Escape));
            Assert.Equal(ActiveTool.None, bar.Tool);
            Assert.Equal("Esc 一覧へ", bar.HintForCheck[0]);

            h.Text.SetLanguage("en");
            Assert.Equal(["Esc List", "· ←→ Tab", "· Ctrl+Z/Y Undo/Redo", "· Ctrl+Shift+C Copy all", "· Right-drag Scroll", "· Ctrl+C/V Copy/Paste", "· Ctrl+A Select all", "· Ctrl+Wheel Zoom"], bar.HintForCheck);
            Assert.True(h.Form.HandleShortcut(Keys.Escape));
            Assert.Equal("Enter Open", bar.HintForCheck[0]);
        });
    }

    [Fact]
    public void Tool_bar_hint_drops_trailing_items_when_narrow()
    {
        Sta.Run(() =>
        {
            using var h = new Harness();
            var bar = h.Form.PropertyBar;
            h.Form.MinimumSize = Size.Empty; // 狭い窓を作るため最小幅を外す
            h.Form.Width = 1600;
            Assert.Equal(8, bar.HintForCheck.Count);
            var all = bar.HintForCheck;
            h.Form.Width = 200;
            Assert.True(bar.Width < 200);
            var shown = bar.HintForCheck;
            Assert.InRange(shown.Count, 1, 2); // 1件目は残し、項目の途中では切らない
            Assert.Equal(all.Take(shown.Count), shown);
            h.Form.Width = 1600;
            Assert.Equal(8, bar.HintForCheck.Count);
        });
    }

    [Fact]
    public void Closing_many_asks_only_when_a_modified_file_is_included()
    {
        Sta.Run(() =>
        {
            using var dir = new TempDir();
            var path = dir.File("a.png");
            using (var b = new Bitmap(8, 8)) b.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            var dialogs = new FakeDialogs { Open = [path], Answer = false };
            using var h = new Harness(clipboard: new OneImageClipboard(5, 5), dialogs: dialogs);
            h.Form.HandleShortcut(Keys.Control | Keys.O);
            h.Dispatcher.Execute(new CommandRequest(CommandIds.Mosaic, CommandRoute.Ribbon, null, new PixelRect(0, 0, 4, 4)));
            h.Dispatcher.Execute(new CommandRequest(CommandIds.NewTab, CommandRoute.Key));
            h.Dispatcher.Execute(new CommandRequest(CommandIds.Paste, CommandRoute.Key));
            var last = h.Workspace.Model.SelectedId;

            h.Form.Issue(CommandIds.CloseTabsLeft, CommandRoute.Context, last);
            Assert.Contains("a.png", dialogs.Asked.Single());
            Assert.Equal(2, h.Workspace.Model.Tabs.Count);
            Assert.Equal(h.Text.T("status.tab.closeCancelled"), h.Form.StatusText);

            dialogs.Answer = true;
            h.Form.Issue(CommandIds.CloseTabsLeft, CommandRoute.Context, last);
            Assert.Single(h.Workspace.Model.Tabs);
        });
    }

    [Fact]
    public void Tab_strip_scrolls_to_the_selected_tab_and_shows_scroll_buttons_only_when_overflowing()
    {
        Sta.Run(() =>
        {
            using var h = new Harness();
            h.Form.Size = new Size(520, 400);
            h.Form.PerformLayout();
            var strip = h.Form.TabBar;
            Assert.False(strip.CanScrollLeft || strip.CanScrollRight);
            for (var i = 0; i < 12; i++) h.Dispatcher.Execute(new CommandRequest(CommandIds.NewTab, CommandRoute.Key));
            strip.Render(h.Workspace.Model, h.Text);

            Assert.True(strip.ScrollOffset > 0);
            Assert.True(strip.CanScrollLeft);
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.Tab)); // 端から先頭へ回る
            strip.Render(h.Workspace.Model, h.Text);
            Assert.Equal(h.Workspace.Model.Tabs[0].Id, h.Workspace.Model.SelectedId);
            Assert.Equal(0, strip.ScrollOffset);
            Assert.True(strip.ScrollBy(+1));
            Assert.True(strip.ScrollOffset > 0);
            h.Form.HandleShortcut(Keys.Control | Keys.PageUp);
            Assert.Equal(h.Workspace.Model.Tabs[^1].Id, h.Workspace.Model.SelectedId);
        });
    }

    private sealed class OneImageClipboard(int width, int height) : IClipboardImages
    {
        public ClipboardImageResult ReadImage() => new(new BitmapPixels(new Bitmap(width, height)));
        public string? WriteImage(IImagePixels image) => null;
    }

    [Fact]
    public void Crop_wait_is_one_shot_and_normal_drag_only_selects()
    {
        Sta.Run(() =>
        {
            using var h = new Harness(clipboard: new OneImageClipboard(40, 30));
            Assert.Equal("crop.unavailable", h.Form.Issue(CommandIds.Crop, CommandRoute.Ribbon).ErrorCode);
            h.Form.Issue(CommandIds.Paste, CommandRoute.Key);
            var original = h.Workspace.Model.Selected.Image;
            h.Form.Issue(CommandIds.Crop, CommandRoute.Ribbon);
            Assert.Equal(ActiveTool.Crop, h.Form.PropertyBar.Tool);
            Assert.Equal(original, h.Workspace.Model.Selected.Image);
            h.Form.View.Canvas.DragForCheck(new(3, 3), new(3, 3));
            Assert.Equal(ActiveTool.Crop, h.Form.PropertyBar.Tool);
            h.Form.Issue(CommandIds.ZoomIn, CommandRoute.Ribbon);
            Assert.Equal(ActiveTool.Crop, h.Form.PropertyBar.Tool);
            h.Text.SetLanguage("en");
            Assert.Equal(ActiveTool.Crop, h.Form.PropertyBar.Tool);
            h.Form.View.Canvas.DragForCheck(new(3, 3), new(15, 15));
            Assert.NotEqual(original, h.Workspace.Model.Selected.Image);
            Assert.Equal(ActiveTool.None, h.Form.PropertyBar.Tool);
            Assert.Null(h.Form.View.Selection);
            Assert.Equal("drag", h.Log.Events.Last(e => e.CommandId == CommandIds.Crop).Route);
            var cropped = h.Workspace.Model.Selected.Image;
            h.Form.View.Canvas.DragForCheck(new(1, 1), new(7, 7));
            Assert.Equal(cropped, h.Workspace.Model.Selected.Image);
            Assert.NotNull(h.Form.View.Selection);
            h.Form.Issue(CommandIds.Undo, CommandRoute.Key);
            Assert.Equal(original, h.Workspace.Model.Selected.Image);
        });
    }

    [Fact]
    public void Crop_wait_cancellation_and_rejection_keep_image_and_history()
    {
        Sta.Run(() =>
        {
            using var h = new Harness(clipboard: new OneImageClipboard(40, 30));
            h.Form.Issue(CommandIds.Paste, CommandRoute.Key);
            var original = h.Workspace.Model.Selected.Image;
            var canvas = h.Form.View.Canvas;
            h.Form.Issue(CommandIds.Crop, CommandRoute.Ribbon);
            canvas.DragForCheck(new(-10, -10), new(10, 10));
            Assert.Null(h.Form.View.Selection);
            Assert.Equal(original, h.Workspace.Model.Selected.Image);
            h.Form.Issue(CommandIds.Crop, CommandRoute.Menu);
            Assert.Equal(ActiveTool.None, h.Form.PropertyBar.Tool);
            h.Form.Issue(CommandIds.Crop, CommandRoute.Menu);
            canvas.DragForCheck(new(0, 0), new(39, 29));
            Assert.Equal(original, h.Workspace.Model.Selected.Image);
            Assert.Equal(ActiveTool.None, h.Form.PropertyBar.Tool);
            Assert.NotNull(h.Form.View.Selection);
            Assert.Equal("rejected", h.Log.Events.Last(e => e.CommandId == CommandIds.Crop).Result);
            h.Form.HandleShortcut(Keys.Escape);
            h.Form.Issue(CommandIds.Crop, CommandRoute.Ribbon);
            foreach (var (method, point) in new[] { ("OnMouseDown", new Point(2, 2)), ("OnMouseMove", new Point(15, 15)) })
                typeof(ImageCanvas).GetMethod(method, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .Invoke(canvas, [new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0)]);
            canvas.Capture = false;
            Assert.Equal(ActiveTool.None, h.Form.PropertyBar.Tool);
            Assert.Null(h.Form.View.Selection);
            Assert.Equal(original, h.Workspace.Model.Selected.Image);
            h.Form.Issue(CommandIds.Crop, CommandRoute.Ribbon);
            h.Form.Issue(CommandIds.NewTab, CommandRoute.Tab);
            Assert.Equal(ActiveTool.None, h.Form.PropertyBar.Tool);
            h.Form.Issue(CommandIds.SelectTab, CommandRoute.Tab, h.Workspace.Model.Tabs[0].Id);
            Assert.Equal(original, h.Workspace.Model.Selected.Image);
            h.Form.Issue(CommandIds.Crop, CommandRoute.Ribbon);
            typeof(MainForm).GetMethod("OnDeactivate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(h.Form, [EventArgs.Empty]);
            Assert.Equal(ActiveTool.None, h.Form.PropertyBar.Tool);
            Assert.Equal(original, h.Workspace.Model.Selected.Image);
            Assert.Equal(CommandResultKind.Success, h.Form.Issue(CommandIds.Undo, CommandRoute.Key).Kind);
        });
    }

    [Fact]
    public void Crop_receives_canvas_selection_and_escape_clears_it()
    {
        Sta.Run(() =>
        {
            using var h = new Harness(clipboard: new OneImageClipboard(40, 30));
            h.Form.Issue(CommandIds.Paste, CommandRoute.Key);
            var canvas = h.Form.View.Canvas;

            canvas.DragForCheck(new Point(2, 3), new Point(9, 9));
            Assert.True(h.Form.HandleShortcut(Keys.Escape));
            Assert.Null(h.Form.View.Selection);
            Assert.True(h.Form.HandleShortcut(Keys.Escape)); // 取り消すものがなければ一覧へ（L1）
            Assert.True(h.Workspace.Model.IsListMode);
            Assert.True(h.Form.HandleShortcut(Keys.Enter));
            Assert.Equal("status.crop.waiting", h.Form.Issue(CommandIds.Crop, CommandRoute.Ribbon).MessageKey);
            Assert.True(h.Form.HandleShortcut(Keys.Escape));

            canvas.DragForCheck(new Point(2, 3), new Point(9, 9));
            var result = h.Form.Issue(CommandIds.Crop, CommandRoute.Menu);

            Assert.Equal(CommandResultKind.Success, result.Kind);
            Assert.Equal(new ImageContent(h.Workspace.Model.Selected.Image!.Id, 8, 7), h.Workspace.Model.Selected.Image);
            Assert.Null(h.Form.View.Selection);
            Assert.Equal("success", h.Log.Events.Last(e => e.CommandId == CommandIds.Crop).Result);
        });
    }

    [Fact]
    public void Zoom_commands_change_view_only_and_reject_without_image()
    {
        Sta.Run(() =>
        {
            using var h = new Harness(clipboard: new OneImageClipboard(400, 300));
            Assert.Equal("zoom.unavailable", h.Form.Issue(CommandIds.ZoomIn, CommandRoute.Ribbon).ErrorCode);

            h.Form.Issue(CommandIds.Paste, CommandRoute.Key);
            var image = h.Workspace.Model.Selected.Image;
            h.Form.View.Canvas.DragForCheck(new Point(2, 3), new Point(9, 9));
            var selection = h.Form.View.Selection;

            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.Oemplus));
            Assert.Equal(1.5f, h.Form.View.Zoom);
            Assert.Equal(h.Text.T("status.zoom.changed", [150]), h.Form.StatusText);
            Assert.True(h.Form.View.Canvas.WheelForCheck(new Point(5, 5), -120, control: true));
            Assert.Equal(1f, h.Form.View.Zoom);
            Assert.Equal("wheel", h.Log.Events.Last().Route);
            Assert.False(h.Form.View.Canvas.WheelForCheck(new Point(5, 5), -120, control: false));
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.D0));
            Assert.True(h.Form.View.Zoom <= 1f);

            for (var i = 0; i < ZoomSteps.Steps.Length; i++) h.Form.Issue(CommandIds.ZoomIn, CommandRoute.Menu);
            Assert.Equal(ZoomSteps.Max, h.Form.View.Zoom);
            Assert.Equal("zoom.limit", h.Form.Issue(CommandIds.ZoomIn, CommandRoute.Menu).ErrorCode);

            Assert.Equal(image, h.Workspace.Model.Selected.Image);
            Assert.Equal(selection, h.Form.View.Selection);
            Assert.Equal(CommandResultKind.Success, h.Form.Issue(CommandIds.Undo, CommandRoute.Key).Kind);
            Assert.Equal(CommandResultKind.Rejected, h.Form.Issue(CommandIds.Undo, CommandRoute.Key).Kind);

            h.Form.Issue(CommandIds.NewTab, CommandRoute.Tab);
            Assert.Equal("zoom.unavailable", h.Form.Issue(CommandIds.ZoomOut, CommandRoute.Key).ErrorCode);

            // 一覧では同じ操作で縮小画像の大きさを変え、全体表示は既定（中）に戻す（L1）。画像の倍率は変えない。
            h.Form.Issue(CommandIds.ToggleList, CommandRoute.Tab);
            var zoom = h.Form.View.Zoom;
            Assert.Equal(1, h.Form.View.ThumbnailStep);
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.OemMinus));
            Assert.Equal(0, h.Form.View.ThumbnailStep);
            Assert.Equal(h.Text.T("status.list.size", [h.Text.T("list.size.0")]), h.Form.StatusText);
            Assert.Equal("list.sizeLimit", h.Form.Issue(CommandIds.ZoomOut, CommandRoute.Ribbon).ErrorCode);
            for (var i = 0; i < 3; i++) h.Form.Issue(CommandIds.ZoomIn, CommandRoute.Ribbon);
            Assert.Equal(3, h.Form.View.ThumbnailStep);
            Assert.Equal(h.Text.T("status.list.size", [h.Text.T("list.size.3")]), h.Form.StatusText);
            Assert.Equal("list.sizeLimit", h.Form.Issue(CommandIds.ZoomIn, CommandRoute.Ribbon).ErrorCode);
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.D0));
            Assert.Equal(1, h.Form.View.ThumbnailStep);
            Assert.Equal(zoom, h.Form.View.Zoom);

            // 設定画面と同じ値として保存し、設定の変更は一覧へ反映する（段階4）。
            Assert.Equal(ThumbnailSize.Medium, h.Settings.Current.ListThumbnailSize);
            h.Form.Issue(CommandIds.ZoomOut, CommandRoute.Ribbon);
            Assert.Equal(ThumbnailSize.Small, h.Settings.Current.ListThumbnailSize);
            Assert.Contains("\"listThumbnailSize\": \"small\"", File.ReadAllText(Path.Combine(h.Context.DataDirectory, "settings.json")));
            h.Settings.Update(h.Settings.Current with { ListThumbnailSize = ThumbnailSize.Large });
            Assert.Equal(2, h.Form.View.ThumbnailStep);
        });
    }

    [Fact]
    public void List_keys_move_the_selection_open_with_enter_and_close_with_delete()
    {
        Sta.Run(() =>
        {
            using var h = new Harness(clipboard: new OneImageClipboard(40, 30));
            h.Form.Issue(CommandIds.Paste, CommandRoute.Key);
            h.Form.Issue(CommandIds.Paste, CommandRoute.Key);
            h.Form.Issue(CommandIds.Paste, CommandRoute.Key);
            var ids = h.Workspace.Model.Tabs.Select(t => t.Id).ToList();
            h.Form.Issue(CommandIds.ToggleList, CommandRoute.Tab);
            Assert.Equal(ids[2], h.Workspace.Model.SelectedId);

            Assert.True(h.Form.HandleShortcut(Keys.Left));
            Assert.Equal(ids[1], h.Workspace.Model.SelectedId);
            Assert.True(h.Form.HandleShortcut(Keys.Home));
            Assert.Equal(ids[0], h.Workspace.Model.SelectedId);
            Assert.True(h.Form.HandleShortcut(Keys.Left));
            Assert.Equal(ids[0], h.Workspace.Model.SelectedId);
            Assert.True(h.Form.HandleShortcut(Keys.End));
            Assert.Equal(ids[2], h.Workspace.Model.SelectedId);
            Assert.True(h.Workspace.Model.IsListMode);

            Assert.True(h.Form.HandleShortcut(Keys.Delete));
            Assert.Equal([ids[0], ids[1]], h.Workspace.Model.Tabs.Select(t => t.Id));
            Assert.True(h.Workspace.Model.IsListMode);

            Assert.True(h.Form.HandleShortcut(Keys.Enter));
            Assert.False(h.Workspace.Model.IsListMode);
            Assert.Equal(ids[1], h.Workspace.Model.SelectedId);
            // 画像表示では一覧のキーとして扱わない（←はタブの移動、2026-11-06）。
            Assert.True(h.Form.HandleShortcut(Keys.Left));
            Assert.Equal(ids[0], h.Workspace.Model.SelectedId);
            Assert.False(h.Workspace.Model.IsListMode);
            Assert.False(h.Form.HandleShortcut(Keys.Delete));
            Assert.Equal(2, h.Workspace.Model.Tabs.Count);
        });
    }

    [Fact]
    public void Shift_arrows_extend_and_shrink_selection_and_batch_close_round_trips()
    {
        Sta.Run(() =>
        {
            using var h = new Harness(clipboard: new OneImageClipboard(40, 30));
            for (var i = 0; i < 3; i++) h.Form.Issue(CommandIds.Paste, CommandRoute.Key);
            h.Form.Issue(CommandIds.ToggleList, CommandRoute.Tab);
            var original = h.Workspace.Model.Tabs.ToArray();
            var ids = original.Select(tab => tab.Id).ToArray();

            Assert.True(h.Form.HandleShortcut(Keys.Shift | Keys.Left));
            Assert.Equal(ids[1..], h.Form.View.SelectedTiles);
            Assert.True(h.Form.HandleShortcut(Keys.Shift | Keys.Right));
            Assert.Equal([ids[2]], h.Form.View.SelectedTiles);
            Assert.True(h.Form.HandleShortcut(Keys.Shift | Keys.Left));
            Assert.True(h.Form.HandleShortcut(Keys.Shift | Keys.Left));
            Assert.Equal(ids, h.Form.View.SelectedTiles);

            Assert.True(h.Form.HandleShortcut(Keys.Delete));
            Assert.False(Assert.Single(h.Workspace.Model.Tabs).HasContent);
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.Z));
            Assert.Equal(original, h.Workspace.Model.Tabs.ToArray());
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.Y));
            Assert.False(Assert.Single(h.Workspace.Model.Tabs).HasContent);
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.Z));
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.A));
            Assert.Equal(ids, h.Form.View.SelectedTiles);
        });
    }

    [Fact]
    public void Drag_out_passes_only_files_of_the_selection_and_reports_cancel()
    {
        Sta.Run(() =>
        {
            using var h = new Harness(clipboard: new QueuedClipboard(new Size(10, 10), new Size(20, 20), new Size(30, 30)), dialogs: new FakeDialogs());
            for (var i = 0; i < 3; i++) h.Form.Issue(CommandIds.Paste, CommandRoute.Key);
            h.Form.Issue(CommandIds.ToggleList, CommandRoute.Tab);
            var ids = h.Workspace.Model.Tabs.Select(tab => tab.Id).ToArray();
            h.Form.View.SelectTile(ids[2], Keys.None);
            h.Form.View.SelectTile(ids[0], Keys.Control);
            var dropped = new List<IReadOnlyList<string>>();
            var effect = DragDropEffects.Copy;
            h.Form.StartFileDrag = paths =>
            {
                dropped.Add(paths);
                Assert.All(paths, p => Assert.True(File.Exists(p)));
                return effect;
            };

            // 選択に含まれるタイルを外へ出すと選択した全件、含まれないタイルならそのタイルだけ。
            h.Form.View.RaiseDragOutForCheck(ids[2]);
            Assert.Equal(["01-image-1.png", "02-image-3.png"], dropped[^1].Select(Path.GetFileName));
            Assert.Equal(h.Text.T("status.drag.done", [2]), h.Form.StatusText);
            effect = DragDropEffects.None;
            h.Form.View.RaiseDragOutForCheck(ids[1]);
            Assert.Equal(["01-image-2.png"], dropped[^1].Select(Path.GetFileName));
            Assert.Equal(h.Text.T("status.drag.cancelled", [1]), h.Form.StatusText);
            Assert.Equal([ids[0], ids[2]], h.Form.View.SelectedTiles);
        });
    }

    [Fact]
    public void Copy_with_several_selected_tiles_copies_them_one_by_one_in_list_order()
    {
        Sta.Run(() =>
        {
            using var h = new Harness(clipboard: new QueuedClipboard(new Size(10, 10), new Size(20, 20), new Size(30, 30), new Size(40, 40)));
            for (var i = 0; i < 4; i++) h.Form.Issue(CommandIds.Paste, CommandRoute.Key);
            h.Form.Issue(CommandIds.ToggleList, CommandRoute.Tab);
            var ids = h.Workspace.Model.Tabs.Select(tab => tab.Id).ToArray();
            // 4枚目→2枚目の順に選んでも、一覧の順（2枚目→4枚目）にコピーする。
            h.Form.View.SelectTile(ids[3], Keys.None);
            h.Form.View.SelectTile(ids[1], Keys.Control);
            string Sequence(string key, int n, int count, int image, int size) => h.Text.T(key, [n, count, image, size, size]);

            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.C));
            Assert.Equal(Sequence("status.copy.sequence", 1, 2, 2, 20), h.Form.StatusText);
            h.Form.Ribbon.Items.OfType<ToolStripButton>().Single(b => b.Text == h.Text.Plain("command.edit.copy")).PerformClick();
            Assert.Equal(Sequence("status.copy.sequenceLast", 2, 2, 4, 40), h.Form.StatusText);
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.C));
            Assert.Equal(Sequence("status.copy.sequence", 1, 2, 2, 20), h.Form.StatusText);

            // 組を変えたら先頭から。1枚のコピーを挟むと次の順にコピーも先頭から。
            h.Form.View.SelectTile(ids[0], Keys.Control);
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.C));
            Assert.Equal(Sequence("status.copy.sequence", 1, 3, 1, 10), h.Form.StatusText);
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.C));
            Assert.Equal(Sequence("status.copy.sequence", 2, 3, 2, 20), h.Form.StatusText);
            h.Form.Issue(CommandIds.Copy, CommandRoute.Context, ids[2]);
            Assert.Equal(h.Text.T("status.copy.done", [30, 30]), h.Form.StatusText);
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.C));
            Assert.Equal(Sequence("status.copy.sequence", 1, 3, 1, 10), h.Form.StatusText);
            Assert.Equal(3, h.Form.View.SelectedTiles.Count);
        });
    }

    [Fact]
    public void Copy_routes_use_selection_only_for_the_shown_image()
    {
        Sta.Run(() =>
        {
            using var h = new Harness(clipboard: new OneImageClipboard(40, 30));
            h.Form.Issue(CommandIds.Paste, CommandRoute.Key);
            var id = h.Workspace.Model.SelectedId;
            h.Form.View.Canvas.DragForCheck(new Point(2, 3), new Point(9, 9));

            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.C));
            Assert.Equal(h.Text.T("status.copy.selection", [8, 7]), h.Form.StatusText);
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.Shift | Keys.C));
            Assert.Equal(h.Text.T("status.copy.done", [40, 30]), h.Form.StatusText);
            h.Form.Ribbon.Items.OfType<ToolStripButton>().Single(b => b.Text == h.Text.Plain("command.edit.copy")).PerformClick();
            Assert.Equal(h.Text.T("status.copy.selection", [8, 7]), h.Form.StatusText);
            h.Form.Ribbon.Items.OfType<ToolStripButton>().Single(b => b.Text == h.Text.Plain("command.edit.copyAll")).PerformClick();
            Assert.Equal(h.Text.T("status.copy.done", [40, 30]), h.Form.StatusText);
            // タブ・一覧の右クリックは表示中の選択を使わず全体をコピーする。
            h.Form.Issue(CommandIds.Copy, CommandRoute.Context, id);
            Assert.Equal(h.Text.T("status.copy.done", [40, 30]), h.Form.StatusText);
            h.Form.Issue(CommandIds.Copy, CommandRoute.Context, id, fromImage: true);
            Assert.Equal(h.Text.T("status.copy.selection", [8, 7]), h.Form.StatusText);
            Assert.NotNull(h.Form.View.Selection);
        });
    }

    [Fact]
    public void Menu_ribbon_and_key_reach_the_same_command()
    {
        Sta.Run(() =>
        {
            using var h = new Harness();
            var pasteMenu = AllMenuItems(h.Form.MenuBar.Items).Single(i => i.Text == h.Text.T("command.edit.paste"));
            var pasteRibbon = h.Form.Ribbon.Items.OfType<ToolStripButton>().Single(b => b.Text == h.Text.Plain("command.edit.paste"));

            pasteMenu.PerformClick();
            pasteRibbon.PerformClick();
            Assert.True(h.Form.HandleShortcut(Keys.Control | Keys.V));

            var results = h.Log.Events.Where(e => e.EventId == "command.result").ToList();
            Assert.Equal(["menu", "ribbon", "key"], results.Select(e => e.Route));
            Assert.All(results, e =>
            {
                Assert.Equal(CommandIds.Paste, e.CommandId);
                Assert.Equal("mock", e.Result);
            });
            Assert.StartsWith("[mock]", h.Form.StatusText);
        });
    }

    [Fact]
    public void Every_menu_and_ribbon_command_is_registered()
    {
        Sta.Run(() =>
        {
            using var h = new Harness();
            var ids = CommandCatalog.Menus.SelectMany(m => m.Items).Concat(CommandCatalog.Ribbon).OfType<string>()
                .Concat(CommandCatalog.Shortcuts.Values).Distinct();

            Assert.All(ids, id => Assert.True(h.Dispatcher.IsRegistered(id), id));
        });
    }

    [Theory]
    [InlineData("ja")]
    [InlineData("en")]
    public void Menu_access_keys_are_unique_per_menu(string language)
    {
        Sta.Run(() =>
        {
            using var h = new Harness(language);
            AssertUniqueMnemonics(h.Form.MenuBar.Items);
        });
    }

    [Fact]
    public void Language_switch_keeps_tabs_selection_list_tool_and_values()
    {
        Sta.Run(() =>
        {
            using var h = new Harness();
            var firstId = h.Workspace.Model.SelectedId;
            h.Dispatcher.Execute(new CommandRequest(CommandIds.NewTab, CommandRoute.Tab));
            h.Dispatcher.Execute(new CommandRequest(CommandIds.ToggleList, CommandRoute.Tab));
            h.Dispatcher.Execute(new CommandRequest(CommandIds.SelectInList, CommandRoute.List, firstId));
            h.Dispatcher.Execute(new CommandRequest(CommandIds.ToolText, CommandRoute.Ribbon));
            var tabIds = h.Workspace.Model.Tabs.Select(t => t.Id).ToList();

            h.Settings.Update(h.Settings.Current with { Language = LanguageSetting.En });

            Assert.Equal("en", h.Text.Language);
            Assert.Equal(tabIds, h.Workspace.Model.Tabs.Select(t => t.Id));
            Assert.Equal(firstId, h.Workspace.Model.SelectedId);
            Assert.True(h.Workspace.Model.IsListMode);
            Assert.Equal(ActiveTool.Text, h.Form.PropertyBar.Tool);
            Assert.Equal("&Edit", h.Form.MenuBar.Items[1].Text);
            Assert.Equal("Settings changed.", h.Form.StatusText);
        });
    }

    [Fact]
    public void Theme_follows_setting_and_system_change()
    {
        Sta.Run(() =>
        {
            using var h = new Harness();
            Assert.Equal(ThemePalette.Light.Window, h.Form.BackColor);

            h.ThemeSource.Light = false;
            h.Theme.Refresh();
            Assert.Equal(ThemePalette.Dark.Window, h.Form.BackColor);

            h.Settings.Update(h.Settings.Current with { Theme = ThemeSetting.Light });
            Assert.Equal(ThemePalette.Light.Window, h.Form.BackColor);
            Assert.Equal(ThemePalette.Light.Chrome, h.Form.Ribbon.BackColor);
        });
    }

    [Fact]
    public void Ribbon_overflow_follows_theme_and_buttons_show_labels_below_icons()
    {
        Sta.Run(() =>
        {
            using var h = new Harness();
            h.ThemeSource.Light = false;
            h.Theme.Refresh();
            var overflow = h.Form.Ribbon.OverflowButton.DropDown;
            Assert.Equal(ThemePalette.Dark.Surface, overflow.BackColor);
            Assert.IsType<ThemedRenderer>(overflow.Renderer);

            var buttons = h.Form.Ribbon.Items.OfType<ToolStripButton>().ToList();
            Assert.All(buttons, b => Assert.Equal(TextImageRelation.ImageAboveText, b.TextImageRelation));
            Assert.All(buttons, b => Assert.Equal(ToolStripItemDisplayStyle.ImageAndText, b.DisplayStyle));
            Assert.Contains(buttons, b => b.Text == h.Text.Plain("command.app.settings").TrimEnd('.', '…'));
            Assert.DoesNotContain(buttons, b => b.Text.EndsWith('.'));
        });
    }

    [Fact]
    public void Settings_have_general_and_diagnostics_with_one_data_folder_row()
    {
        Sta.Run(() =>
        {
            using var h = new Harness();
            using var settings = new SettingsForm(h.Context);
            var nav = AllControls(settings).OfType<NavItem>().Select(n => n.Text).ToList();
            Assert.Equal([h.Text.T("settings.category.general"), h.Text.T("settings.category.diagnostics")], nav);
            Assert.Equal(["language", "listThumbnailSize", "restoreSession", "theme"], AllControls(settings).OfType<SettingRow>().Select(r => r.Name).Order());

            Click(AllControls(settings).OfType<NavItem>().Last());
            Assert.Equal(["dataFolder", "logLevel"], AllControls(settings).OfType<SettingRow>().Select(r => r.Name).Order());
            Click(AllControls(settings).OfType<SettingRow>().Single(r => r.Name == "dataFolder").Controls.OfType<Button>().Single());
            Assert.Equal([h.Context.DataDirectory], h.Folders.Opened);
        });
    }

    [Fact]
    public void Startup_notice_reports_settings_problem()
    {
        var notice = MainForm.SettingsNotice(new SettingsLoadResult(AppSettings.Default, SettingsLoadStatus.CorruptRecovered, [], true));
        Assert.Equal("status.settings.load.corrupt", notice?.Key);
        Assert.Null(MainForm.SettingsNotice(new SettingsLoadResult(AppSettings.Default, SettingsLoadStatus.Missing, [], true)));
    }

    private static IEnumerable<ToolStripMenuItem> AllMenuItems(ToolStripItemCollection items)
    {
        foreach (var item in items.OfType<ToolStripMenuItem>())
        {
            yield return item;
            foreach (var child in AllMenuItems(item.DropDownItems))
            {
                yield return child;
            }
        }
    }

    private static void AssertUniqueMnemonics(ToolStripItemCollection items)
    {
        var keys = items.OfType<ToolStripMenuItem>()
            .Select(i => Mnemonic(i.Text ?? string.Empty))
            .ToList();
        Assert.DoesNotContain(null, keys);
        Assert.Equal(keys.Count, keys.Distinct().Count());
        foreach (var item in items.OfType<ToolStripMenuItem>())
        {
            AssertUniqueMnemonics(item.DropDownItems);
        }
    }

    private static char? Mnemonic(string text)
    {
        for (var i = 0; i < text.Length - 1; i++)
        {
            if (text[i] == '&' && text[i + 1] != '&')
            {
                return char.ToUpperInvariant(text[i + 1]);
            }
        }

        return null;
    }

    /// <summary>未表示のフォームではPerformClickが働かないため、クリック処理を直接呼ぶ。</summary>
    private static void Click(Control control) =>
        typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(control, [EventArgs.Empty]);

    private static IEnumerable<Control> AllControls(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in AllControls(child))
            {
                yield return nested;
            }
        }
    }
}
