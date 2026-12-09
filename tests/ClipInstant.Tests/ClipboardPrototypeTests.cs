using System.Drawing.Imaging;
using ClipInstant.Application.Commands;
using ClipInstant.Application.Editing;
using ClipInstant.Application.Ports;
using ClipInstant.Application.Workspace;
using ClipInstant.Domain.Editing;
using ClipInstant.Infrastructure.Configuration;
using ClipInstant.Infrastructure.Imaging;
using ClipInstant.Presentation.Localization;
using ClipInstant.Presentation.Workspace;

namespace ClipInstant.Tests;

public class ClipboardPrototypeTests
{
    private sealed class FakeClipboard : IClipboardImages
    {
        public ClipboardImageResult Next { get; set; } = new(null, "clipboard.noImage");
        public ClipboardImageResult ReadImage() => Next;
        public string? WriteError { get; set; }
        public List<Bitmap> Written { get; } = [];
        public string? WriteImage(IImagePixels image)
        {
            if (WriteError is null) { var b = ((BitmapPixels)image).Bitmap; Written.Add(b.Clone(new Rectangle(Point.Empty, b.Size), b.PixelFormat)); }
            return WriteError;
        }
    }
    private sealed class Harness : IDisposable
    {
        public readonly WorkspaceService Workspace = new();
        public readonly FakeClipboard Clipboard = new();
        public readonly BitmapImageStore Store;
        public readonly MemoryLog Log = new();
        public readonly CommandDispatcher Commands;
        private readonly ImageEditingCommands _editing;
        public Harness(long budget = 128L * 1024 * 1024)
        {
            Store = new(budget);
            Commands = new(Log);
            Workspace.Register(Commands);
            // 画像表示の試験は画像表示から始める（起動時は一覧、L1）。
            Workspace.Model.ToggleList();
            _editing = new(Workspace, Clipboard, Store);
            _editing.Register(Commands);
        }
        public CommandResult Run(string id, int? tab = null) => Commands.Execute(new(id, CommandRoute.Key, tab));
        public CommandResult Paste(Color color, int width = 8, int height = 8)
        {
            var bitmap = new Bitmap(width, height);
            using (var g = Graphics.FromImage(bitmap)) g.Clear(color);
            return Paste(bitmap);
        }
        public CommandResult Paste(Bitmap bitmap)
        {
            Clipboard.Next = new(new BitmapPixels(bitmap));
            return Run(CommandIds.PasteReplace);
        }
        public CommandResult Crop(PixelRect? selection) => Commands.Execute(new(CommandIds.Crop, CommandRoute.Ribbon, null, selection));
        public Bitmap Current => Store.FindBitmap(Workspace.Model.Selected.Image!.Id)!;
        public void Dispose() => _editing.Dispose();
    }
    [Fact]
    public void Paste_replaces_pixels_and_undo_redo_restore_empty_and_previous_dimensions()
    {
        using var h = new Harness();
        Assert.Equal(CommandResultKind.Success, h.Paste(Color.Red).Kind);
        var first = h.Workspace.Model.Selected.Image!;
        Assert.Equal(Color.Red.ToArgb(), h.Store.FindBitmap(first.Id)!.GetPixel(0, 0).ToArgb());
        h.Run(CommandIds.Undo);
        Assert.False(h.Workspace.Model.Selected.HasContent);
        h.Run(CommandIds.Redo);
        Assert.Equal(first, h.Workspace.Model.Selected.Image);
        h.Paste(Color.Blue, 12);
        Assert.Equal(12, h.Workspace.Model.Selected.Image!.Width);
        h.Run(CommandIds.Undo);
        Assert.Equal(first, h.Workspace.Model.Selected.Image);
        Assert.Equal(CommandResultKind.Success, h.Run(CommandIds.Undo).Kind);
        Assert.False(h.Workspace.Model.Selected.HasContent);
        Assert.Equal(CommandResultKind.Rejected, h.Run(CommandIds.Undo).Kind);
        h.Run(CommandIds.Redo);
        h.Run(CommandIds.Redo);
        Assert.Equal(12, h.Workspace.Model.Selected.Image!.Width);
        Assert.Equal(CommandResultKind.Rejected, h.Run(CommandIds.Redo).Kind);
    }
    [Theory]
    [InlineData("clipboard.noImage", CommandResultKind.Rejected)]
    [InlineData("clipboard.busy", CommandResultKind.Failure)]
    [InlineData("clipboard.readFailed", CommandResultKind.Failure)]
    [InlineData("image.tooLarge", CommandResultKind.Rejected)]
    public void Failed_paste_preserves_current_pixels_and_redo(string error, CommandResultKind expected)
    {
        using var h = new Harness();
        h.Paste(Color.Red);
        var first = h.Workspace.Model.Selected.Image;
        h.Paste(Color.Blue);
        var second = h.Workspace.Model.Selected.Image;
        h.Run(CommandIds.Undo);
        h.Clipboard.Next = new(null, error);
        Assert.Equal(expected, h.Run(CommandIds.Paste).Kind);
        Assert.Single(h.Workspace.Model.Tabs);
        Assert.Equal(first, h.Workspace.Model.Selected.Image);
        Assert.Equal(CommandResultKind.Success, h.Run(CommandIds.Redo).Kind);
        Assert.Equal(second, h.Workspace.Model.Selected.Image);
    }
    [Fact]
    public void Capacity_rejection_keeps_state_and_does_not_leak_image()
    {
        using var h = new Harness(8 * 8 * 4);
        h.Paste(Color.Red);
        var before = h.Workspace.Model.Selected.Image;
        Assert.Equal("image.capacity", h.Paste(Color.Blue).ErrorCode);
        Assert.Equal(before, h.Workspace.Model.Selected.Image);
        Assert.Equal(1, h.Store.Count);
        Assert.Equal(256, h.Store.Bytes);
    }
    [Fact]
    public void Tabs_have_independent_history_and_deletion_releases_pixels()
    {
        using var h = new Harness();
        h.Paste(Color.Red);
        var firstId = h.Workspace.Model.SelectedId;
        var image = h.Workspace.Model.Selected.Image;
        h.Run(CommandIds.NewTab);
        var secondId = h.Workspace.Model.SelectedId;
        h.Paste(Color.Blue);
        h.Run(CommandIds.Undo);
        Assert.Equal(image, h.Workspace.Model.Find(firstId)!.Image);
        // 閉じたタブの画素は直前の一覧操作として取っておき、次の操作で解放する（L1）。
        h.Run(CommandIds.DeleteTab, secondId);
        Assert.Equal(2, h.Store.Count);
        h.Run(CommandIds.DeleteTab, firstId);
        Assert.Equal(1, h.Store.Count);
        Assert.False(h.Workspace.Model.Selected.HasContent);
        h.Run(CommandIds.NewTab);
        Assert.Equal(0, h.Store.Count);
    }
    [Fact]
    public void New_paste_discards_redo_and_evicted_pixels()
    {
        using var h = new Harness();
        h.Paste(Color.Red);
        h.Paste(Color.Blue);
        var discarded = h.Workspace.Model.Selected.Image!.Id;
        h.Run(CommandIds.Undo);
        h.Paste(Color.Green);
        Assert.Equal(CommandResultKind.Rejected, h.Run(CommandIds.Redo).Kind);
        Assert.Null(h.Store.FindBitmap(discarded));
        Assert.Equal(2, h.Store.Count);
    }
    [Fact]
    public void Rendering_shows_real_pixels_and_language_switch_preserves_content()
    {
        Sta.Run(() =>
        {
            using var h = new Harness();
            h.Paste(Color.Red, 40);
            var before = h.Workspace.Model.Selected.Image;
            using var view = new WorkspaceView { Size = new(160, 100), ImageLookup = h.Store.FindBitmap };
            var text = new Localizer(h.Log, "ja");
            view.Render(h.Workspace.Model, text);
            view.CreateControl();
            using var output = new Bitmap(160, 100);
            view.DrawToBitmap(output, new Rectangle(0, 0, 160, 100));
            Assert.Equal(Color.Red.ToArgb(), output.GetPixel(2, 2).ToArgb());
            text.SetLanguage("en");
            view.ApplyTexts(text);
            Assert.Equal(before, h.Workspace.Model.Selected.Image);
            h.Run(CommandIds.NewTab);
            h.Run(CommandIds.ToggleList);
            view.Render(h.Workspace.Model, text);
            view.DrawToBitmap(output, new Rectangle(0, 0, 160, 100));
            Assert.Equal(1, h.Store.Count);
        });
    }
    private static Bitmap Marked(int width, int height, Point mark, Color color)
    {
        var bitmap = new Bitmap(width, height);
        using (var g = Graphics.FromImage(bitmap)) g.Clear(Color.White);
        bitmap.SetPixel(mark.X, mark.Y, color);
        return bitmap;
    }
    [Fact]
    public void Crop_replaces_with_copied_pixels_and_undo_redo_restore_original()
    {
        using var h = new Harness();
        var semi = Color.FromArgb(128, 10, 20, 30);
        h.Paste(Marked(10, 8, new Point(3, 2), semi));
        var original = h.Workspace.Model.Selected.Image!;
        var result = h.Crop(new PixelRect(2, 1, 4, 3));
        Assert.Equal(CommandResultKind.Success, result.Kind);
        Assert.Equal("status.crop.done", result.MessageKey);
        var cropped = h.Workspace.Model.Selected.Image!;
        Assert.NotEqual(original.Id, cropped.Id);
        Assert.Equal((4, 3), (cropped.Width, cropped.Height));
        Assert.Equal(semi.ToArgb(), h.Current.GetPixel(1, 1).ToArgb());
        Assert.Equal(Color.White.ToArgb(), h.Current.GetPixel(0, 0).ToArgb());
        Assert.Equal(10, h.Store.FindBitmap(original.Id)!.Width);
        var undo = h.Run(CommandIds.Undo);
        Assert.Equal(new TextRef("command.edit.crop"), Assert.Single(undo.Args!));
        Assert.Equal(original, h.Workspace.Model.Selected.Image);
        h.Run(CommandIds.Redo);
        Assert.Equal(cropped, h.Workspace.Model.Selected.Image);
        Assert.Equal(CommandResultKind.Success, h.Crop(new PixelRect(1, 1, 1, 1)).Kind);
        Assert.Equal(semi.ToArgb(), h.Current.GetPixel(0, 0).ToArgb());
    }
    [Fact]
    public void Rejected_crop_keeps_image_history_and_redo()
    {
        using var h = new Harness();
        Assert.Equal("crop.noImage", h.Crop(new PixelRect(0, 0, 1, 1)).ErrorCode);
        h.Paste(Color.Red);
        h.Paste(Color.Blue);
        h.Run(CommandIds.Undo);
        var before = h.Workspace.Model.Selected.Image;
        Assert.Equal("crop.noSelection", h.Crop(null).ErrorCode);
        Assert.Equal("crop.outOfBounds", h.Crop(new PixelRect(4, 4, 5, 2)).ErrorCode);
        Assert.Equal("crop.outOfBounds", h.Crop(new PixelRect(0, 0, 0, 3)).ErrorCode);
        Assert.Equal("crop.same", h.Crop(new PixelRect(0, 0, 8, 8)).ErrorCode);
        Assert.Equal(before, h.Workspace.Model.Selected.Image);
        Assert.Equal(CommandResultKind.Success, h.Run(CommandIds.Redo).Kind);
        Assert.Equal(2, h.Store.Count);
    }
    [Fact]
    public void History_keeps_three_steps_per_tab_and_releases_evicted_pixels()
    {
        using var h = new Harness();
        h.Paste(Color.Red, 16, 16);
        var pasted = h.Workspace.Model.Selected.Image;
        h.Crop(new PixelRect(0, 0, 12, 12));
        h.Crop(new PixelRect(0, 0, 8, 8));
        h.Crop(new PixelRect(0, 0, 4, 4));
        Assert.Equal(4, h.Store.Count);
        for (var i = 0; i < ImageEditingCommands.HistoryLimit; i++) Assert.Equal(CommandResultKind.Success, h.Run(CommandIds.Undo).Kind);
        Assert.Equal(pasted, h.Workspace.Model.Selected.Image);
        Assert.Equal(CommandResultKind.Rejected, h.Run(CommandIds.Undo).Kind);
        h.Paste(Color.Green);
        Assert.Equal(CommandResultKind.Rejected, h.Run(CommandIds.Redo).Kind);
        Assert.Equal(2, h.Store.Count);
    }
    [Fact]
    public void Budget_counts_only_images_kept_after_the_edit()
    {
        using var h = new Harness(4 * 8 * 8 * 4);
        for (var i = 0; i < 5; i++) Assert.Equal(CommandResultKind.Success, h.Paste(Color.FromArgb(255, i * 40, 0, 0)).Kind);
        Assert.Equal(4, h.Store.Count);
        Assert.Equal(4 * 8 * 8 * 4, h.Store.Bytes);
    }
    [Fact]
    public void Crop_over_budget_is_rejected_without_leaking()
    {
        using var h = new Harness(8 * 8 * 4 + 10);
        h.Paste(Color.Red);
        var before = h.Workspace.Model.Selected.Image;
        var result = h.Crop(new PixelRect(0, 0, 4, 4));
        Assert.Equal(CommandResultKind.Rejected, result.Kind);
        Assert.Equal("status.crop.capacity", result.MessageKey);
        Assert.Equal(before, h.Workspace.Model.Selected.Image);
        Assert.Equal(1, h.Store.Count);
        h.Run(CommandIds.Undo);
        Assert.False(h.Workspace.Model.Selected.HasContent);
    }
    [Fact]
    public void Canvas_drag_selects_pixels_click_clears_and_image_change_resets()
    {
        Sta.Run(() =>
        {
            using var h = new Harness();
            var bitmap = Marked(40, 30, new Point(0, 0), Color.Red);
            bitmap.SetResolution(192, 192);
            h.Paste(bitmap);
            using var view = new WorkspaceView { Size = new(200, 100), ImageLookup = h.Store.FindBitmap };
            var text = new Localizer(h.Log, "ja");
            view.Render(h.Workspace.Model, text);
            view.CreateControl();
            // 解像度情報によらず原寸の画素で描く。
            using (var output = new Bitmap(200, 100))
            {
                view.DrawToBitmap(output, new Rectangle(0, 0, 200, 100));
                Assert.Equal(Color.White.ToArgb(), output.GetPixel(39, 29).ToArgb());
                Assert.NotEqual(Color.White.ToArgb(), output.GetPixel(41, 31).ToArgb());
            }
            var changes = 0;
            view.SelectionChanged += (_, _) => changes++;
            view.Canvas.DragForCheck(new Point(12, 9), new Point(5, 20));
            Assert.Equal(new PixelRect(5, 9, 8, 12), view.Selection);
            view.Canvas.DragForCheck(new Point(30, 25), new Point(150, 90));
            Assert.Equal(new PixelRect(30, 25, 10, 5), view.Selection);
            text.SetLanguage("en");
            view.ApplyTexts(text);
            Assert.Equal(new PixelRect(30, 25, 10, 5), view.Selection);
            view.Canvas.RightClickForCheck(new Point(2, 2));
            Assert.Null(view.Selection);
            view.Canvas.DragForCheck(new Point(2, 3), new Point(9, 9));
            view.Canvas.DragForCheck(new Point(20, 20), new Point(20, 20));
            Assert.Null(view.Selection);
            Assert.True(changes >= 4);
            view.Canvas.DragForCheck(new Point(2, 3), new Point(9, 9));
            Assert.Equal(CommandResultKind.Success, h.Crop(view.Selection).Kind);
            view.Render(h.Workspace.Model, text);
            Assert.Null(view.Selection);
            Assert.Equal((8, 7), (h.Current.Width, h.Current.Height));
            h.Run(CommandIds.NewTab); // 空のタブでは選択しない
            view.Render(h.Workspace.Model, text);
            view.Canvas.DragForCheck(new Point(2, 3), new Point(9, 9));
            Assert.Null(view.Selection);
        });
    }
    [Fact]
    public void Copy_writes_whole_current_image_and_keeps_history()
    {
        using var h = new Harness();
        var semi = Color.FromArgb(128, 10, 20, 30);
        h.Paste(Marked(10, 8, new Point(3, 2), semi));
        h.Crop(new PixelRect(2, 1, 4, 3));
        var current = h.Workspace.Model.Selected.Image;
        var result = h.Run(CommandIds.Copy);
        Assert.Equal(CommandResultKind.Success, result.Kind);
        Assert.Equal("status.copy.done", result.MessageKey);
        var written = Assert.Single(h.Clipboard.Written);
        Assert.Equal(new Size(4, 3), written.Size);
        Assert.Equal(semi.ToArgb(), written.GetPixel(1, 1).ToArgb());
        Assert.Equal(current, h.Workspace.Model.Selected.Image);
        h.Run(CommandIds.Undo);
        Assert.Equal(10, h.Workspace.Model.Selected.Image!.Width);
        Assert.Equal(CommandResultKind.Success, h.Run(CommandIds.Redo).Kind);
    }
    [Fact]
    public void Copy_sequence_skips_empty_tabs_and_keeps_its_place_when_the_clipboard_is_busy()
    {
        using var h = new Harness();
        h.Paste(Color.Red, 6, 6);
        var first = h.Workspace.Model.SelectedId;
        h.Run(CommandIds.NewTab);
        var empty = h.Workspace.Model.SelectedId;
        h.Run(CommandIds.NewTab);
        h.Paste(Color.Blue, 9, 9);
        var third = h.Workspace.Model.SelectedId;
        CommandResult Sequence(params int[] ids) => h.Commands.Execute(new(CommandIds.CopySequence, CommandRoute.Key, DocumentIds: ids));

        Assert.Equal("copy.noImage", Sequence(empty).ErrorCode);
        Assert.Empty(h.Clipboard.Written);
        Assert.Equal([1, 2, 1, 6, 6], Sequence(third, empty, first).Args);
        h.Clipboard.WriteError = "clipboard.busy";
        Assert.Equal("status.copy.busy", Sequence(third, empty, first).MessageKey);
        h.Clipboard.WriteError = null;
        var last = Sequence(third, empty, first);
        Assert.Equal("status.copy.sequenceLast", last.MessageKey);
        Assert.Equal([2, 2, 3, 9, 9], last.Args);
        Assert.Equal([new Size(6, 6), new Size(9, 9)], h.Clipboard.Written.Select(b => b.Size));
        Assert.Equal(third, h.Workspace.Model.SelectedId);
    }

