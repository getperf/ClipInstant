using ClipInstant.Application.Commands;
using ClipInstant.Application.Settings;
using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Editing;
using ClipInstant.Infrastructure.Configuration;
using ClipInstant.Infrastructure.Imaging;
using ClipInstant.Presentation.Shell;
using static ClipInstant.Tests.AnnotationTests;

namespace ClipInstant.Tests;

/// <summary>モザイク（2026-10-19）の画素処理・履歴・直前のモザイクの調整と、画面の2つの導線を内部確認する。実機の操作感・DPIの確認ではない。</summary>
public class MosaicTests
{
    private static readonly int Black = unchecked((int)0xFF000000);
    private static readonly int White = unchecked((int)0xFFFFFFFF);

    /// <summary>現在画像の左半分（x &lt; 100）を黒にする。白黒の境界をまたぐブロックが灰色になるかで確かめる。</summary>
    private static void PaintLeftBlack(Bitmap bitmap)
    {
        using var g = Graphics.FromImage(bitmap);
        g.FillRectangle(Brushes.Black, 0, 0, 100, bitmap.Height);
    }

    [Fact]
    public void Pixelate_averages_each_block_from_the_area_origin_weighted_by_alpha()
    {
        // 3×1画素: 黒（不透明）、白（透明）、白（不透明）。ブロック2では先頭2画素が黒・半透明、端の1画素はそのまま。
        byte[] bgra = [0, 0, 0, 255, 255, 255, 255, 0, 255, 255, 255, 255];
        BitmapImageStore.Pixelate(bgra, 3, 1, 2);
        Assert.Equal(new byte[] { 0, 0, 0, 128, 0, 0, 0, 128, 255, 255, 255, 255 }, bgra);

        byte[] clear = [10, 20, 30, 0, 40, 50, 60, 0];
        BitmapImageStore.Pixelate(clear, 2, 1, 2);
        Assert.All(clear, b => Assert.Equal(0, b));
    }

    [Fact]
    public void Mosaic_changes_only_the_area_of_a_copy()
    {
        using var store = new BitmapImageStore();
        var bitmap = new Bitmap(200, 100, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap)) g.Clear(Color.White);
        PaintLeftBlack(bitmap);
        Assert.True(store.TryAdd(new BitmapPixels(bitmap), new HashSet<Guid>(), out var id));

        using var result = (BitmapPixels)store.Mosaic(id, new PixelRect(90, 10, 20, 20), 20);

