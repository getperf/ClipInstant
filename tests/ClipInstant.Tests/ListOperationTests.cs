using ClipInstant.Application.Commands;
using ClipInstant.Application.Settings;
using ClipInstant.Domain.Annotations;
using ClipInstant.Infrastructure.Configuration;
using ClipInstant.Presentation.Localization;
using ClipInstant.Presentation.Workspace;
using static ClipInstant.Tests.AnnotationTests;

namespace ClipInstant.Tests;

/// <summary>
/// 一覧を主画面にするL1の段階4・5: 直前の追加・閉じるをCtrl+Z・Ctrl+Yで1回戻す、縮小画像の大きさの保存と縮小画像の保持。
/// 隠し窓とApplicationの内部確認で、実機の見え方の確認ではない。
/// </summary>
public class ListOperationTests
{
    private static CommandResult Close(Core c, int id) => c.Dispatcher.Execute(new(CommandIds.DeleteTab, CommandRoute.Key, id));

    [Fact]
    public void Undo_right_after_closing_restores_the_tab_in_place_with_history_and_pending_and_redo_closes_it_again()
    {
        using var c = new Core();
        c.Run(CommandIds.Paste);
        var first = c.Tab;
        c.Clipboard.Fill = Color.Blue;
        c.Run(CommandIds.Paste);
        var second = c.Tab;
        c.Run(CommandIds.PasteReplace);
        var image = c.Workspace.Model.Selected.Image;
        var arrow = new ArrowAnnotation(new(10, 10), new(90, 90), ArrowStyle.Default);
        c.Editing.SetPending(second, arrow);
        c.Clipboard.Fill = Color.Green;
        c.Run(CommandIds.Paste);
        var third = c.Tab;

        Close(c, second);
        Assert.Equal([first, third], c.Workspace.Model.Tabs.Select(t => t.Id));
        Assert.Equal(third, c.Tab);

        // 選ばれた隣のタブの履歴ではなく、閉じたタブを戻す。
        Assert.Equal("status.list.closeUndone", c.Run(CommandIds.Undo).MessageKey);
        Assert.Equal([first, second, third], c.Workspace.Model.Tabs.Select(t => t.Id));
        Assert.Equal(second, c.Tab);
        Assert.Equal(image, c.Workspace.Model.Selected.Image);
        Assert.Equal(arrow, c.Editing.PendingOf(second));
        Assert.True(c.Workspace.Model.IsListMode);

        Assert.Equal("status.list.closeRedone", c.Run(CommandIds.Redo).MessageKey);
        Assert.Equal([first, third], c.Workspace.Model.Tabs.Select(t => t.Id));
        Assert.Equal("status.list.closeUndone", c.Run(CommandIds.Undo).MessageKey);

        // 一覧では一覧の操作だけを戻す。戻したタブの画像の履歴（置き換えて貼り付けの1段）と一時注釈は画像表示で戻す。
        Assert.Equal("status.list.nothingToUndo", c.Run(CommandIds.Undo).MessageKey);
        c.Dispatcher.Execute(new(CommandIds.ShowImage, CommandRoute.List, second));
        Assert.Equal("status.annotation.discarded", c.Run(CommandIds.Undo).MessageKey);
        Assert.Equal("status.history.undone", c.Run(CommandIds.Undo).MessageKey);
        Assert.NotEqual(image, c.Workspace.Model.Selected.Image);
    }

