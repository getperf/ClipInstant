using ClipInstant.Application.Commands;
using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Editing;
using ClipInstant.Application.Settings;
using ClipInstant.Presentation.Shell;
using ClipInstant.Presentation.Workspace;
using static ClipInstant.Tests.AnnotationTests;

namespace ClipInstant.Tests;

/// <summary>
/// 画像のスクロール（2026-10-22）: Space+左ドラッグと、表示メニュー・画像上の右クリックの1回だけのツール。
/// 隠し窓の内部確認で、実フォーカス・IME・Alt+Tab・操作感の確認ではない。
/// </summary>
public class ScrollTests
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetFocus();

    // 隠したままの窓ではスクロール位置が反映されないため、表示してから確かめる。
    private static Shell Shown(bool scrollable)
    {
        var s = new Shell();
        s.Form.Size = new Size(600, 400);
        s.Form.Show();
        if (scrollable) s.Form.View.SetZoom(8f);
        s.Canvas.AutoScrollPosition = Point.Empty;
        return s;
    }

    private static Shell Scrollable() => Shown(scrollable: true);

    private static Point ScrollOf(Shell s) => new(-s.Canvas.AutoScrollPosition.X, -s.Canvas.AutoScrollPosition.Y);

    [Fact]
    public void Space_drag_scrolls_by_the_drag_and_keeps_selection_pending_and_history()
    {
        Sta.Run(() =>
        {
            using var s = Scrollable();
            Assert.True(s.Canvas.CanScroll);
            s.Canvas.DragForCheck(new(10, 10), new(50, 50));
            var selection = s.Form.View.Selection;
            Assert.NotNull(selection);
            s.Editing.SetPending(s.Workspace.Model.SelectedId, new ArrowAnnotation(new(10, 50), new(190, 50), ArrowStyle.Default));
            var image = s.Image;
            s.Canvas.AutoScrollPosition = new Point(200, 100);

            s.Canvas.SpaceForCheck(down: true);
            s.Canvas.SpaceForCheck(down: true); // キーリピート
            Assert.True(s.Canvas.ScrollReady);
            Assert.Equal(Cursors.Hand, s.Canvas.Cursor);
            s.Canvas.DragForCheck(new(100, 100), new(70, 60));

            Assert.Equal(new Point(230, 140), ScrollOf(s));
            Assert.Equal(selection, s.Form.View.Selection);
            Assert.NotNull(s.Pending);
            Assert.Equal(image, s.Image);
            s.Canvas.SpaceForCheck(down: false);
            Assert.False(s.Canvas.ScrollReady);
            Assert.Equal(Cursors.Cross, s.Canvas.Cursor);

            // フォーカスを失うと押下を解く（別の窓でSpaceを離した場合）。
            s.Canvas.SpaceForCheck(down: true);
            s.Canvas.LostFocusForCheck();
            Assert.False(s.Canvas.ScrollReady);
        });
    }

    [Fact]
    public void Mode_is_decided_at_the_press_and_space_drag_keeps_resize_running()
    {
        Sta.Run(() =>
        {
            using var s = Scrollable();
            // 選択のドラッグの途中でSpaceを押しても切り替えない。
            s.Canvas.DragForCheck(new(10, 10), new(60, 40), midway: () => s.Canvas.SpaceForCheck(down: true));
            Assert.NotNull(s.Form.View.Selection);
            Assert.Equal(Point.Empty, ScrollOf(s));

            // 表示の操作なので、リサイズを確定しない（通常の押下は確定する）。
            s.Canvas.SpaceForCheck(down: false);
            Assert.Equal(CommandResultKind.Success, s.Form.Issue(CommandIds.ResizeTool, CommandRoute.Ribbon).Kind);
            s.Form.View.SetZoom(8f);
            s.Canvas.SpaceForCheck(down: true);
            s.Canvas.DragForCheck(new(100, 100), new(80, 100));
            Assert.NotNull(s.Editing.ResizeOf(s.Workspace.Model.SelectedId));
            Assert.Equal(new Point(20, 0), ScrollOf(s));
        });
    }

    [Fact]
    public void Tool_is_one_shot_keeps_selection_and_pending_and_ends_waiting_tools()
    {
        Sta.Run(() =>
        {
            using var s = Scrollable();
            s.Canvas.DragForCheck(new(10, 10), new(50, 50));
            var selection = s.Form.View.Selection;
            s.Editing.SetPending(s.Workspace.Model.SelectedId, new ArrowAnnotation(new(1, 1), new(4, 4), ArrowStyle.Default));
            var image = s.Image;

            Assert.Equal(CommandResultKind.Success, s.Form.Issue(CommandIds.Scroll, CommandRoute.Menu).Kind);
            Assert.True(s.Canvas.ScrollArmed);
            Assert.Equal(selection, s.Form.View.Selection);
            Assert.NotNull(s.Pending); // 焼き込まない
            Assert.Equal(image, s.Image);

            // 動かさないクリックでは戻らない。1回ドラッグすると十字に戻る。
            s.Canvas.ClickForCheck(new(100, 100));
            Assert.True(s.Canvas.ScrollArmed);
            Assert.Equal(selection, s.Form.View.Selection);
            s.Canvas.DragForCheck(new(100, 100), new(60, 100));
            Assert.Equal(new Point(40, 0), ScrollOf(s));
            Assert.False(s.Canvas.ScrollArmed);
            Assert.Equal(s.Text.T("status.scroll.done"), s.Form.StatusText);
            Assert.Equal(selection, s.Form.View.Selection);
            Assert.NotNull(s.Pending);

            // Escは選択より先にスクロールのツールを解除する。
            s.Form.Issue(CommandIds.Scroll, CommandRoute.Context);
            Assert.True(s.Form.HandleShortcut(Keys.Escape));
            Assert.False(s.Canvas.ScrollArmed);
            Assert.Equal(selection, s.Form.View.Selection);

            // 待機中のツールは終える（選択は残す）。他のコマンドで解除する。
            s.Form.Issue(CommandIds.ToolArrow, CommandRoute.Ribbon);
            s.Form.Issue(CommandIds.Scroll, CommandRoute.Menu);
            Assert.Equal(AnnotationTool.None, s.Canvas.Tool);
            s.Form.Issue(CommandIds.ZoomIn, CommandRoute.Key);
            Assert.False(s.Canvas.ScrollArmed);
        });
    }

    [Fact]
    public void Nothing_to_scroll_rejects_the_tool_and_space_does_not_take_the_press()
    {
        Sta.Run(() =>
        {
            using var s = Shown(scrollable: false);
            Assert.False(s.Canvas.CanScroll);
            Assert.Equal("scroll.none", s.Form.Issue(CommandIds.Scroll, CommandRoute.Menu).ErrorCode);
            Assert.False(s.Canvas.ScrollArmed);
            s.Canvas.SpaceForCheck(down: true);
            Assert.False(s.Canvas.ScrollReady);
            s.Canvas.DragForCheck(new(10, 10), new(50, 50));
            Assert.NotNull(s.Form.View.Selection); // 通常の選択

            s.Form.Issue(CommandIds.ToggleList, CommandRoute.Menu);
            s.Form.Issue(CommandIds.NewTab, CommandRoute.Menu);
            Assert.Equal("scroll.unavailable", s.Form.Issue(CommandIds.Scroll, CommandRoute.Menu).ErrorCode);
        });
    }

    [Fact]
    public void Entries_are_the_view_menu_and_image_menu_not_the_ribbon()
    {
        Sta.Run(() =>
        {
            using var s = new Shell();
            Assert.DoesNotContain(CommandIds.Scroll, CommandCatalog.Ribbon);
            Assert.Contains(CommandCatalog.Menus, m => m.TextKey == "menu.view" && m.Items.Contains(CommandIds.Scroll));
            var view = (ToolStripMenuItem)s.Form.MenuBar.Items[2];
            var item = view.DropDownItems.OfType<ToolStripMenuItem>().Single(i => i.Text == "スクロール(&R)");
            Assert.Equal("Space+ドラッグ／右ドラッグ", item.ShortcutKeyDisplayString);
            s.Settings.Update(s.Settings.Current with { Language = LanguageSetting.En });
            Assert.Equal("Sc&roll", item.Text);
            Assert.Equal("Space+Drag / Right-Drag", item.ShortcutKeyDisplayString);
        });
    }

    /// <summary>実際のメッセージで、設定バーの欄に入力したまま画像を押すと、フォーカスが画像へ移り、入力途中の値は実行されず元に戻ること。</summary>
    [Fact]
    public void Pressing_the_image_takes_focus_and_reverts_an_unconfirmed_number()
    {
        Sta.Run(() =>
        {
            using var s = Shown(scrollable: false);
            s.Form.Activate();
            s.Form.Issue(CommandIds.ResizeTool, CommandRoute.Ribbon);
            var percent = s.Form.PropertyBar.ResizePercentForCheck!;
            var edit = percent.Controls.OfType<TextBox>().Single();
            percent.Focus();
            edit.SelectAll();
            foreach (var ch in "50") SendMessage(edit.Handle, 0x0102, ch, IntPtr.Zero); // 打鍵（Enterで確定していない入力）
            Assert.Equal("50", edit.Text); // Valueは読むと入力が確定するので、押す前には読まない

            var point = (IntPtr)((10 << 16) | 10);
            SendMessage(s.Canvas.Handle, 0x0201, 1, point);
            SendMessage(s.Canvas.Handle, 0x0202, 0, point);
            for (var i = 0; i < 10; i++) System.Windows.Forms.Application.DoEvents();

            // 押下はリサイズを確定して設定バーを作り直す。50%が実行されていれば幅は100になる。
            Assert.Equal(s.Canvas.Handle, GetFocus());
            Assert.Equal(200, s.Workspace.Model.Selected.Image!.Width);
            s.Form.Hide();
        });
    }
    [Fact]
    public void Right_drag_scrolls_without_the_menu_and_keeps_selection_pending_and_tools()
    {
        Sta.Run(() =>
        {
            using var s = Scrollable();
            s.Canvas.DragForCheck(new(10, 10), new(50, 50));
            var selection = s.Form.View.Selection;
            s.Editing.SetPending(s.Workspace.Model.SelectedId, new ArrowAnnotation(new(10, 50), new(190, 50), ArrowStyle.Default));
            var image = s.Image;
            s.Form.Issue(CommandIds.Scroll, CommandRoute.Menu);
            var menus = 0;
            s.Canvas.ContextRequested += (_, _) => menus++;
            s.Canvas.AutoScrollPosition = new Point(200, 100);

            // 選択の外で右ドラッグしても、選択を消さずメニューも出さない。スクロールのツールも続く。
            s.Canvas.RightDragForCheck(new(300, 300), new(270, 260));
            Assert.Equal(new Point(230, 140), ScrollOf(s));
            Assert.Equal(0, menus);
            Assert.Equal(selection, s.Form.View.Selection);
            Assert.NotNull(s.Pending);
            Assert.Equal(image, s.Image);
            Assert.True(s.Canvas.ScrollArmed);
            Assert.Equal(Cursors.Hand, s.Canvas.Cursor);
        });
    }

    [Fact]
    public void Right_press_within_the_drag_size_or_without_room_opens_the_menu()
    {
        Sta.Run(() =>
        {
            using var bitmap = new Bitmap(40, 30);
            using var canvas = new ImageCanvas { Size = new(100, 100) };
            canvas.Show(() => bitmap, "", resetScroll: true, selectable: true, zoom: 1f);
            var menus = 0;
            canvas.ContextRequested += (_, _) => menus++;
            var small = SystemInformation.DragSize;
            canvas.RightDragForCheck(new(5, 5), new(5 + small.Width - 1, 5));
            Assert.Equal(1, menus);
            // 画像が表示域に収まっていれば、大きく動かしてもメニューの押下として扱う。
            canvas.RightDragForCheck(new(5, 5), new(30, 25));
            Assert.Equal(2, menus);
        });
    }
}
