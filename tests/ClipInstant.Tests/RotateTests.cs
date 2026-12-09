using ClipInstant.Application.Commands;
using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Editing;
using ClipInstant.Infrastructure.Imaging;
using ClipInstant.Presentation.Shell;
using static ClipInstant.Tests.AnnotationTests;

namespace ClipInstant.Tests;

/// <summary>左右90°の回転（2026-11-10）の画素の並べ替え・履歴・他の状態との関係を内部確認する。実機の操作感・アイコンの見え方の確認ではない。</summary>
public class RotateTests
{
    private static PixelSize SizeOf(Core c) => new(c.Workspace.Model.Selected.Image!.Width, c.Workspace.Model.Selected.Image!.Height);

    private static int[] Pixels(Bitmap b) =>
        [.. Enumerable.Range(0, b.Height).SelectMany(y => Enumerable.Range(0, b.Width).Select(x => b.GetPixel(x, y).ToArgb()))];

    [Fact]
    public void Rotate_moves_pixels_without_interpolation_and_keeps_transparency()
    {
        using var store = new BitmapImageStore();
        var bitmap = new Bitmap(3, 2, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        bitmap.SetResolution(96, 144);
        bitmap.SetPixel(0, 0, Color.Red);
        bitmap.SetPixel(2, 0, Color.FromArgb(128, 0, 0, 255));
        Assert.True(store.TryAdd(new BitmapPixels(bitmap), new HashSet<Guid>(), out var id));

        using var right = (BitmapPixels)store.Rotate(id, clockwise: true);
        using var left = (BitmapPixels)store.Rotate(id, clockwise: false);

        Assert.Equal(new Size(2, 3), right.Bitmap.Size);
        // 右（時計回り）: 左上は右上へ、右上は右下へ。
        Assert.Equal(Color.Red.ToArgb(), right.Bitmap.GetPixel(1, 0).ToArgb());
        Assert.Equal(Color.FromArgb(128, 0, 0, 255).ToArgb(), right.Bitmap.GetPixel(1, 2).ToArgb());
        Assert.Equal(0, right.Bitmap.GetPixel(0, 0).A);
        // 左（反時計回り）: 左上は左下へ、右上は左上へ。
        Assert.Equal(Color.Red.ToArgb(), left.Bitmap.GetPixel(0, 2).ToArgb());
        Assert.Equal(Color.FromArgb(128, 0, 0, 255).ToArgb(), left.Bitmap.GetPixel(0, 0).ToArgb());
        Assert.Equal((144f, 96f), (right.Bitmap.HorizontalResolution, right.Bitmap.VerticalResolution));
        Assert.Equal(new Size(3, 2), store.FindBitmap(id)!.Size);
        Assert.Equal(Color.Red.ToArgb(), store.FindBitmap(id)!.GetPixel(0, 0).ToArgb());
    }

    [Fact]
    public void Each_rotation_is_one_step_after_baking_and_four_return_the_same_pixels()
    {
        using var c = new Core();
        c.Run(CommandIds.Paste);
        var pasted = c.Workspace.Model.Selected.Image;
        c.Editing.SetPending(c.Tab, new ArrowAnnotation(new(10, 50), new(190, 50), ArrowStyle.Default));

        var result = c.Run(CommandIds.RotateRight);
        Assert.Equal("status.rotate.right", result.MessageKey);
        Assert.Equal([100, 200], result.Args!.Cast<int>());
        Assert.Null(c.Editing.PendingOf(c.Tab));
        Assert.Equal(new PixelSize(100, 200), SizeOf(c));

        // 焼き込み（1段）と回転（1段）。Undoで焼き込んだ画像、もう一度で貼り付けた画像へ戻る。
        c.Run(CommandIds.Undo);
        Assert.Equal(new PixelSize(200, 100), SizeOf(c));
        var baked = c.Workspace.Model.Selected.Image;
        Assert.NotEqual(pasted, baked);
        var before = Pixels(c.Current);
        c.Run(CommandIds.Undo);
        Assert.Equal(pasted, c.Workspace.Model.Selected.Image);
        c.Run(CommandIds.Redo);
        Assert.Equal(baked, c.Workspace.Model.Selected.Image);

        Assert.Equal("status.rotate.left", c.Run(CommandIds.RotateLeft).MessageKey);
        for (var i = 0; i < 3; i++) c.Run(CommandIds.RotateLeft);
        Assert.Equal(new PixelSize(200, 100), SizeOf(c));
        Assert.Equal(before, Pixels(c.Current));
        c.Run(CommandIds.Undo);
        Assert.Equal(new PixelSize(100, 200), SizeOf(c));
    }

    [Fact]
    public void Rotation_is_rejected_in_the_list_on_empty_tabs_and_over_budget()
    {
        using var c = new Core(budget: 100_000);
        Assert.Equal("rotate.unavailable", c.Run(CommandIds.RotateLeft).ErrorCode);
        c.Run(CommandIds.Paste);
        var pasted = c.Workspace.Model.Selected.Image;

        // 貼り付けた画像（80,000バイト）を残したまま回した画像を足すと予算を超える。
        Assert.Equal("image.capacity", c.Run(CommandIds.RotateRight).ErrorCode);
        Assert.Equal(pasted, c.Workspace.Model.Selected.Image);

        c.Workspace.Model.ToggleList();
        Assert.Equal("rotate.unavailable", c.Run(CommandIds.RotateRight).ErrorCode);
        Assert.Equal(pasted, c.Workspace.Model.Selected.Image);
    }

    [Fact]
    public void Rotation_confirms_the_resize_and_ends_the_mosaic_adjustment()
    {
        using var c = new Core();
        c.Run(CommandIds.Paste);
        c.Editing.BeginResize(c.Workspace.Model.Selected);
        c.Dispatcher.Execute(new(CommandIds.ResizeApply, CommandRoute.Settings, null, null, new PixelSize(100, 50)));

        c.Run(CommandIds.RotateLeft);
        Assert.Null(c.Editing.ResizeOf(c.Tab));
        Assert.Equal(new PixelSize(50, 100), SizeOf(c));

        c.Run(CommandIds.Mosaic, new PixelRect(0, 0, 10, 10));
        Assert.NotNull(c.Editing.AdjustableMosaic(c.Tab));
        c.Run(CommandIds.RotateRight);
        Assert.Null(c.Editing.AdjustableMosaic(c.Tab));
        Assert.Equal(new PixelSize(100, 50), SizeOf(c));
    }

    [Fact]
    public void Ribbon_rotate_opens_the_bar_and_each_button_turns_90_degrees_until_esc()
    {
        Sta.Run(() =>
        {
            using var s = new Shell();
            var bar = s.Form.PropertyBar;
            s.Canvas.DragForCheck(new(10, 10), new(50, 50));
            Assert.NotNull(s.Form.View.Selection);

            Assert.Equal("status.rotate.waiting", s.Form.Issue(CommandIds.RotateTool, CommandRoute.Ribbon).MessageKey);
            Assert.Equal(ActiveTool.Rotate, bar.Tool);
            Assert.Null(s.Form.View.Selection);
            var pasted = s.Image;

            Assert.True(bar.ClickForCheck("右に90°"));
            Assert.Equal((100, 200), (s.Workspace.Model.Selected.Image!.Width, s.Workspace.Model.Selected.Image!.Height));
            Assert.Equal(ActiveTool.Rotate, bar.Tool);
            Assert.True(bar.ClickForCheck("右に90°"));
            Assert.Equal((200, 100), (s.Workspace.Model.Selected.Image!.Width, s.Workspace.Model.Selected.Image!.Height));
            // 元に戻すでは待機を続ける。
            s.Form.Issue(CommandIds.Undo, CommandRoute.Key);
            Assert.Equal(ActiveTool.Rotate, bar.Tool);
            Assert.True(bar.ClickForCheck("左に90°"));
            Assert.Equal((200, 100), (s.Workspace.Model.Selected.Image!.Width, s.Workspace.Model.Selected.Image!.Height));
            s.Form.Issue(CommandIds.Undo, CommandRoute.Key);
            s.Form.Issue(CommandIds.Undo, CommandRoute.Key);
            Assert.Equal(pasted, s.Image);

            Assert.True(s.Form.HandleShortcut(Keys.Escape));
            Assert.Equal(ActiveTool.None, bar.Tool);
            Assert.False(bar.ClickForCheck("右に90°"));

            // もう一度押す・他のツールで終える。リサイズ中に押すとリサイズを確定する。
            s.Form.Issue(CommandIds.RotateTool, CommandRoute.Menu);
            Assert.Equal("status.rotate.ended", s.Form.Issue(CommandIds.RotateTool, CommandRoute.Ribbon).MessageKey);
            s.Form.Issue(CommandIds.RotateTool, CommandRoute.Ribbon);
            s.Form.Issue(CommandIds.ResizeTool, CommandRoute.Ribbon);
            Assert.Equal(ActiveTool.Resize, bar.Tool);
            s.Form.Issue(CommandIds.RotateTool, CommandRoute.Ribbon);
            Assert.Null(s.Editing.ResizeOf(s.Workspace.Model.SelectedId));
            Assert.Equal(ActiveTool.Rotate, bar.Tool);
            s.Form.Issue(CommandIds.ToolArrow, CommandRoute.Ribbon);
            Assert.Equal(ActiveTool.Arrow, bar.Tool);

            // 一覧では始めない。
            s.Form.Issue(CommandIds.ToggleList, CommandRoute.Key);
            Assert.Equal("rotate.unavailable", s.Form.Issue(CommandIds.RotateTool, CommandRoute.Ribbon).ErrorCode);

            var edit = CommandCatalog.Menus.Single(m => m.TextKey == "menu.edit").Items;
            Assert.Equal([CommandIds.ResizeTool, CommandIds.RotateTool], edit[^2..].OfType<string>());
            Assert.Equal("回転", s.Text.Plain("command." + CommandIds.RotateTool));
        });
    }
}