    [Fact]
    public void Undo_right_after_moving_puts_the_tab_back_without_touching_its_image_history()
    {
        // 2026-10-30の実機の報告: 開いた画像を移した直後のCtrl+Zで、移した画像の「開く」が戻り空になった。
        using var c = new Core();
        c.Run(CommandIds.Paste);
        var first = c.Tab;
        c.Run(CommandIds.Paste);
        var second = c.Tab;
        c.Run(CommandIds.PasteReplace); // 画像の履歴を持たせる（開くの代わり）
        c.Run(CommandIds.Paste);
        var third = c.Tab;
        var image = c.Workspace.Model.Find(second)!.Image;

        c.Dispatcher.Execute(new(CommandIds.MoveTab, CommandRoute.List, second, Index: 2));
        Assert.Equal([first, third, second], c.Workspace.Model.Tabs.Select(t => t.Id));
        Assert.Equal(second, c.Tab);

        Assert.Equal("status.list.moveUndone", c.Run(CommandIds.Undo).MessageKey);
        Assert.Equal([first, second, third], c.Workspace.Model.Tabs.Select(t => t.Id));
        Assert.Equal(third, c.Tab);
        Assert.Equal(image, c.Workspace.Model.Find(second)!.Image);

        Assert.Equal("status.tab.moved", c.Run(CommandIds.Redo).MessageKey);
        Assert.Equal([first, third, second], c.Workspace.Model.Tabs.Select(t => t.Id));
        Assert.Equal(second, c.Tab);
        Assert.Equal(image, c.Workspace.Model.Find(second)!.Image);
        // 同日の2回目の報告: 移した後にカーソルを動かしてからCtrl+Zを押しても、並べ替えを戻し画像を空にしない。
        c.Dispatcher.Execute(new(CommandIds.SelectInList, CommandRoute.List, first));
        Assert.Equal("status.list.moveUndone", c.Run(CommandIds.Undo).MessageKey);
        Assert.Equal([first, second, third], c.Workspace.Model.Tabs.Select(t => t.Id));
        Assert.All(c.Workspace.Model.Tabs, t => Assert.True(t.HasContent));
    }

    [Fact]
    public void Closing_the_last_tab_and_undoing_leaves_no_extra_empty_tab()
    {
        using var c = new Core();
        c.Run(CommandIds.Paste);
        var only = c.Tab;
        var image = c.Workspace.Model.Selected.Image;

        Close(c, only);
        Assert.Single(c.Workspace.Model.Tabs);
        Assert.False(c.Workspace.Model.Selected.HasContent);

        c.Run(CommandIds.Undo);
        Assert.Equal([only], c.Workspace.Model.Tabs.Select(t => t.Id));
        Assert.Equal(image, c.Workspace.Model.Selected.Image);

        c.Run(CommandIds.Redo);
        Assert.Single(c.Workspace.Model.Tabs);
        Assert.NotEqual(only, c.Tab);
        c.Run(CommandIds.Undo);
        Assert.Equal([only], c.Workspace.Model.Tabs.Select(t => t.Id));
    }

    [Fact]
    public void Copy_list_toggle_and_cursor_moves_keep_the_last_operation_but_reorder_annotation_and_edits_end_it()
    {
        using var c = new Core();
        c.Run(CommandIds.Paste);
        var first = c.Tab;
        c.Run(CommandIds.Paste);
        var second = c.Tab;
        c.Run(CommandIds.Paste);
        var third = c.Tab;

        // コピー・一覧の切替・カーソルの移動（選択の変更）では解除しない（2026-10-30の実機の報告）。
        Close(c, third);
        c.Run(CommandIds.Copy);
        c.Run(CommandIds.ToggleList);
        c.Run(CommandIds.ToggleList);
        c.Dispatcher.Execute(new(CommandIds.SelectInList, CommandRoute.List, first));
        c.Dispatcher.Execute(new(CommandIds.SelectInList, CommandRoute.List, second));
        Assert.Equal("status.list.closeUndone", c.Run(CommandIds.Undo).MessageKey);
        Assert.Equal([first, second, third], c.Workspace.Model.Tabs.Select(t => t.Id));
        // 一覧では画像の履歴に効かない。
        Assert.Equal("status.list.nothingToUndo", c.Run(CommandIds.Undo).MessageKey);

        // 並べ替えは前の操作に代わって直前の一覧操作になる。
        c.Dispatcher.Execute(new(CommandIds.MoveTab, CommandRoute.List, third, Index: 0));
        Assert.Equal("status.list.moveUndone", c.Run(CommandIds.Undo).MessageKey);

        // 一時注釈を置くと解除する。
        c.Run(CommandIds.Paste);
        var added = c.Tab;
        c.Editing.SetPending(added, new ArrowAnnotation(new(10, 10), new(90, 90), ArrowStyle.Default));
        Assert.Equal("status.list.nothingToUndo", c.Run(CommandIds.Undo).MessageKey);
        Assert.Equal(4, c.Workspace.Model.Tabs.Count);

        // 画像の編集で解除する。
        Close(c, added);
        c.Run(CommandIds.PasteReplace);
        Assert.Equal("status.list.nothingToUndo", c.Run(CommandIds.Undo).MessageKey);
        Assert.Equal(3, c.Workspace.Model.Tabs.Count);
    }

