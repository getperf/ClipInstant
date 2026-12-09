using ClipInstant.Application.Commands;
using ClipInstant.Application.Editing;
using ClipInstant.Application.Ports;
using ClipInstant.Application.Settings;
using ClipInstant.Application.Workspace;
using ClipInstant.Bootstrap;
using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Editing;
using ClipInstant.Infrastructure.Configuration;
using ClipInstant.Infrastructure.Imaging;
using ClipInstant.Presentation.Annotations;
using ClipInstant.Presentation.Localization;
using ClipInstant.Presentation.Shell;
using ClipInstant.Presentation.Theming;
using ClipInstant.Presentation.Workspace;

namespace ClipInstant.Tests;

/// <summary>注釈（矢印・文字）の一時注釈・焼き込み・合成コピー・書式の保存と画面の操作を内部確認する。実機の操作感・IME・DPIの確認ではない。</summary>
public class AnnotationTests
{
    private static readonly int Red = unchecked((int)0xFFFF0000);
    private static readonly int Blue = unchecked((int)0xFF005ADC);

    internal sealed class Clipboard(int width, int height) : IClipboardImages
    {
        public Color Fill { get; set; } = Color.White;

        public List<Bitmap> Written { get; } = [];

        public ClipboardImageResult ReadImage()
        {
            var bitmap = new Bitmap(width, height);
            using (var g = Graphics.FromImage(bitmap)) g.Clear(Fill);
            return new(new BitmapPixels(bitmap));
        }

        public string? WriteImage(IImagePixels image)
        {
            var b = ((BitmapPixels)image).Bitmap;
            Written.Add(b.Clone(new Rectangle(Point.Empty, b.Size), b.PixelFormat));
            return null;
        }
    }

    /// <summary>Applicationだけの組立て。</summary>
    internal sealed class Core : IDisposable
    {
        public Core(long budget = 128L * 1024 * 1024, int width = 200, int height = 100)
        {
            Clipboard = new Clipboard(width, height);
            Store = new BitmapImageStore(budget);
            Dispatcher = new CommandDispatcher(new MemoryLog());
            Workspace.Register(Dispatcher);
            // 画像の履歴は画像表示で戻すため、画像表示から始める（起動時は一覧、L1）。
            Workspace.Model.ToggleList();
            Editing = new ImageEditingCommands(Workspace, Clipboard, Store);
            Editing.Register(Dispatcher);
        }

        public WorkspaceService Workspace { get; } = new();
        public Clipboard Clipboard { get; }
        public BitmapImageStore Store { get; }
        public CommandDispatcher Dispatcher { get; }
        public ImageEditingCommands Editing { get; }
        public int Tab => Workspace.Model.SelectedId;
        public Bitmap Current => Store.FindBitmap(Workspace.Model.Selected.Image!.Id)!;

        public CommandResult Run(string id, PixelRect? selection = null) => Dispatcher.Execute(new(id, CommandRoute.Key, null, selection));

        public void Dispose()
        {
            Editing.Dispose();
            foreach (var b in Clipboard.Written) b.Dispose();
        }
    }

    /// <summary>画面を表示せずに組み立てた本番相当の画面（注釈の描画を接続）。</summary>
    internal sealed class Shell : IDisposable
    {
        private readonly TempDir _dir = new();

        public Shell(string language = "ja")
        {
            Log = new MemoryLog();
            Store = new JsonSettingsStore(_dir.Path);
            Settings = new SettingsService(Store, Log, Store.Load());
            Text = new Localizer(Log, language);
            var theme = new ThemeManager(new FakeThemeSource(), Settings.Current.Theme);
            AppHost.ConnectSettings(Settings, Log, Text, theme, "ja-JP");
            Dispatcher = new CommandDispatcher(Log);
            Workspace.Register(Dispatcher);
            // 画像表示の試験は画像表示から始める（起動時は一覧、L1）。
            Workspace.Model.ToggleList();
            Editing = new ImageEditingCommands(Workspace, Clipboard, Images);
            Editing.Register(Dispatcher);
            Form = new MainForm(new ShellContext(Dispatcher, Workspace, Settings, Text, theme, Log, new FakeFolderLauncher(), _dir.Path, _dir.File("logs"), "test",
                Images.FindBitmap, Editing, new AnnotationPainter()));
            Form.Issue(CommandIds.Paste, CommandRoute.Key);
        }

