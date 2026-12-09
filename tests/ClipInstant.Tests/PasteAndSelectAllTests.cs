using ClipInstant.Application.Commands;
using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Editing;
using ClipInstant.Presentation.Shell;
using static ClipInstant.Tests.AnnotationTests;

namespace ClipInstant.Tests;

/// <summary>
/// 2026-10-25のUI見直し: 貼り付けは空タブ以外なら新しいタブへ、置き換えて貼り付けを残す、Ctrl+Aのすべて選択、
/// 全体コピーの枠、リボンのまとまり。隠し窓の内部確認で、実機の見え方の確認ではない。
/// </summary>
public class PasteAndSelectAllTests
{
    [Fact]
    public void Paste_goes_to_a_new_tab_unless_the_selected_tab_is_empty()
    {
        using var c = new Core();
        Assert.Equal("status.paste.done", c.Run(CommandIds.Paste).MessageKey);
        var first = c.Tab;
        var image = c.Workspace.Model.Selected.Image;
        var arrow = new ArrowAnnotation(new(10, 10), new(90, 90), ArrowStyle.Default);
        c.Editing.SetPending(first, arrow);

        var result = c.Run(CommandIds.Paste);
        Assert.Equal("status.paste.newTab", result.MessageKey);
        Assert.Equal(2, c.Workspace.Model.Tabs.Count);
        Assert.NotEqual(first, c.Tab);
        Assert.Equal(1, c.Workspace.Model.IndexOf(c.Tab));
        // 元のタブは画像も一時注釈も変えない（焼き込まない）。
        Assert.Equal(image, c.Workspace.Model.Find(first)!.Image);
        Assert.Equal(arrow, c.Editing.PendingOf(first));

        // 直後のUndoは追加したタブを取り除いて元のタブを選び、Redoで同じ位置へ戻す（L1）。
        var added = c.Tab;
        var addedImage = c.Workspace.Model.Selected.Image;
        Assert.Equal("status.list.addUndone", c.Run(CommandIds.Undo).MessageKey);
        Assert.Single(c.Workspace.Model.Tabs);
        Assert.Equal(first, c.Tab);
        Assert.Equal(arrow, c.Editing.PendingOf(first));
        Assert.Equal("status.list.addRedone", c.Run(CommandIds.Redo).MessageKey);
        Assert.Equal(added, c.Tab);
        Assert.Equal(1, c.Workspace.Model.IndexOf(added));
        Assert.Equal(addedImage, c.Workspace.Model.Selected.Image);
        // 選択の変更では直前の一覧操作を解除しない（2026-10-30の実機の報告）。
        c.Dispatcher.Execute(new(CommandIds.SelectTab, CommandRoute.Tab, first));
        c.Dispatcher.Execute(new(CommandIds.SelectTab, CommandRoute.Tab, added));
        Assert.Equal("status.list.addUndone", c.Run(CommandIds.Undo).MessageKey);
        c.Run(CommandIds.Redo);
        // 一時注釈が変わると解除する。新しいタブの追加は画像の履歴に積まないので、その後のUndoは空のタブを残さない。
        c.Editing.SetPending(first, new ArrowAnnotation(new(20, 20), new(80, 80), ArrowStyle.Default));
        Assert.Equal(CommandResultKind.Rejected, c.Dispatcher.Execute(new(CommandIds.Undo, CommandRoute.Key, added)).Kind);
        Assert.Equal(2, c.Workspace.Model.Tabs.Count);
    }

    [Fact]
    public void Paste_keeps_the_view_mode()
    {
        using var c = new Core();
        Assert.False(c.Workspace.Model.IsListMode);
        c.Run(CommandIds.Paste);
        c.Run(CommandIds.Paste);
        Assert.False(c.Workspace.Model.IsListMode);
        Assert.Equal(2, c.Workspace.Model.Tabs.Count);

        c.Run(CommandIds.ToggleList);
        c.Run(CommandIds.Paste);
        Assert.True(c.Workspace.Model.IsListMode);
        Assert.Equal(3, c.Workspace.Model.Tabs.Count);
    }

    [Fact]
    public void Paste_replace_keeps_the_tab_count_and_replaces_the_image()
    {
        using var c = new Core();
        c.Run(CommandIds.Paste);
        var image = c.Workspace.Model.Selected.Image;
        Assert.Equal("status.paste.done", c.Run(CommandIds.PasteReplace).MessageKey);
        Assert.Single(c.Workspace.Model.Tabs);
        Assert.NotEqual(image, c.Workspace.Model.Selected.Image);
        c.Run(CommandIds.Undo);
        Assert.Equal(image, c.Workspace.Model.Selected.Image);
    }

    [Fact]
    public void Over_budget_paste_closes_the_new_tab_and_keeps_selection_and_list()
    {
        using var c = new Core(budget: 200 * 100 * 4 * 2);
        c.Run(CommandIds.Paste);
        var first = c.Tab;
        c.Run(CommandIds.Paste);
        c.Dispatcher.Execute(new(CommandIds.SelectTab, CommandRoute.Tab, first));
        c.Dispatcher.Execute(new(CommandIds.ToggleList, CommandRoute.Tab));

        var result = c.Run(CommandIds.Paste);
        Assert.Equal("image.capacity", result.ErrorCode);
        Assert.Equal(2, c.Workspace.Model.Tabs.Count);
        Assert.Equal(first, c.Tab);
        Assert.True(c.Workspace.Model.IsListMode);
        Assert.Equal(2, c.Store.Count);
    }

    [Fact]
    public void Ctrl_a_selects_the_whole_image_and_whole_copy_flashes_a_frame()
    {
        Sta.Run(() =>
        {
            using var s = new Shell();
            Assert.True(s.Form.HandleShortcut(Keys.Control | Keys.A));
            Assert.Equal(new PixelRect(0, 0, 200, 100), s.Form.View.Selection);
            // 全体と同じ選択の切り抜きは拒否し、コピーは全体として扱う。
            Assert.Equal(CommandResultKind.Rejected, s.Form.Issue(CommandIds.Crop, CommandRoute.Menu).Kind);
            Assert.False(s.Canvas.FlashingForCheck);
            Assert.Equal("status.copy.done", s.Form.Issue(CommandIds.Copy, CommandRoute.Key).MessageKey);
            Assert.True(s.Canvas.FlashingForCheck);

            s.Form.Issue(CommandIds.NewTab, CommandRoute.Menu);
            Assert.Equal(CommandResultKind.Rejected, s.Form.Issue(CommandIds.SelectAll, CommandRoute.Key).Kind);
            Assert.Null(s.Form.View.Selection);
        });
    }

    [Fact]
    public void Ribbon_groups_copy_and_crop_tools_with_mosaic_and_resize_last()
    {
        Assert.Equal(
        [
            CommandIds.Paste, CommandIds.Copy, CommandIds.CopyAll, CommandIds.Crop, null,
            CommandIds.ZoomFit, CommandIds.ZoomOut, CommandIds.ZoomIn, null,
            CommandIds.Undo, CommandIds.Redo, null,
            CommandIds.Mosaic, CommandIds.ToolText, CommandIds.ToolArrow, CommandIds.ToolBox, null,
            CommandIds.ResizeTool, CommandIds.RotateTool,
        ], CommandCatalog.Ribbon);
        Assert.Equal(CommandIds.SelectAll, CommandCatalog.Shortcuts[Keys.Control | Keys.A]);
        Assert.Contains(CommandCatalog.Menus, m => m.TextKey == "menu.edit" && m.Items.Contains(CommandIds.PasteReplace) && m.Items.Contains(CommandIds.SelectAll));
    }
}
