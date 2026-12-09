using ClipInstant.Application.Commands;
using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Editing;
using ClipInstant.Infrastructure.Imaging;
using ClipInstant.Presentation.Shell;
using static ClipInstant.Tests.AnnotationTests;

namespace ClipInstant.Tests;

/// <summary>リサイズ（2026-10-19）の寸法の規則・描き直し・基準からの作り直しと、設定バーの倍率・px指定を内部確認する。実機の操作感・DPIの確認ではない。</summary>
public class ResizeTests
{
    private static CommandResult Apply(Core c, int width, int height) =>
        c.Dispatcher.Execute(new(CommandIds.ResizeApply, CommandRoute.Settings, null, null, new PixelSize(width, height)));

    private static PixelSize SizeOf(Core c) => new(c.Workspace.Model.Selected.Image!.Width, c.Workspace.Model.Selected.Image!.Height);

    [Fact]
    public void Sizes_follow_the_basis_with_rounding_lock_and_limits()
    {
        var basis = new PixelSize(1600, 900);
        Assert.Equal(new PixelSize(800, 450), Resize.ByPercent(basis, 50));
        Assert.Equal(new PixelSize(160, 90), Resize.ByPercent(basis, 1));
        Assert.Equal(new PixelSize(1000, 563), Resize.ByWidth(basis, basis, 1000, locked: true));
        Assert.Equal(new PixelSize(1000, 900), Resize.ByWidth(basis, basis, 1000, locked: false));
        Assert.Equal(new PixelSize(3200, 1800), Resize.ByWidth(basis, basis, 99999, locked: true));
        Assert.Equal(new PixelSize(2, 1), Resize.ByHeight(basis, basis, 0, locked: true));
        Assert.True(Resize.IsUniform(basis, new PixelSize(1000, 563)));
        Assert.False(Resize.IsUniform(basis, new PixelSize(1000, 900)));
        Assert.Equal(63, Resize.PercentOf(basis, new PixelSize(1000, 563)));
        Assert.Equal(75, Resize.Step(67, +1));
        Assert.Equal(50, Resize.Step(63, -1));
        Assert.Equal(Resize.MaxPercent, Resize.Step(200, +1));
        Assert.Equal(Resize.MinPercent, Resize.Step(10, -1));
    }

    [Fact]
    public void Resize_redraws_a_copy_without_darkening_semi_transparent_edges()
    {
        using var store = new BitmapImageStore();
        var bitmap = new Bitmap(40, 20, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap)) g.FillRectangle(Brushes.Red, 0, 0, 20, 20);
        Assert.True(store.TryAdd(new BitmapPixels(bitmap), new HashSet<Guid>(), out var id));

        using var half = (BitmapPixels)store.Resize(id, new PixelSize(20, 10));

