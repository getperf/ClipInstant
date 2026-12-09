using ClipInstant.Application.Commands;
using ClipInstant.Application.Settings;
using ClipInstant.Domain.Annotations;
using ClipInstant.Infrastructure.Configuration;
using ClipInstant.Infrastructure.Imaging;
using ClipInstant.Presentation.Shell;
using ClipInstant.Presentation.Workspace;
using static ClipInstant.Tests.AnnotationTests;

namespace ClipInstant.Tests;

/// <summary>四角い枠（2026-10-22）: 矢印と同じ導線・設定バー、内側に画素へそろえた線、辺だけを掴む調整、矢印と別の既定値。実機の見え方・DPIの確認ではない。</summary>
public class BoxTests
{
    private static readonly int Red = unchecked((int)0xFFFF0000);
    private static readonly int Blue = unchecked((int)0xFF005ADC);

    [Fact]
    public void Box_is_normalized_moves_inside_the_image_and_flips_at_a_corner()
    {
        var box = BoxAnnotation.Between(50, 40, 10, 20, BoxStyle.Default);
        Assert.Equal((10, 20, 50, 40), (box.Left, box.Top, box.Right, box.Bottom));
        Assert.Equal((41, 21), (box.Width, box.Height));
        Assert.False(BoxAnnotation.Between(5, 5, 5, 30, BoxStyle.Default).IsDrawable);

        // 大きさを保って端で止まる。
        var moved = (BoxAnnotation)box.MoveBy(500, -500, 100, 60);
        Assert.Equal((59, 0, 99, 20), (moved.Left, moved.Top, moved.Right, moved.Bottom));

        // 右下の角を左上の角より左へ動かすと入れ替わる。向かいの角（左上）は動かない。
        var flipped = box.MoveCorner(2, -50, 0, 100, 60);
        Assert.Equal((0, 20, 10, 40), (flipped.Left, flipped.Top, flipped.Right, flipped.Bottom));
        Assert.Equal(new BoxStyle(Red, BoxStyle.MaxWidth), new BoxStyle(Red, 99).Normalized());
    }