        Assert.Equal(new Size(200, 100), result.Bitmap.Size);
        var gray = result.Bitmap.GetPixel(95, 15);
        Assert.InRange(gray.R, 120, 135);
        Assert.Equal(gray, result.Bitmap.GetPixel(105, 25));
        Assert.Equal(Black, result.Bitmap.GetPixel(95, 5).ToArgb());
        Assert.Equal(White, result.Bitmap.GetPixel(105, 35).ToArgb());
        Assert.Equal(Black, store.FindBitmap(id)!.GetPixel(95, 15).ToArgb());
    }

    [Fact]
    public void Mosaic_is_one_step_and_adjusting_replaces_that_step_from_the_previous_image()
    {
        using var c = new Core();
        Assert.Equal("mosaic.noImage", c.Run(CommandIds.Mosaic, new PixelRect(0, 0, 10, 10)).ErrorCode);
        c.Run(CommandIds.Paste);
        PaintLeftBlack(c.Current);
        var pasted = c.Workspace.Model.Selected.Image;
        Assert.Equal("mosaic.noSelection", c.Run(CommandIds.Mosaic).ErrorCode);
        Assert.Equal("mosaic.outOfBounds", c.Run(CommandIds.Mosaic, new PixelRect(190, 0, 20, 10)).ErrorCode);
        Assert.Equal("mosaic.notAdjustable", c.Run(CommandIds.MosaicAdjust).ErrorCode);

        var block = 4;
        c.Editing.MosaicBlock = () => block;
        Assert.Equal(CommandResultKind.Success, c.Run(CommandIds.Mosaic, new PixelRect(80, 0, 40, 40)).Kind);
        Assert.Equal(new MosaicEdit(new PixelRect(80, 0, 40, 40), 4, c.Workspace.Model.Selected.Image!.Id), c.Editing.AdjustableMosaic(c.Tab));
        Assert.Equal(Black, c.Current.GetPixel(98, 10).ToArgb());

        block = 40;
        Assert.Equal(CommandResultKind.Success, c.Run(CommandIds.MosaicAdjust).Kind);
        Assert.Equal(40, c.Editing.AdjustableMosaic(c.Tab)!.Block);
        Assert.InRange(c.Current.GetPixel(98, 10).R, 120, 135);
        Assert.Equal(Black, c.Current.GetPixel(70, 10).ToArgb());

        // 何度作り直しても1段。Undo1回でモザイク前に戻り、調整は終わる。Redoは最後の大きさの結果。
        Assert.Equal("status.history.undone", c.Run(CommandIds.Undo).MessageKey);
        Assert.Equal(pasted, c.Workspace.Model.Selected.Image);
        Assert.Null(c.Editing.AdjustableMosaic(c.Tab));
        Assert.Equal(CommandResultKind.Success, c.Run(CommandIds.Redo).Kind);
        Assert.InRange(c.Current.GetPixel(98, 10).R, 120, 135);
        Assert.Null(c.Editing.AdjustableMosaic(c.Tab));
        Assert.Equal(2, c.Store.Count);
    }

    [Fact]
    public void Mosaic_bakes_the_pending_annotation_first_and_other_edits_end_the_adjustment()
    {
        using var c = new Core();
        c.Run(CommandIds.Paste);
        c.Editing.SetPending(c.Tab, new ArrowAnnotation(new(10, 80), new(190, 80), ArrowStyle.Default));
        c.Run(CommandIds.Mosaic, new PixelRect(0, 0, 50, 50));
        Assert.Null(c.Editing.PendingOf(c.Tab));
        Assert.Equal(unchecked((int)0xFFFF0000), c.Current.GetPixel(100, 80).ToArgb());
        c.Run(CommandIds.Undo);
        c.Run(CommandIds.Undo);
        Assert.Equal(White, c.Current.GetPixel(100, 80).ToArgb());

        c.Run(CommandIds.Redo);
        c.Run(CommandIds.Redo);
        c.Run(CommandIds.Mosaic, new PixelRect(0, 0, 50, 50));
        Assert.NotNull(c.Editing.AdjustableMosaic(c.Tab));
        c.Run(CommandIds.Crop, new PixelRect(0, 0, 100, 100));
        Assert.Null(c.Editing.AdjustableMosaic(c.Tab));
        c.Run(CommandIds.Mosaic, new PixelRect(0, 0, 50, 50));
        Assert.True(c.Editing.EndMosaicAdjust());
        Assert.Null(c.Editing.AdjustableMosaic(c.Tab));
        Assert.Equal("mosaic.notAdjustable", c.Run(CommandIds.MosaicAdjust).ErrorCode);
    }

    [Fact]
    public void Adjusting_to_the_same_block_keeps_the_image_and_budget_counts_only_what_remains()
    {
        // 200×100の画像1枚＝80,000バイト。作り直しは置き換える結果を数えないため、貼り付け＋モザイクの2枚分で足りる。
        using var c = new Core(budget: 160_000);
        c.Run(CommandIds.Paste);
        var block = 4;
        c.Editing.MosaicBlock = () => block;
        c.Run(CommandIds.Mosaic, new PixelRect(0, 0, 50, 50));
        var result = c.Workspace.Model.Selected.Image;
        Assert.Equal(CommandResultKind.Success, c.Run(CommandIds.MosaicAdjust).Kind);
        Assert.Equal(result, c.Workspace.Model.Selected.Image);
        block = 8;
        Assert.Equal(CommandResultKind.Success, c.Run(CommandIds.MosaicAdjust).Kind);
        Assert.NotEqual(result, c.Workspace.Model.Selected.Image);
        Assert.Equal(2, c.Store.Count);
        Assert.Equal(160_000, c.Store.Bytes);
    }

    [Fact]
    public void Settings_store_round_trips_the_mosaic_block_and_rejects_bad_values()
    {
        using var dir = new TempDir();
        var store = new JsonSettingsStore(dir.Path);
        Assert.True(store.Save(AppSettings.Default with { Annotation = AnnotationDefaults.Default with { MosaicBlock = 40 } }).Success);
        Assert.Contains("\"blockPx\": 40", File.ReadAllText(store.SettingsPath));
        Assert.Equal(40, new JsonSettingsStore(dir.Path).Load().Settings.Annotation.MosaicBlock);

        File.WriteAllText(store.SettingsPath, """{"schemaVersion":1,"annotationDefaults":{"mosaic":{"blockPx":1}}}""");
        var bad = new JsonSettingsStore(dir.Path).Load();
        Assert.Equal(["annotationDefaults.mosaic.blockPx"], bad.InvalidKeys);
        Assert.Equal(Mosaic.DefaultBlock, bad.Settings.Annotation.MosaicBlock);
    }

    [Fact]
    public void Selection_first_mosaic_drops_the_selection_and_the_bar_resizes_it_until_esc()
    {
        Sta.Run(() =>
        {
            using var s = new Shell();
            PaintLeftBlack(s.Images.FindBitmap(s.Image!.Value)!);
            s.Canvas.DragForCheck(new(80, 0), new(119, 39));
            Assert.Equal(new PixelRect(80, 0, 40, 40), s.Form.View.Selection);

            Assert.Equal(CommandResultKind.Success, s.Form.Issue(CommandIds.Mosaic, CommandRoute.Ribbon).Kind);
            Assert.Null(s.Form.View.Selection);
            Assert.Equal(new PixelRect(80, 0, 40, 40), s.Canvas.MosaicFrame);
            Assert.Equal(ActiveTool.Mosaic, s.Form.PropertyBar.Tool);
            Assert.Equal(Mosaic.DefaultBlock, (int)s.Form.PropertyBar.NumberForCheck!.Value);
            var mosaicked = s.Image;

            s.Form.PropertyBar.NumberForCheck!.Value = 40;
            Assert.NotEqual(mosaicked, s.Image);
            Assert.InRange(s.Images.FindBitmap(s.Image!.Value)!.GetPixel(98, 10).R, 120, 135);
            Assert.Equal(40, s.Settings.Current.Annotation.MosaicBlock);
            Assert.Contains("\"blockPx\": 40", s.SettingsFile);
            Assert.Equal(new PixelRect(80, 0, 40, 40), s.Canvas.MosaicFrame);

            Assert.True(s.Form.HandleShortcut(Keys.Escape));
            Assert.Null(s.Canvas.MosaicFrame);
            Assert.Equal(ActiveTool.None, s.Form.PropertyBar.Tool);
            var fixedImage = s.Image;
            s.Form.Issue(CommandIds.Undo, CommandRoute.Key);
            Assert.Equal(Color.Black.ToArgb(), s.Images.FindBitmap(s.Image!.Value)!.GetPixel(98, 10).ToArgb());
            Assert.NotEqual(fixedImage, s.Image);
        });
    }

    [Fact]
    public void Tool_first_mosaic_applies_on_every_drag_until_esc()
    {
        Sta.Run(() =>
        {
            using var s = new Shell();
            Assert.Equal("status.mosaic.waiting", s.Form.Issue(CommandIds.Mosaic, CommandRoute.Ribbon).MessageKey);
            Assert.Equal(ActiveTool.Mosaic, s.Form.PropertyBar.Tool);
            Assert.True(s.Form.PropertyBar.ClickForCheck(s.Text.T("property.size.large")));
            Assert.Equal(32, s.Settings.Current.Annotation.MosaicBlock);
            var pasted = s.Image;

            s.Canvas.DragForCheck(new(10, 10), new(49, 49));
            var first = s.Image;
            Assert.NotEqual(pasted, first);
            Assert.Equal(new PixelRect(10, 10, 40, 40), s.Canvas.MosaicFrame);
            Assert.Equal(32, s.Editing.AdjustableMosaic(s.Workspace.Model.SelectedId)!.Block);

            s.Canvas.DragForCheck(new(100, 10), new(139, 49));
            Assert.NotEqual(first, s.Image);
            Assert.Equal(new PixelRect(100, 10, 40, 40), s.Canvas.MosaicFrame);
            Assert.Equal(ActiveTool.Mosaic, s.Form.PropertyBar.Tool);

            // Escで待機と調整をまとめて終える。ツールの選択でも終わる。
            Assert.True(s.Form.HandleShortcut(Keys.Escape));
            Assert.Null(s.Canvas.MosaicFrame);
            Assert.Equal(ActiveTool.None, s.Form.PropertyBar.Tool);
            s.Canvas.DragForCheck(new(10, 60), new(49, 89));
            Assert.NotNull(s.Form.View.Selection);
            Assert.Equal(CommandResultKind.Success, s.Form.Issue(CommandIds.Mosaic, CommandRoute.Context, fromImage: true).Kind);
            Assert.NotNull(s.Canvas.MosaicFrame);
            s.Form.Issue(CommandIds.ToolArrow, CommandRoute.Ribbon);
            Assert.Null(s.Canvas.MosaicFrame);
            Assert.Equal(ActiveTool.Arrow, s.Form.PropertyBar.Tool);
        });
    }
}