    [Fact]
    public void Copy_uses_selection_and_copy_all_ignores_it()
    {
        using var h = new Harness();
        var semi = Color.FromArgb(128, 10, 20, 30);
        h.Paste(Marked(10, 8, new Point(3, 2), semi));
        var image = h.Workspace.Model.Selected.Image;
        CommandResult Copy(string id, PixelRect? selection) => h.Commands.Execute(new(id, CommandRoute.Key, null, selection));

        var part = Copy(CommandIds.Copy, new PixelRect(3, 2, 2, 3));
        Assert.Equal("status.copy.selection", part.MessageKey);
        Assert.Equal(new Size(2, 3), h.Clipboard.Written[^1].Size);
        Assert.Equal(semi.ToArgb(), h.Clipboard.Written[^1].GetPixel(0, 0).ToArgb());
        Assert.Equal(1, h.Store.Count);

        Assert.Equal("status.copy.done", Copy(CommandIds.CopyAll, new PixelRect(3, 2, 2, 3)).MessageKey);
        Assert.Equal(new Size(10, 8), h.Clipboard.Written[^1].Size);
        Assert.Equal("status.copy.done", Copy(CommandIds.Copy, null).MessageKey);
        Assert.Equal("status.copy.done", Copy(CommandIds.Copy, new PixelRect(0, 0, 10, 8)).MessageKey);
        Assert.Equal("copy.outOfBounds", Copy(CommandIds.Copy, new PixelRect(8, 0, 4, 2)).ErrorCode);
        Assert.Equal(4, h.Clipboard.Written.Count);
        Assert.Equal(image, h.Workspace.Model.Selected.Image);
        Assert.Equal(CommandResultKind.Success, h.Run(CommandIds.Undo).Kind);
        Assert.Equal(CommandResultKind.Rejected, h.Run(CommandIds.Undo).Kind);
    }
    [Theory]
    [InlineData("clipboard.busy", "status.copy.busy")]
    [InlineData("clipboard.writeFailed", "status.copy.failed")]
    public void Failed_copy_reports_failure_and_keeps_state(string error, string message)
    {
        using var h = new Harness();
        h.Paste(Color.Red);
        var before = h.Workspace.Model.Selected.Image;
        h.Clipboard.WriteError = error;
        var result = h.Run(CommandIds.Copy);
        Assert.Equal(CommandResultKind.Failure, result.Kind);
        Assert.Equal(message, result.MessageKey);
        Assert.Equal(before, h.Workspace.Model.Selected.Image);
        Assert.Equal(CommandResultKind.Success, h.Run(CommandIds.Undo).Kind);
    }
    [Fact]
    public void Copy_of_empty_tab_is_rejected()
    {
        using var h = new Harness();
        Assert.Equal("copy.noImage", h.Run(CommandIds.Copy).ErrorCode);
        Assert.Empty(h.Clipboard.Written);
    }
    [Fact]
    public void Opaque_clipboard_image_composites_transparency_on_white()
    {
        using var source = new Bitmap(2, 1);
        source.SetPixel(0, 0, Color.Transparent);
        source.SetPixel(1, 0, Color.FromArgb(255, 10, 20, 30));
        using var opaque = ClipInstant.Infrastructure.Clipboard.WindowsClipboardImages.Opaque(source);
        Assert.Equal(source.Size, opaque.Size);
        Assert.Equal(Color.White.ToArgb(), opaque.GetPixel(0, 0).ToArgb());
        Assert.Equal(Color.FromArgb(255, 10, 20, 30).ToArgb(), opaque.GetPixel(1, 0).ToArgb());
    }
    [Fact]
    public void Zoom_steps_fit_and_limits()
    {
        Assert.Equal(1.5f, ZoomSteps.Next(1f, +1));
        Assert.Equal(0.75f, ZoomSteps.Next(1f, -1));
        Assert.Equal(0.75f, ZoomSteps.Next(0.63f, +1));
        Assert.Equal(0.5f, ZoomSteps.Next(0.63f, -1));
        Assert.Equal(ZoomSteps.Max, ZoomSteps.Next(ZoomSteps.Max, +1));
        Assert.Equal(ZoomSteps.Min, ZoomSteps.Next(ZoomSteps.Min, -1));
        Assert.Equal(0.5f, ZoomSteps.Fit(new Size(400, 300), new Size(200, 400)));
        Assert.Equal(1f, ZoomSteps.Fit(new Size(40, 30), new Size(200, 100)));
        Assert.Equal(ZoomSteps.Min, ZoomSteps.Fit(new Size(100000, 10), new Size(200, 100)));
        Assert.Equal(new Size(3, 2), ZoomSteps.Scaled(new Size(5, 3), 0.5f));
    }
    [Fact]
    public void Zoomed_canvas_draws_pixels_and_maps_selection_to_image_pixels()
    {
        Sta.Run(() =>
        {
            using var h = new Harness();
            h.Paste(Marked(40, 30, new Point(5, 4), Color.Red));
            using var view = new WorkspaceView { Size = new(200, 120), ImageLookup = h.Store.FindBitmap };
            var text = new Localizer(h.Log, "ja");
            view.Render(h.Workspace.Model, text);
            view.CreateControl();

            view.SetZoom(4f);
            view.Canvas.AutoScrollPosition = Point.Empty;
            Assert.Equal(4f, view.Zoom);
            using (var output = new Bitmap(200, 120))
            {
                view.DrawToBitmap(output, new Rectangle(0, 0, 200, 120));
                Assert.Equal(Color.Red.ToArgb(), output.GetPixel(20, 16).ToArgb());
                Assert.Equal(Color.Red.ToArgb(), output.GetPixel(23, 19).ToArgb());
                Assert.Equal(Color.White.ToArgb(), output.GetPixel(24, 16).ToArgb());
                Assert.Equal(Color.White.ToArgb(), output.GetPixel(19, 16).ToArgb());
            }

            view.Canvas.DragForCheck(new Point(9, 9), new Point(30, 22));
            Assert.Equal(new PixelRect(2, 2, 6, 4), view.Selection);
            // 倍率を変えても選択は画像座標のまま。
            view.SetZoom(0.5f);
            Assert.Equal(new PixelRect(2, 2, 6, 4), view.Selection);
            using (var output = new Bitmap(200, 120))
            {
                view.DrawToBitmap(output, new Rectangle(0, 0, 200, 120));
                Assert.Equal(Color.White.ToArgb(), output.GetPixel(10, 10).ToArgb());
                Assert.NotEqual(Color.White.ToArgb(), output.GetPixel(21, 16).ToArgb());
            }

            // 800%なら1画素だけを選べる（A3）。
            view.SetZoom(8f);
            view.Canvas.AutoScrollPosition = Point.Empty;
            view.Canvas.DragForCheck(new Point(41, 33), new Point(46, 38));
            Assert.Equal(new PixelRect(5, 4, 1, 1), view.Selection);
            Assert.Equal(CommandResultKind.Success, h.Crop(view.Selection).Kind);
            Assert.Equal(Color.Red.ToArgb(), h.Current.GetPixel(0, 0).ToArgb());

            // 画像が変わっても倍率は維持し、タブごとに別の倍率を持つ。
            view.Render(h.Workspace.Model, text);
            Assert.Equal(8f, view.Zoom);
            h.Run(CommandIds.NewTab);
            h.Paste(Color.Blue);
            view.Render(h.Workspace.Model, text);
            Assert.Equal(1f, view.Zoom);
            h.Run(CommandIds.SelectTab, h.Workspace.Model.Tabs[0].Id);
            view.Render(h.Workspace.Model, text);
            Assert.Equal(8f, view.Zoom);
        });
    }
    [Fact]
    public void Zoom_keeps_the_anchor_point_and_fit_shows_the_whole_image()
    {
        Sta.Run(() =>
        {
            using var h = new Harness();
            h.Paste(Color.Red, 400, 300);
            using var view = new WorkspaceView { Size = new(200, 100), ImageLookup = h.Store.FindBitmap };
            view.Render(h.Workspace.Model, new Localizer(h.Log, "ja"));
            view.CreateControl();
            var canvas = view.Canvas;
            canvas.AutoScrollPosition = new Point(100, 50);
            view.SetZoom(2f, new Point(20, 10));
            // 画像の(120, 60)がカーソル位置(20, 10)に残る。
            Assert.Equal(new Point(-220, -110), canvas.AutoScrollPosition);
            Assert.True(view.FitZoom <= 100f / 300f + 0.001f);
            view.SetZoom(view.FitZoom);
            Assert.Equal(Point.Empty, canvas.AutoScrollPosition);
            Assert.False(canvas.HorizontalScroll.Visible || canvas.VerticalScroll.Visible);
        });
    }
    [Fact]
    public void Entering_the_image_view_from_the_list_fits_overflowing_images_and_shows_small_ones_at_100_percent()
    {
        Sta.Run(() =>
        {
            using var h = new Harness();
            h.Paste(Color.Red, 400, 300);
            var large = h.Workspace.Model.SelectedId;
            h.Run(CommandIds.NewTab);
            h.Paste(Color.Blue, 40, 30);
            var small = h.Workspace.Model.SelectedId;
            var text = new Localizer(h.Log, "ja");
            using var view = new WorkspaceView { Size = new(200, 100), ImageLookup = h.Store.FindBitmap };
            view.CreateControl();
            view.Render(h.Workspace.Model, text);
            view.SetZoom(2f);

            // 一覧のボタン・タブのクリックのどちらで戻っても、変えた倍率は残らない。
            foreach (var (id, enter) in new[] { (small, CommandIds.ToggleList), (large, CommandIds.SelectTab) })
            {
                h.Run(CommandIds.SelectTab, id);
                view.Render(h.Workspace.Model, text);
                view.SetZoom(2f);
                h.Run(CommandIds.ToggleList);
                view.Render(h.Workspace.Model, text);
                h.Run(enter, enter == CommandIds.SelectTab ? id : null);
                view.Render(h.Workspace.Model, text);
                Assert.Equal(id == large ? ZoomSteps.Fit(new Size(400, 300), view.ClientSize) : 1f, view.Zoom);
                Assert.Equal(Point.Empty, view.Canvas.AutoScrollPosition);
            }

            // 画像表示の中でのタブの切替は、収まる倍率は保ち、あふれる倍率は全体表示にする（2026-11-06）。
            view.SetZoom(2f);
            h.Run(CommandIds.SelectTab, small);
            view.Render(h.Workspace.Model, text);
            view.SetZoom(2f); // 40×30の2倍は200×100に収まる
            h.Run(CommandIds.SelectTab, large);
            view.Render(h.Workspace.Model, text);
            Assert.Equal(ZoomSteps.Fit(new Size(400, 300), view.ClientSize), view.Zoom);
            h.Run(CommandIds.SelectTab, small);
            view.Render(h.Workspace.Model, text);
            Assert.Equal(2f, view.Zoom);
        });
    }
    [Fact]
    public void Up_and_down_in_the_list_move_by_one_row_to_the_nearest_tile()
    {
        Sta.Run(() =>
        {
            using var h = new Harness();
            for (var i = 0; i < 5; i++)
            {
                if (i > 0) h.Run(CommandIds.NewTab);
                h.Paste(Color.Red);
            }
            h.Run(CommandIds.ToggleList);
            var ids = h.Workspace.Model.Tabs.Select(t => t.Id).ToList();
            using var view = new WorkspaceView { Size = new(500, 600), ImageLookup = h.Store.FindBitmap };
            view.CreateControl();
            view.Render(h.Workspace.Model, new Localizer(h.Log, "ja"));
            view.PerformLayout();

            // 中の縮小画像は幅176+余白12で、500pxの幅では1行に2つ（0 1 / 2 3 / 4）。
            Assert.Equal(ids[2], view.TileNeighbor(ids[0], Keys.Down));
            Assert.Equal(ids[4], view.TileNeighbor(ids[3], Keys.Down));
            Assert.Null(view.TileNeighbor(ids[4], Keys.Down));
            Assert.Equal(ids[2], view.TileNeighbor(ids[4], Keys.Up));
            Assert.Equal(ids[1], view.TileNeighbor(ids[3], Keys.Up));
            Assert.Null(view.TileNeighbor(ids[1], Keys.Up));
            Assert.Equal(ids[2], view.TileNeighbor(ids[1], Keys.Right));
            Assert.Null(view.TileNeighbor(ids[4], Keys.Right));

            // 大きくすると1行に1つ。
            Assert.True(view.StepThumbnail(1));
            view.PerformLayout();
            Assert.Equal(ids[1], view.TileNeighbor(ids[0], Keys.Down));
        });
    }
    [Fact]
    public void Drag_slots_follow_the_tile_and_tab_centers()
    {
        Sta.Run(() =>
        {
            using var h = new Harness();
            for (var i = 0; i < 3; i++)
            {
                if (i > 0) h.Run(CommandIds.NewTab);
                h.Paste(Color.Red);
            }
            h.Run(CommandIds.ToggleList);
            var text = new Localizer(h.Log, "ja");
            using var view = new WorkspaceView { Size = new(700, 400), ImageLookup = h.Store.FindBitmap };
            view.CreateControl();
            view.Render(h.Workspace.Model, text);
            view.PerformLayout();
            var tiles = view.Controls.OfType<FlowLayoutPanel>().Single().Controls.Cast<Control>().ToList();
            Point Screen(Control c, int dx) => c.PointToScreen(new Point(c.Width / 2 + dx, c.Height / 2));

            Assert.Equal(0, view.TileSlotAt(Screen(tiles[0], -10))!.Value.Slot);
            Assert.Equal(1, view.TileSlotAt(Screen(tiles[0], 10))!.Value.Slot);
            Assert.Equal(2, view.TileSlotAt(Screen(tiles[2], -10))!.Value.Slot);
            Assert.Equal(3, view.TileSlotAt(Screen(tiles[2], 10))!.Value.Slot);
            // タイルのない右側の空きは最後のタイルの後ろ。
            Assert.Equal(3, view.TileSlotAt(tiles[2].PointToScreen(new Point(tiles[2].Width + 100, 5)))!.Value.Slot);

            using var strip = new TabStrip { Size = new(700, 40) };
            strip.CreateControl();
            strip.Render(h.Workspace.Model, text);
            strip.PerformLayout();
            var chips = strip.Controls.Cast<Control>().SelectMany(c => c.Controls.Cast<Control>()).OfType<FlowLayoutPanel>().Single().Controls.Cast<Control>().ToList();
            Assert.Equal(0, strip.SlotAt(Screen(chips[0], -5))!.Value.Slot);
            Assert.Equal(1, strip.SlotAt(Screen(chips[0], 5))!.Value.Slot);
            Assert.Equal(3, strip.SlotAt(Screen(chips[2], 5))!.Value.Slot);
            // ＋の上は最後のタブの後ろ。
            Assert.Equal(3, strip.SlotAt(Screen(chips[3], 0))!.Value.Slot);
        });
    }
    [Fact]
    public void Reduced_zoom_maps_selection_to_image_pixels_and_crop_keeps_the_original_pixels()
    {
        Sta.Run(() =>
        {
            using var h = new Harness();
            h.Paste(Marked(40, 30, new Point(6, 4), Color.Red));
            using var view = new WorkspaceView { Size = new(200, 120), ImageLookup = h.Store.FindBitmap };
            view.Render(h.Workspace.Model, new Localizer(h.Log, "ja"));
            view.CreateControl();
            view.SetZoom(0.5f);

            // 50%では画面1pxが2画素。選択は画像の画素座標で持つ。
            view.Canvas.DragForCheck(new Point(3, 2), new Point(9, 6));
            Assert.Equal(new PixelRect(6, 4, 13, 9), view.Selection);
            Assert.Equal(CommandResultKind.Success, h.Crop(view.Selection).Kind);
            Assert.Equal(new Size(13, 9), h.Current.Size);
            Assert.Equal(Color.Red.ToArgb(), h.Current.GetPixel(0, 0).ToArgb());
            Assert.Equal(Color.White.ToArgb(), h.Current.GetPixel(1, 0).ToArgb());
        });
    }
    [Fact]
    public void Canvas_selection_stops_at_the_visible_area_when_scrolled()
    {
        Sta.Run(() =>
        {
            using var h = new Harness();
            h.Paste(Color.Red, 400, 300);
            using var view = new WorkspaceView { Size = new(200, 100), ImageLookup = h.Store.FindBitmap };
            view.Render(h.Workspace.Model, new Localizer(h.Log, "ja"));
            view.CreateControl();
            var canvas = view.Canvas;
            canvas.AutoScrollPosition = new Point(100, 50);
            Assert.Equal(new Point(-100, -50), canvas.AutoScrollPosition);
            canvas.DragForCheck(new Point(10, 10), new Point(900, 900));
            var visible = canvas.ClientSize;
            Assert.Equal(new PixelRect(110, 60, visible.Width - 10, visible.Height - 10), view.Selection);
            canvas.DragForCheck(new Point(30, 30), new Point(-50, -50));
            Assert.Equal(new PixelRect(100, 50, 31, 31), view.Selection);
        });
    }
    [Fact]
    public void Migration_copies_exact_settings_keeps_legacy_and_does_not_overwrite_current()
    {
        using var dir = new TempDir();
        var legacy = Path.Combine(dir.Path, "ImageTouch");
        Directory.CreateDirectory(legacy);
        var source = Path.Combine(legacy, "settings.json");
        File.WriteAllText(source, "{\"language\":\"en\",\"unknown\":true}");
        var current = DataDirectoryMigration.Resolve(dir.Path, out var outcome);
        Assert.Equal("copied", outcome);
        Assert.Equal(File.ReadAllText(source), File.ReadAllText(Path.Combine(current, "settings.json")));
        File.WriteAllText(source, "new legacy data");
        Assert.Equal(current, DataDirectoryMigration.Resolve(dir.Path, out outcome));
        Assert.Equal("notNeeded", outcome);
        Assert.Contains("unknown", File.ReadAllText(Path.Combine(current, "settings.json")));
        Assert.Empty(Directory.GetFiles(current, "*.migration-*"));
    }
    [Fact]
    public void Migration_failure_falls_back_to_legacy_settings()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.File("ImageTouch"));
        File.WriteAllText(Path.Combine(dir.File("ImageTouch"), "settings.json"), "{}");
        File.WriteAllText(dir.File("ClipInstant"), "blocked directory");
        Assert.Equal(dir.File("ImageTouch"), DataDirectoryMigration.Resolve(dir.Path, out var outcome));
        Assert.Equal("legacyFallback", outcome);
    }

    [Fact]
    public void Clipboard_png_is_decoded_with_alpha_and_other_data_falls_back()
    {
        using var source = new Bitmap(3, 2, PixelFormat.Format32bppArgb);
        source.SetPixel(0, 0, Color.FromArgb(128, 10, 20, 30));
        using var png = new MemoryStream();
        source.Save(png, ImageFormat.Png);
        var read = ClipInstant.Infrastructure.Clipboard.WindowsClipboardImages.DecodePng(png, null);
        using var image = Assert.IsType<BitmapPixels>(read!.Image);
        Assert.Equal(Color.FromArgb(128, 10, 20, 30).ToArgb(), image.Bitmap.GetPixel(0, 0).ToArgb());
        Assert.Equal(0, image.Bitmap.GetPixel(2, 1).A);

        using var jpeg = new MemoryStream();
        source.Save(jpeg, ImageFormat.Jpeg);
        Assert.Null(ClipInstant.Infrastructure.Clipboard.WindowsClipboardImages.DecodePng(jpeg, null));
        Assert.Null(ClipInstant.Infrastructure.Clipboard.WindowsClipboardImages.DecodePng(new MemoryStream([1, 2, 3]), null));
    }
}