    [Fact]
    public void Line_is_drawn_inside_the_range_on_whole_pixels()
    {
        using var bitmap = new Bitmap(20, 20);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.White);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            AnnotationRenderer.Draw(g, BoxAnnotation.Between(0, 0, 9, 9, new BoxStyle(Red, 2)));
        }

        foreach (var (x, y) in new[] { (0, 0), (1, 1), (9, 9), (8, 5), (5, 0), (0, 9) })
            Assert.Equal(Red, bitmap.GetPixel(x, y).ToArgb());
        // 内側と外側は塗らない。中間色（ぼかし）も出さない。
        foreach (var (x, y) in new[] { (2, 2), (7, 7), (10, 5), (5, 10), (10, 10) })
            Assert.Equal(Color.White.ToArgb(), bitmap.GetPixel(x, y).ToArgb());
        for (var x = 0; x < 20; x++)
            Assert.Contains(bitmap.GetPixel(x, 1).ToArgb(), new[] { Red, Color.White.ToArgb() });
    }

    [Fact]
    public void Settings_keep_the_box_apart_from_the_arrow_and_old_files_get_the_default()
    {
        using var dir = new TempDir();
        var store = new JsonSettingsStore(dir.Path);
        var defaults = AnnotationDefaults.Default with { Box = new BoxStyle(Blue, 9) };
        Assert.True(store.Save(AppSettings.Default with { Annotation = defaults }).Success);
        var loaded = new JsonSettingsStore(dir.Path).Load();
        Assert.Equal(SettingsLoadStatus.Ok, loaded.Status);
        Assert.Equal(new BoxStyle(Blue, 9), loaded.Settings.Annotation.Box);
        Assert.Equal(ArrowStyle.Default, loaded.Settings.Annotation.Arrow);

        File.WriteAllText(store.SettingsPath, """
            {"schemaVersion":1,"annotationDefaults":{"arrow":{"width":3}}}
            """);
        var old = new JsonSettingsStore(dir.Path).Load();
        Assert.Equal(SettingsLoadStatus.Ok, old.Status);
        Assert.Equal(BoxStyle.Default, old.Settings.Annotation.Box);

        File.WriteAllText(store.SettingsPath, """
            {"schemaVersion":1,"annotationDefaults":{"box":{"width":99,"color":"#005ADC"}}}
            """);
        var bad = new JsonSettingsStore(dir.Path).Load();
        Assert.Equal(["annotationDefaults.box.width"], bad.InvalidKeys);
        Assert.Equal(new BoxStyle(Blue, BoxStyle.Default.Width), bad.Settings.Annotation.Box);
    }

    [Fact]
    public void Box_tool_draws_once_and_the_bar_restyles_saves_and_bakes_it()
    {
        Sta.Run(() =>
        {
            using var s = new Shell();
            var pasted = s.Image;
            s.Canvas.DragForCheck(new(5, 5), new(30, 30));
            Assert.Equal(CommandResultKind.Success, s.Form.Issue(CommandIds.ToolBox, CommandRoute.Ribbon).Kind);
            Assert.Null(s.Form.View.Selection); // 矢印と同じく選択を解除する
            Assert.Equal(AnnotationTool.Box, s.Canvas.Tool);
            Assert.Equal(ActiveTool.Box, s.Form.PropertyBar.Tool);
            Assert.Equal(s.Text.T("status.tool.armed.box"), s.Form.StatusText);

            // 短いドラッグは描かず待機を続ける。
            s.Canvas.DragForCheck(new(20, 20), new(23, 22));
            Assert.Null(s.Pending);
            Assert.Equal(AnnotationTool.Box, s.Canvas.Tool);

            s.Canvas.DragForCheck(new(150, 80), new(40, 20));
            var box = Assert.IsType<BoxAnnotation>(s.Pending);
            Assert.Equal((40, 20, 150, 80), (box.Left, box.Top, box.Right, box.Bottom));
            Assert.True(s.Canvas.PendingSelected);
            Assert.Equal(AnnotationTool.None, s.Canvas.Tool);
            Assert.Equal(ActiveTool.Box, s.Form.PropertyBar.Tool);
            Assert.Equal(pasted, s.Image);

            // 設定バーは四角の既定値だけを変え、矢印の既定値は変えない。
            s.Form.PropertyBar.PickColorForCheck(background: false, Blue);
            s.Form.PropertyBar.NumberForCheck!.Value = 6;
            Assert.Equal(new BoxStyle(Blue, 6), ((BoxAnnotation)s.Pending!).Style);
            Assert.Equal(new BoxStyle(Blue, 6), s.Settings.Current.Annotation.Box);
            Assert.Equal(ArrowStyle.Default, s.Settings.Current.Annotation.Arrow);
            Assert.Contains("\"box\"", s.SettingsFile);

            // 選択中は右下の角で大きさを変える。
            s.Canvas.DragForCheck(new(151, 81), new(171, 91));
            box = (BoxAnnotation)s.Pending!;
            Assert.Equal((40, 20, 170, 90), (box.Left, box.Top, box.Right, box.Bottom));

            // 内側の押下は掴まず、通常の範囲選択になる（選択解除のあと）。
            s.Canvas.DragForCheck(new(80, 40), new(120, 60));
            Assert.False(s.Canvas.PendingSelected);
            Assert.NotNull(s.Form.View.Selection);
            Assert.Equal((40, 20), (((BoxAnnotation)s.Pending!).Left, ((BoxAnnotation)s.Pending!).Top));

            // 辺を掴むと大きさを保って動く。
            s.Canvas.DragForCheck(new(42, 50), new(52, 55));
            box = (BoxAnnotation)s.Pending!;
            Assert.Equal((50, 25, 180, 95), (box.Left, box.Top, box.Right, box.Bottom));
            Assert.True(s.Canvas.PendingSelected);
            Assert.Equal(s.Text.T("status.annotation.box"), s.Form.StatusText);

            // 次のツールで焼き込む。線は内側。
            s.Form.Issue(CommandIds.ToolArrow, CommandRoute.Ribbon);
            Assert.Null(s.Pending);
            var baked = s.Images.FindBitmap(s.Image!.Value)!;
            Assert.Equal(Blue, baked.GetPixel(50, 60).ToArgb());
            Assert.Equal(Blue, baked.GetPixel(55, 60).ToArgb());
            Assert.NotEqual(Blue, baked.GetPixel(56, 60).ToArgb());
            Assert.NotEqual(Blue, baked.GetPixel(49, 60).ToArgb());
            Assert.True(s.Form.HandleShortcut(Keys.Escape));
            Assert.Equal(AnnotationTool.None, s.Canvas.Tool);
        });
    }

    [Fact]
    public void Entries_are_the_ribbon_after_the_arrow_and_the_edit_menu()
    {
        Sta.Run(() =>
        {
            using var s = new Shell();
            var ribbon = CommandCatalog.Ribbon.ToList();
            Assert.Equal(ribbon.IndexOf(CommandIds.ToolArrow) + 1, ribbon.IndexOf(CommandIds.ToolBox));
            Assert.Contains(CommandCatalog.Menus, m => m.TextKey == "menu.edit" && m.Items.Contains(CommandIds.ToolBox));
            Assert.Contains(s.Form.Ribbon.Items.OfType<ToolStripItem>(), i => i.Text == "四角");
            s.Form.Issue(CommandIds.ToolBox, CommandRoute.Menu);
            s.Form.Issue(CommandIds.ToolBox, CommandRoute.Menu); // もう一度選ぶと取消
            Assert.Equal(AnnotationTool.None, s.Canvas.Tool);
        });
    }
}