    [Fact]
    public void Closing_an_empty_tab_is_not_recorded()
    {
        using var c = new Core();
        c.Run(CommandIds.Paste);
        c.Run(CommandIds.NewTab);
        var empty = c.Tab;

        Close(c, empty);
        Assert.Single(c.Workspace.Model.Tabs);
        // 閉じた空のタブは戻さない。一覧では画像の履歴にも効かない。
        Assert.Equal("status.list.nothingToUndo", c.Run(CommandIds.Undo).MessageKey);
        Assert.True(c.Workspace.Model.Selected.HasContent);
        Assert.Single(c.Workspace.Model.Tabs);
        Assert.Null(c.Workspace.Model.Find(empty));
    }

    [Fact]
    public void Thumbnail_size_round_trips_and_an_invalid_value_falls_back_to_medium()
    {
        using var dir = new TempDir();
        var store = new JsonSettingsStore(dir.Path);
        Assert.True(store.Save(AppSettings.Default with { ListThumbnailSize = ThumbnailSize.ExtraLarge }).Success);
        Assert.Equal(ThumbnailSize.ExtraLarge, new JsonSettingsStore(dir.Path).Load().Settings.ListThumbnailSize);
        Assert.Contains("\"listThumbnailSize\": \"extraLarge\"", File.ReadAllText(store.SettingsPath));

        File.WriteAllText(store.SettingsPath, """{ "schemaVersion": 1, "listThumbnailSize": "huge" }""");
        var result = new JsonSettingsStore(dir.Path).Load();
        Assert.Equal(ThumbnailSize.Medium, result.Settings.ListThumbnailSize);
        Assert.Contains("listThumbnailSize", result.InvalidKeys);
    }

    [Fact]
    public void Thumbnails_are_kept_per_image_and_size_and_fit_without_enlarging()
    {
        Sta.Run(() =>
        {
            using var c = new Core(width: 400, height: 200);
            c.Run(CommandIds.Paste);
            using var view = new WorkspaceView { Size = new(500, 400), ImageLookup = c.Store.FindBitmap };
            view.CreateControl();
            view.Render(c.Workspace.Model, new Localizer(new MemoryLog(), "ja"));
            var tab = c.Workspace.Model.Selected;

            var thumbnail = view.ThumbnailFor(tab, new Size(100, 100))!;
            Assert.Same(thumbnail, view.ThumbnailFor(tab, new Size(100, 100)));
            Assert.Equal(new Size(100, 50), thumbnail.Size);
            Assert.Equal(new Size(400, 200), view.ThumbnailFor(tab, new Size(1000, 1000))!.Size);

            // 大きさを変えると作り直す。
            Assert.True(view.SetThumbnailStep(3));
            Assert.NotSame(thumbnail, view.ThumbnailFor(tab, new Size(100, 100)));
        });
    }

    [Fact]
    public void Thumbnails_include_the_pending_annotation_and_follow_its_changes()
    {
        Sta.Run(() =>
        {
            using var c = new Core(width: 400, height: 200);
            c.Run(CommandIds.Paste);
            using var view = new WorkspaceView
            {
                Size = new(500, 400),
                ImageLookup = c.Store.FindBitmap,
                PendingLookup = t => c.Editing.PendingOf(t.Id),
                ThumbnailPainter = new ClipInstant.Bootstrap.AnnotationPainter(),
            };
            view.CreateControl();
            var tab = c.Workspace.Model.Selected;
            var plain = view.ThumbnailFor(tab, new Size(200, 200))!;
            var plainCenter = plain.GetPixel(100, 50).ToArgb();

            // 画像の中央に太い四角を置くと、縮小画像にも同じ位置に描かれる。
            var box = BoxAnnotation.Between(150, 50, 250, 150, new BoxStyle(unchecked((int)0xFF00FF00), 32));
            Assert.True(c.Editing.SetPending(tab.Id, box));
            var annotated = view.ThumbnailFor(tab, new Size(200, 200))!;
            Assert.NotSame(plain, annotated);
            Assert.Equal(new Size(200, 100), annotated.Size);
            Assert.Equal(plainCenter, annotated.GetPixel(100, 50).ToArgb()); // 枠の内側は変えない
            Assert.True(annotated.GetPixel(78, 50) is { G: > 200, R: < 80 }); // 左の辺（太さ32px→16px）

            // 捨てると元の縮小画像へ戻る。
            Assert.True(c.Editing.SetPending(tab.Id, null));
            Assert.Same(plain, view.ThumbnailFor(tab, new Size(200, 200)));
        });
    }
}