        public MemoryLog Log { get; }
        public JsonSettingsStore Store { get; }
        public SettingsService Settings { get; }
        public Localizer Text { get; }
        public CommandDispatcher Dispatcher { get; }
        public WorkspaceService Workspace { get; } = new();
        public Clipboard Clipboard { get; } = new(200, 100);
        public BitmapImageStore Images { get; } = new();
        public ImageEditingCommands Editing { get; }
        public MainForm Form { get; }
        public ImageCanvas Canvas => Form.View.Canvas;
        public Annotation? Pending => Editing.PendingOf(Workspace.Model.SelectedId);
        public Guid? Image => Workspace.Model.Selected.Image?.Id;
        public string SettingsFile => File.ReadAllText(Store.SettingsPath);

        public void Dispose()
        {
            Form.Dispose();
            Editing.Dispose();
            Images.Dispose();
            _dir.Dispose();
        }
    }

    private static bool HasRed(Bitmap bitmap, Rectangle area)
    {
        for (var y = area.Top; y < Math.Min(area.Bottom, bitmap.Height); y++)
            for (var x = area.Left; x < Math.Min(area.Right, bitmap.Width); x++)
                if (bitmap.GetPixel(x, y) is { R: > 200, G: < 80, B: < 80 }) return true;
        return false;
    }

    [Fact]
    public void Styles_normalize_contrast_and_remember_recent_colors()
    {
        Assert.Equal(unchecked((int)0xFFFFFFFF), TextStyle.Contrast(Red));
        Assert.Equal(unchecked((int)0xFF000000), TextStyle.Contrast(unchecked((int)0xFFFFC800)));
        Assert.Equal(TextStyle.MaxSize, (TextStyle.Default with { PixelSize = 999 }).Normalized().PixelSize);
        Assert.Equal(ArrowStyle.MinWidth, (ArrowStyle.Default with { Width = 0 }).Normalized().Width);
        var defaults = AnnotationDefaults.Default;
        for (var i = 0; i < 10; i++) defaults = defaults.Remember(i);
        defaults = defaults.Remember(5);
        Assert.Equal(AnnotationDefaults.RecentLimit, defaults.RecentColors.Count);
        Assert.Equal(5 | unchecked((int)0xFF000000), defaults.RecentColors[0]);
        Assert.Equal(1, defaults.RecentColors.Count(c => c == (5 | unchecked((int)0xFF000000))));
        var arrow = new ArrowAnnotation(new(10, 10), new(20, 20), ArrowStyle.Default);
        Assert.Equal(new ImagePoint(99, 49), ((ArrowAnnotation)arrow.MoveBy(500, 500, 100, 50)).To);
    }