        Assert.Equal(new Size(20, 10), half.Bitmap.Size);
        Assert.Equal(Color.Red.ToArgb(), half.Bitmap.GetPixel(2, 5).ToArgb());
        Assert.Equal(0, half.Bitmap.GetPixel(18, 5).A);
        var edge = Enumerable.Range(0, 20).Select(x => half.Bitmap.GetPixel(x, 5)).Where(p => p.A is > 0 and < 255).ToList();
        Assert.All(edge, p => Assert.True(p.R > 200 && p.G < 60, p.ToString()));
        Assert.Equal(new Size(40, 20), store.FindBitmap(id)!.Size);
    }

    [Fact]
    public void Resize_is_one_step_rebuilt_from_the_basis_and_removed_at_the_original_size()
    {
        using var c = new Core();
        c.Run(CommandIds.Paste);
        var pasted = c.Workspace.Model.Selected.Image;
        Assert.Equal("resize.notActive", Apply(c, 100, 50).ErrorCode);
        c.Editing.SetPending(c.Tab, new ArrowAnnotation(new(10, 50), new(190, 50), ArrowStyle.Default));

        Assert.Equal(CommandResultKind.Success, c.Editing.BeginResize(c.Workspace.Model.Selected).Kind);
        Assert.Null(c.Editing.PendingOf(c.Tab));
        var basis = c.Workspace.Model.Selected.Image;
        Assert.NotEqual(pasted, basis);

        Assert.Equal(CommandResultKind.Success, Apply(c, 100, 50).Kind);
        Assert.Equal(new PixelSize(100, 50), SizeOf(c));
        Assert.Equal(CommandResultKind.Success, Apply(c, 400, 200).Kind);
        Assert.Equal(new PixelSize(400, 200), SizeOf(c));
        Assert.Equal(new PixelSize(400, 200), c.Editing.ResizeOf(c.Tab)!.Size);
        Assert.Equal("resize.outOfRange", Apply(c, 401, 200).ErrorCode);
        Assert.Equal(new PixelSize(400, 200), SizeOf(c));

        // 元の寸法に戻すと段を取り除く。Undoは焼き込み前（貼り付けた画像）へ戻る。
        Assert.Equal("status.resize.reset", Apply(c, 200, 100).MessageKey);
        Assert.Equal(basis, c.Workspace.Model.Selected.Image);
        Assert.Equal(CommandResultKind.Success, Apply(c, 150, 30).Kind);
        Assert.True(c.Editing.EndResize());
        Assert.Equal("resize.notActive", Apply(c, 100, 50).ErrorCode);
        c.Run(CommandIds.Undo);
        Assert.Equal(basis, c.Workspace.Model.Selected.Image);
        c.Run(CommandIds.Undo);
        Assert.Equal(pasted, c.Workspace.Model.Selected.Image);
    }

    [Fact]
    public void Other_edits_and_undo_end_the_resize()
    {
        using var c = new Core();
        c.Run(CommandIds.Paste);
        c.Editing.BeginResize(c.Workspace.Model.Selected);
        Apply(c, 100, 50);
        c.Run(CommandIds.Undo);
        Assert.Null(c.Editing.ResizeOf(c.Tab));
        Assert.Equal(new PixelSize(200, 100), SizeOf(c));

        c.Editing.BeginResize(c.Workspace.Model.Selected);
        Apply(c, 100, 50);
        c.Run(CommandIds.Mosaic, new PixelRect(0, 0, 10, 10));
        Assert.Null(c.Editing.ResizeOf(c.Tab));
    }

    [Fact]
    public void Bar_scales_by_percent_and_by_width_or_height_until_esc()
    {
        Sta.Run(() =>
        {
            using var s = new Shell();
            var pasted = s.Image;
            s.Canvas.DragForCheck(new(10, 10), new(50, 50));
            Assert.Equal(CommandResultKind.Success, s.Form.Issue(CommandIds.ResizeTool, CommandRoute.Ribbon).Kind);
            Assert.Null(s.Form.View.Selection);
            Assert.Equal(ActiveTool.Resize, s.Form.PropertyBar.Tool);
            var bar = s.Form.PropertyBar;
            Assert.Equal(100, (int)bar.ResizePercentForCheck!.Value);
            Assert.Equal(400, (int)bar.ResizeWidthForCheck!.Maximum);

            Assert.True(bar.ClickForCheck("50%"));
            Assert.Equal((100, 50), (s.Workspace.Model.Selected.Image!.Width, s.Workspace.Model.Selected.Image!.Height));
            Assert.Equal(100, (int)bar.ResizeWidthForCheck!.Value);
            Assert.True(bar.ClickForCheck("＋"));
            Assert.Equal(67, (int)bar.ResizePercentForCheck!.Value);
            Assert.Equal(134, s.Workspace.Model.Selected.Image!.Width);

            bar.ResizeWidthForCheck!.Value = 150;
            Assert.Equal((150, 75), (s.Workspace.Model.Selected.Image!.Width, s.Workspace.Model.Selected.Image!.Height));
            Assert.Equal(75, (int)bar.ResizePercentForCheck!.Value);
            Assert.True(bar.ClickForCheck(s.Text.T("property.resize.lock")));
            bar.ResizeHeightForCheck!.Value = 30;
            Assert.Equal((150, 30), (s.Workspace.Model.Selected.Image!.Width, s.Workspace.Model.Selected.Image!.Height));

            Assert.True(s.Form.HandleShortcut(Keys.Escape));
            Assert.Equal(ActiveTool.None, bar.Tool);
            Assert.Null(s.Editing.ResizeOf(s.Workspace.Model.SelectedId));
            s.Form.Issue(CommandIds.Undo, CommandRoute.Key);
            Assert.Equal(pasted, s.Image);

            // 再開すると縦横比の固定はオンに戻る。ツールの選択で確定する。
            s.Form.Issue(CommandIds.ResizeTool, CommandRoute.Ribbon);
            bar.ResizeWidthForCheck!.Value = 100;
            Assert.Equal(50, s.Workspace.Model.Selected.Image!.Height);
            s.Form.Issue(CommandIds.ToolArrow, CommandRoute.Ribbon);
            Assert.Null(s.Editing.ResizeOf(s.Workspace.Model.SelectedId));
            Assert.Equal(ActiveTool.Arrow, bar.Tool);
        });
    }
}