    [Fact]
    public void Render_composes_on_a_copy_keeping_transparency_and_crops_after()
    {
        using var store = new BitmapImageStore();
        var transparent = new Bitmap(60, 40, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        Assert.True(store.TryAdd(new BitmapPixels(transparent), new HashSet<Guid>(), out var id));
        var arrow = new ArrowAnnotation(new(5, 20), new(55, 20), ArrowStyle.Default with { Width = 6 });

        using var whole = (BitmapPixels)store.Render(id, arrow);
        using var part = (BitmapPixels)store.Render(id, arrow, new PixelRect(20, 10, 20, 20));

        Assert.Equal(Red, whole.Bitmap.GetPixel(25, 20).ToArgb());
        Assert.Equal(0, whole.Bitmap.GetPixel(25, 2).A);
        Assert.Equal(new Size(20, 20), part.Bitmap.Size);
        Assert.Equal(Red, part.Bitmap.GetPixel(5, 10).ToArgb());
        Assert.Equal(0, store.FindBitmap(id)!.GetPixel(25, 20).A);
    }

    [Fact]
    public void Pending_is_adjusted_without_history_and_copy_composes_without_baking()
    {
        using var c = new Core();
        Assert.False(c.Editing.SetPending(c.Tab, new ArrowAnnotation(new(1, 1), new(50, 50), ArrowStyle.Default)));
        c.Run(CommandIds.Paste);
        var image = c.Workspace.Model.Selected.Image;
        Assert.False(c.Editing.SetPending(c.Tab, new ArrowAnnotation(new(1, 1), new(1.5f, 1.2f), ArrowStyle.Default)));
        Assert.True(c.Editing.SetPending(c.Tab, new ArrowAnnotation(new(10, 50), new(190, 50), ArrowStyle.Default)));

        Assert.Equal(CommandResultKind.Success, c.Run(CommandIds.Copy).Kind);
        Assert.Equal(CommandResultKind.Success, c.Run(CommandIds.Copy, new PixelRect(50, 40, 40, 20)).Kind);

        Assert.Equal(Red, c.Clipboard.Written[0].GetPixel(100, 50).ToArgb());
        Assert.Equal(new Size(40, 20), c.Clipboard.Written[1].Size);
        Assert.Equal(Red, c.Clipboard.Written[1].GetPixel(20, 10).ToArgb());
        Assert.Equal(image, c.Workspace.Model.Selected.Image);
        Assert.NotNull(c.Editing.PendingOf(c.Tab));
        Assert.Equal(Color.White.ToArgb(), c.Current.GetPixel(100, 50).ToArgb());
    }

    [Fact]
    public void Bake_is_one_history_step_and_undo_or_redo_respect_the_pending_annotation()
    {
        using var c = new Core();
        c.Run(CommandIds.Paste);
        var pasted = c.Workspace.Model.Selected.Image;
        c.Editing.SetPending(c.Tab, new TextAnnotation("確認", new(20, 20), TextStyle.Default));
        Assert.Equal("annotation.pending", c.Run(CommandIds.Redo).ErrorCode);
        Assert.Equal("status.annotation.discarded", c.Run(CommandIds.Undo).MessageKey);
        Assert.Null(c.Editing.PendingOf(c.Tab));
        Assert.Equal(pasted, c.Workspace.Model.Selected.Image);

        c.Editing.SetPending(c.Tab, new TextAnnotation("確認", new(20, 20), TextStyle.Default));
        Assert.Equal(CommandResultKind.Success, c.Run(CommandIds.BakeAnnotation).Kind);
        Assert.Null(c.Editing.PendingOf(c.Tab));
        Assert.NotEqual(pasted, c.Workspace.Model.Selected.Image);
        Assert.True(HasRed(c.Current, new Rectangle(20, 20, 60, 30)));
        Assert.Equal(Color.White.ToArgb(), c.Current.GetPixel(5, 5).ToArgb());
        c.Run(CommandIds.Undo);
        Assert.Equal(pasted, c.Workspace.Model.Selected.Image);
        c.Run(CommandIds.Redo);
        Assert.NotEqual(pasted, c.Workspace.Model.Selected.Image);
    }

    [Fact]
    public void Redo_right_after_undo_restores_the_discarded_annotation_before_history()
    {
        using var c = new Core();
        c.Run(CommandIds.Paste);
        c.Editing.SetPending(c.Tab, new TextAnnotation("確認", new(20, 20), TextStyle.Default));
        c.Run(CommandIds.BakeAnnotation);
        var baked = c.Workspace.Model.Selected.Image;
        c.Run(CommandIds.Undo);
        var arrow = new ArrowAnnotation(new(10, 50), new(190, 50), ArrowStyle.Default);
        c.Editing.SetPending(c.Tab, arrow);

        c.Run(CommandIds.Undo);
        Assert.Equal("status.annotation.restored", c.Run(CommandIds.Redo).MessageKey);
        Assert.Equal(arrow, c.Editing.PendingOf(c.Tab));
        // 戻した注釈がある間は、画像の履歴のやり直しを従来どおり拒否する。
        Assert.Equal("annotation.pending", c.Run(CommandIds.Redo).ErrorCode);

        // 他の注釈の配置・Deleteの破棄・画像の変更を挟むと戻さず、画像の履歴をやり直す。
        c.Run(CommandIds.Undo);
        c.Editing.SetPending(c.Tab, null);
        c.Run(CommandIds.Redo);
        Assert.Null(c.Editing.PendingOf(c.Tab));
        Assert.Equal(baked, c.Workspace.Model.Selected.Image);

        c.Editing.SetPending(c.Tab, arrow);
        c.Run(CommandIds.Undo);
        c.Run(CommandIds.Undo);
        c.Run(CommandIds.Redo);
        Assert.Null(c.Editing.PendingOf(c.Tab));
        Assert.Equal(baked, c.Workspace.Model.Selected.Image);
    }

    [Fact]
    public void Crop_and_paste_bake_first_and_a_rejected_bake_keeps_everything()
    {
        using var c = new Core();
        c.Run(CommandIds.Paste);
        c.Editing.SetPending(c.Tab, new ArrowAnnotation(new(10, 50), new(190, 50), ArrowStyle.Default));
        Assert.Equal(CommandResultKind.Success, c.Run(CommandIds.Crop, new PixelRect(50, 30, 100, 40)).Kind);
        Assert.Null(c.Editing.PendingOf(c.Tab));
        Assert.Equal(Red, c.Current.GetPixel(50, 20).ToArgb());
        c.Run(CommandIds.Undo);
        Assert.Equal(new Size(200, 100), c.Current.Size);
        Assert.Equal(Red, c.Current.GetPixel(100, 50).ToArgb());

        c.Editing.SetPending(c.Tab, new ArrowAnnotation(new(10, 10), new(190, 10), ArrowStyle.Default));
        c.Run(CommandIds.PasteReplace);
        c.Run(CommandIds.Undo);
        Assert.Equal(Red, c.Current.GetPixel(100, 10).ToArgb());

        // 予算は現在画像と元画像の分だけ: 焼き込み（新しい画像）を足せない。
        using var tight = new Core(budget: 200 * 100 * 4 * 2);
        tight.Run(CommandIds.Paste);
        tight.Run(CommandIds.PasteReplace);
        var image = tight.Workspace.Model.Selected.Image;
        var arrow = new ArrowAnnotation(new(10, 50), new(190, 50), ArrowStyle.Default);
        tight.Editing.SetPending(tight.Tab, arrow);
        var result = tight.Run(CommandIds.Crop, new PixelRect(50, 30, 100, 40));
        Assert.Equal("image.capacity", result.ErrorCode);
        Assert.Equal("status.annotation.capacity", result.MessageKey);
        Assert.Equal(image, tight.Workspace.Model.Selected.Image);
        Assert.Equal(arrow, tight.Editing.PendingOf(tight.Tab));
    }

    [Fact]
    public void Pending_is_kept_per_tab_and_dropped_with_its_tab()
    {
        using var c = new Core();
        c.Run(CommandIds.Paste);
        var first = c.Tab;
        c.Editing.SetPending(first, new ArrowAnnotation(new(10, 10), new(90, 90), ArrowStyle.Default));
        c.Dispatcher.Execute(new(CommandIds.NewTab, CommandRoute.Tab));
        c.Run(CommandIds.Paste);
        Assert.Null(c.Editing.PendingOf(c.Tab));
        Assert.NotNull(c.Editing.PendingOf(first));
        c.Dispatcher.Execute(new(CommandIds.DeleteTab, CommandRoute.Tab, first));
        Assert.Null(c.Editing.PendingOf(first));
    }

    [Fact]
    public void Settings_store_round_trips_annotation_defaults_and_rejects_bad_values_per_item()
    {
        using var dir = new TempDir();
        var store = new JsonSettingsStore(dir.Path);
        var defaults = new AnnotationDefaults(new ArrowStyle(Blue, 7), new TextStyle("No Such Font", 64, Blue, true, unchecked((int)0xFFFFC800)), [Blue]);
        Assert.True(store.Save(AppSettings.Default with { Annotation = defaults }).Success);
        var loaded = new JsonSettingsStore(dir.Path).Load();
        Assert.Equal(SettingsLoadStatus.Ok, loaded.Status);
        Assert.Equal(defaults, loaded.Settings.Annotation);

        File.WriteAllText(store.SettingsPath, """
            {"schemaVersion":1,"annotationDefaults":{"text":{"fontFamily":"Meiryo","sizePx":999,"color":"red","background":"none"},"arrow":{"width":3},"recentColors":["#123456"]}}
            """);
        var bad = new JsonSettingsStore(dir.Path).Load();
        Assert.Equal(SettingsLoadStatus.InvalidValues, bad.Status);
        Assert.Equal(["annotationDefaults.text.sizePx", "annotationDefaults.text.color"], bad.InvalidKeys);
        var text = bad.Settings.Annotation.Text;
        Assert.Equal(("Meiryo", TextStyle.Default.PixelSize, TextStyle.Default.Argb, false), (text.FontFamily, text.PixelSize, text.Argb, text.BackgroundOn));
        Assert.Equal(3, bad.Settings.Annotation.Arrow.Width);
        Assert.Equal([0x123456 | unchecked((int)0xFF000000)], bad.Settings.Annotation.RecentColors);
    }

    [Fact]
    public void Arrow_keys_do_not_step_tabs_while_a_pending_annotation_is_selected()
    {
        Sta.Run(() =>
        {
            using var s = new Shell();
            s.Form.Issue(CommandIds.Paste, CommandRoute.Key);
            var model = s.Workspace.Model;
            Assert.Equal(1, model.IndexOf(model.SelectedId));
            s.Form.Issue(CommandIds.ToolArrow, CommandRoute.Ribbon);
            s.Canvas.DragForCheck(new(20, 50), new(180, 50));
            Assert.True(s.Canvas.PendingSelected);

            Assert.True(s.Form.HandleShortcut(Keys.Left)); // キーは使うが移さない（矢印キーでの微移動と取り違えない）
            Assert.Equal(1, model.IndexOf(model.SelectedId));
            Assert.True(s.Canvas.PendingSelected);
            Assert.True(s.Form.HandleShortcut(Keys.Escape)); // 選択を解けば移れる
            Assert.True(s.Form.HandleShortcut(Keys.Left));
            Assert.Equal(0, model.IndexOf(model.SelectedId));
            Assert.False(model.IsListMode);
        });
    }

    [Fact]
    public void Arrow_tool_draws_one_pending_arrow_that_the_bar_restyles_and_saves()
    {
        Sta.Run(() =>
        {
            using var s = new Shell();
            var pasted = s.Image;
            Assert.Equal(CommandResultKind.Success, s.Form.Issue(CommandIds.ToolArrow, CommandRoute.Ribbon).Kind);
            Assert.Equal(AnnotationTool.Arrow, s.Canvas.Tool);
            Assert.Equal(ActiveTool.Arrow, s.Form.PropertyBar.Tool);
            s.Canvas.DragForCheck(new(20, 20), new(23, 22));
            Assert.Null(s.Pending);
            Assert.Equal(AnnotationTool.Arrow, s.Canvas.Tool);

            s.Canvas.DragForCheck(new(20, 50), new(180, 50));
            Assert.IsType<ArrowAnnotation>(s.Pending);
            Assert.True(s.Canvas.PendingSelected);
            Assert.Equal(AnnotationTool.None, s.Canvas.Tool);
            Assert.Equal(ActiveTool.Arrow, s.Form.PropertyBar.Tool);
            Assert.Equal(pasted, s.Image);

            s.Form.PropertyBar.PickColorForCheck(background: false, Blue);
            s.Form.PropertyBar.NumberForCheck!.Value = 9;
            Assert.Equal((Blue, 9), (((ArrowAnnotation)s.Pending!).Style.Argb, ((ArrowAnnotation)s.Pending!).Style.Width));
            Assert.Equal((Blue, 9), (s.Settings.Current.Annotation.Arrow.Argb, s.Settings.Current.Annotation.Arrow.Width));
            Assert.Contains("#005ADC", s.SettingsFile);
            Assert.Equal(Blue, s.Settings.Current.Annotation.RecentColors[0]);
            Assert.NotEqual(s.Text.T("status.settings.changed"), s.Form.StatusText);

            Assert.True(s.Form.HandleShortcut(Keys.Enter));
            Assert.False(s.Canvas.PendingSelected);
            Assert.Equal(ActiveTool.None, s.Form.PropertyBar.Tool);
            s.Canvas.ClickForCheck(new(100, 50));
            Assert.True(s.Canvas.PendingSelected);
            Assert.Equal(new ImagePoint(20, 50), ((ArrowAnnotation)s.Pending!).From);
            s.Canvas.DragForCheck(new(180, 50), new(180, 80));
            Assert.Equal(new ImagePoint(180, 80), ((ArrowAnnotation)s.Pending!).To);
            Assert.Equal(new ImagePoint(20, 50), ((ArrowAnnotation)s.Pending!).From);

            s.Form.Issue(CommandIds.ToolArrow, CommandRoute.Ribbon);
            Assert.Null(s.Pending);
            Assert.NotEqual(pasted, s.Image);
            Assert.Equal(Blue, s.Images.FindBitmap(s.Image!.Value)!.GetPixel(100, 65).ToArgb());
            Assert.True(s.Form.HandleShortcut(Keys.Escape));
            Assert.Equal(AnnotationTool.None, s.Canvas.Tool);
        });
    }

    [Fact]
    public void Unselected_pending_keeps_its_style_and_delete_or_tab_switch_follow_the_rules()
    {
        Sta.Run(() =>
        {
            using var s = new Shell();
            s.Form.Issue(CommandIds.ToolArrow, CommandRoute.Ribbon);
            s.Canvas.DragForCheck(new(20, 50), new(180, 50));
            s.Form.HandleShortcut(Keys.Escape);
            Assert.False(s.Canvas.PendingSelected);
            s.Form.Issue(CommandIds.ToolArrow, CommandRoute.Ribbon);
            Assert.Null(s.Pending); // 次の注釈ツールで焼き込み
            s.Canvas.DragForCheck(new(20, 80), new(180, 80));
            s.Canvas.SelectPending(false);
            s.Form.PropertyBar.SetTool(ActiveTool.Arrow, s.Text);
            s.Form.PropertyBar.ClickForCheck("8");
            Assert.Equal(ArrowStyle.Default.Width, ((ArrowAnnotation)s.Pending!).Style.Width);
            Assert.Equal(8, s.Settings.Current.Annotation.Arrow.Width);

            s.Canvas.ClickForCheck(new(100, 80));
            Assert.True(s.Form.HandleShortcut(Keys.Delete));
            Assert.Null(s.Pending);

            s.Form.Issue(CommandIds.ToolArrow, CommandRoute.Ribbon);
            s.Canvas.DragForCheck(new(20, 30), new(180, 30));
            var first = s.Workspace.Model.SelectedId;
            s.Form.Issue(CommandIds.NewTab, CommandRoute.Tab);
            Assert.Null(s.Canvas.Pending);
            s.Form.Issue(CommandIds.SelectTab, CommandRoute.Tab, first);
            Assert.NotNull(s.Canvas.Pending);
            Assert.NotNull(s.Pending);
        });
    }

    [Fact]
    public void Text_tool_types_into_an_overlay_that_becomes_pending_and_copies_with_it()
    {
        Sta.Run(() =>
        {
            using var s = new Shell();
            s.Form.Issue(CommandIds.ToolText, CommandRoute.Menu);
            s.Canvas.ClickForCheck(new(30, 40));
            Assert.True(s.Canvas.IsEditingText);
            Assert.Equal(ActiveTool.Text, s.Form.PropertyBar.Tool);
            Assert.Equal(new Point(30, 40), s.Canvas.Editor!.TextOrigin);
            s.Canvas.Editor.SetText("注釈");
            Assert.False(s.Form.HandleShortcut(Keys.Control | Keys.C)); // 入力欄のコピー
            s.Form.PropertyBar.NumberForCheck!.Value = 40;
            Assert.True(s.Canvas.IsEditingText);
            Assert.Equal(40, s.Canvas.EditingStyle!.PixelSize);
            Assert.Equal(0, s.Form.PropertyBar.MarkedCountForCheck(m => m is "小" or "中" or "大"));

            s.Form.Issue(CommandIds.Copy, CommandRoute.Key);
            Assert.False(s.Canvas.IsEditingText);
            var text = Assert.IsType<TextAnnotation>(s.Pending);
            Assert.Equal(("注釈", new ImagePoint(30, 40), 40), (text.Text, text.Position, text.Style.PixelSize));
            Assert.True(HasRed(s.Clipboard.Written[^1], new Rectangle(30, 40, 90, 45)));
            Assert.False(HasRed(s.Images.FindBitmap(s.Image!.Value)!, new Rectangle(30, 40, 90, 45)));

            s.Canvas.ClickForCheck(new(150, 90));
            s.Canvas.ClickForCheck(new(40, 50), clicks: 2);
            Assert.True(s.Canvas.IsEditingText);
            Assert.Equal("注釈", s.Canvas.Editor!.InputText);
            Assert.Null(s.Pending);
            Assert.True(s.Form.HandleShortcut(Keys.Escape));
            Assert.Equal("注釈", ((TextAnnotation)s.Pending!).Text); // 取消で元に戻す

            s.Form.Issue(CommandIds.ToolText, CommandRoute.Ribbon);
            Assert.Null(s.Pending);
            s.Canvas.ClickForCheck(new(10, 10));
            s.Form.HandleShortcut(Keys.Escape);
            Assert.Null(s.Pending);
            Assert.False(s.Canvas.IsEditingText);
        });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetFocus();

    /// <summary>実際のマウスのメッセージで、文字ツールのクリック後にキーボードの入力先が入力欄になること（利用者の実機所見の再現）。</summary>
    [Fact]
    public void Text_tool_click_puts_keyboard_focus_in_the_input_box()
    {
        Sta.Run(() =>
        {
            using var s = new Shell();
            s.Form.Show();
            s.Form.Activate();
            void Click(int x, int y)
            {
                var point = (IntPtr)((y << 16) | x);
                SendMessage(s.Canvas.Handle, 0x0201, 1, point);
                SendMessage(s.Canvas.Handle, 0x0202, 0, point);
                for (var i = 0; i < 10; i++) System.Windows.Forms.Application.DoEvents();
            }

            s.Form.Issue(CommandIds.ToolText, CommandRoute.Ribbon);
            Click(30, 40);
            Assert.True(s.Canvas.IsEditingText);
            Assert.Equal(s.Canvas.Editor!.Box.Handle, GetFocus());

            // 調整中の注釈を焼き込んでから始める場合（焼き込み後の再描画が遅れて走る）。
            s.Form.HandleShortcut(Keys.Escape);
            s.Form.Issue(CommandIds.ToolArrow, CommandRoute.Ribbon);
            s.Canvas.DragForCheck(new(20, 80), new(180, 80));
            s.Form.Issue(CommandIds.ToolText, CommandRoute.Ribbon);
            for (var i = 0; i < 10; i++) System.Windows.Forms.Application.DoEvents();
            Click(60, 20);
            Assert.True(s.Canvas.IsEditingText);
            Assert.Equal(s.Canvas.Editor!.Box.Handle, GetFocus());
            s.Form.Hide();
        });
    }

    [Fact]
    public void Language_switch_keeps_typed_text_and_pending_annotation()
    {
        Sta.Run(() =>
        {
            using var s = new Shell();
            s.Form.Issue(CommandIds.ToolArrow, CommandRoute.Ribbon);
            s.Canvas.DragForCheck(new(20, 50), new(180, 50));
            var arrow = s.Pending;
            s.Form.Issue(CommandIds.ToolText, CommandRoute.Ribbon);
            s.Canvas.ClickForCheck(new(30, 40));
            s.Canvas.Editor!.SetText("入力中");
            var image = s.Image;

            s.Settings.Update(s.Settings.Current with { Language = LanguageSetting.En });

            Assert.True(s.Canvas.IsEditingText);
            Assert.Equal("入力中", s.Canvas.Editor!.InputText);
            Assert.Equal(image, s.Image);
            Assert.NotNull(arrow);
            Assert.Null(s.Pending); // 文字ツールを選んだ時点で矢印は焼き込み済み
        });
    }

    [Fact]
    public void Ime_composition_widens_the_input_box_on_one_line()
    {
        Sta.Run(() =>
        {
            using var overlay = new TextEditorOverlay(TextStyle.Default, 1f, new AnnotationPainter(), "hint", ThemePalette.Light);
            var empty = overlay.Box.Width;
            overlay.Box.SetComposition("あああああああああ");
            Assert.True(overlay.Box.Width > empty + 150);
            Assert.True(overlay.Box.Height < 60);
            Assert.Equal(string.Empty, overlay.Box.Text);
            overlay.Box.SetComposition(string.Empty);
            Assert.Equal(empty, overlay.Box.Width);
        });
    }
}
