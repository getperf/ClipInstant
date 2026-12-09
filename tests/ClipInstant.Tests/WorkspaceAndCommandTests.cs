using ClipInstant.Application.Commands;
using ClipInstant.Application.Editing;
using ClipInstant.Application.Workspace;
using ClipInstant.Domain.Workspace;

namespace ClipInstant.Tests;

public class WorkspaceModelTests
{
    [Fact]
    public void Close_side_keeps_the_target_selected_and_the_view_mode()
    {
        var model = new WorkspaceModel();
        model.AddEmpty();
        model.AddEmpty();
        var ids = model.Tabs.Select(t => t.Id).ToList();

        Assert.True(model.CloseSide(ids[1], left: false));
        Assert.Equal(ids[..2], model.Tabs.Select(t => t.Id));
        Assert.Equal(ids[1], model.SelectedId);
        Assert.True(model.IsListMode);
        Assert.True(model.CloseSide(ids[1], left: true));
        Assert.True(model.IsListMode);
        Assert.False(model.CloseSide(ids[1], left: true));
    }

    [Fact]
    public void Step_wraps_around_and_keeps_the_view_mode()
    {
        var model = new WorkspaceModel();
        Assert.False(model.Step(1));
        model.AddEmpty();
        Assert.True(model.Step(1));
        Assert.Equal(model.Tabs[0].Id, model.SelectedId);
        Assert.True(model.Step(-1));
        Assert.Equal(model.Tabs[1].Id, model.SelectedId);
        Assert.True(model.IsListMode);
    }

    [Fact]
    public void Starts_in_the_list_with_one_empty_tab()
    {
        var model = new WorkspaceModel();

        Assert.Single(model.Tabs);
        Assert.False(model.Selected.HasContent);
        Assert.True(model.IsListMode);
        model.ToggleList();
        Assert.False(model.IsListMode);
        model.ToggleList();
        Assert.True(model.IsListMode);
    }

    [Fact]
    public void Adding_a_tab_keeps_the_view_mode()
    {
        var model = new WorkspaceModel();
        model.AddEmpty();
        Assert.True(model.IsListMode);

        model.ToggleList();
        model.AddEmpty();
        Assert.False(model.IsListMode);
    }

    [Fact]
    public void List_click_selects_and_stays_tab_click_returns_to_image()
    {
        var model = new WorkspaceModel();
        var first = model.Tabs[0];
        model.AddEmpty();

        Assert.True(model.SelectInList(first.Id));
        Assert.True(model.IsListMode);
        Assert.Equal(first.Id, model.SelectedId);

        Assert.True(model.Select(first.Id));
        Assert.False(model.IsListMode);
    }

    [Fact]
    public void Clicking_the_selected_tab_in_the_image_view_returns_to_the_list()
    {
        var model = new WorkspaceModel();
        var first = model.Tabs[0];
        var second = model.AddEmpty();

        Assert.True(model.ClickTab(first.Id));
        Assert.False(model.IsListMode);
        Assert.True(model.ClickTab(first.Id));
        Assert.True(model.IsListMode);
        Assert.Equal(first.Id, model.SelectedId);

        model.ClickTab(first.Id);
        Assert.True(model.ClickTab(second.Id));
        Assert.False(model.IsListMode);
        Assert.Equal(second.Id, model.SelectedId);
    }

    [Fact]
    public void Second_click_of_a_double_click_on_the_same_tab_is_ignored()
    {
        using var strip = new ClipInstant.Presentation.Workspace.TabStrip();

        Assert.False(strip.IsSecondClick(1));
        Assert.True(strip.IsSecondClick(1));
        Assert.False(strip.IsSecondClick(1));
        Assert.False(strip.IsSecondClick(2));
    }

    [Fact]
    public void Move_reorders_selects_the_moved_tab_and_keeps_the_view_mode()
    {
        var model = new WorkspaceModel();
        var a = model.Tabs[0];
        var b = model.AddEmpty();
        var c = model.AddEmpty();
        model.SelectInList(a.Id);

        Assert.True(model.Move(c.Id, 0));
        Assert.Equal([c.Id, a.Id, b.Id], model.Tabs.Select(t => t.Id));
        Assert.Equal(c.Id, model.SelectedId);
        Assert.True(model.IsListMode);
        Assert.True(model.Move(c.Id, 99));
        Assert.Equal([a.Id, b.Id, c.Id], model.Tabs.Select(t => t.Id));
        Assert.False(model.Move(c.Id, 2));
    }

    [Fact]
    public void Drop_slot_maps_to_the_index_after_removal()
    {
        // 0 1 2 3 のうち1を動かす。挿入位置0〜4。
        Assert.Equal(0, ClipInstant.Presentation.Workspace.ReorderDrag.TargetIndex(1, 0));
        Assert.Equal(1, ClipInstant.Presentation.Workspace.ReorderDrag.TargetIndex(1, 1));
        Assert.Equal(1, ClipInstant.Presentation.Workspace.ReorderDrag.TargetIndex(1, 2));
        Assert.Equal(2, ClipInstant.Presentation.Workspace.ReorderDrag.TargetIndex(1, 3));
        Assert.Equal(3, ClipInstant.Presentation.Workspace.ReorderDrag.TargetIndex(1, 4));
    }

    [Fact]
    public void Context_target_selects_without_leaving_list()
    {
        var model = new WorkspaceModel();
        var first = model.Tabs[0];
        model.AddEmpty();

        Assert.True(model.SelectTarget(first.Id));

        Assert.True(model.IsListMode);
        Assert.Equal(first.Id, model.SelectedId);
    }

    [Fact]
    public void Delete_selects_right_then_left_and_last_becomes_one_empty_tab()
    {
        var model = new WorkspaceModel();
        var a = model.Tabs[0];
        var b = model.AddEmpty();
        var c = model.AddEmpty();

        model.Select(b.Id);
        model.Delete(b.Id);
        Assert.Equal(c.Id, model.SelectedId);

        model.Delete(c.Id);
        Assert.Equal(a.Id, model.SelectedId);

        model.Delete(a.Id);
        Assert.Single(model.Tabs);
        Assert.False(model.Selected.HasContent);
        Assert.NotEqual(a.Id, model.SelectedId);
    }

    [Fact]
    public void Deleting_keeps_selection_of_another_tab_and_the_view_mode()
    {
        var model = new WorkspaceModel();
        var a = model.Tabs[0];
        var b = model.AddEmpty();

        model.Delete(a.Id);
        Assert.Equal(b.Id, model.SelectedId);
        Assert.True(model.IsListMode);

        model.Select(b.Id);
        model.Delete(b.Id);
        Assert.False(model.IsListMode);
    }
}

public class CommandDispatcherTests
{
    private static (CommandDispatcher Dispatcher, WorkspaceService Workspace, MemoryLog Log) Create()
    {
        var log = new MemoryLog();
        var dispatcher = new CommandDispatcher(log);
        var workspace = new WorkspaceService();
        workspace.Register(dispatcher);
        MockEditingCommands.Register(dispatcher, workspace.Model);
        return (dispatcher, workspace, log);
    }

    [Theory]
    [InlineData(CommandIds.Paste)]
    [InlineData(CommandIds.Undo)]
    [InlineData(CommandIds.Redo)]
    [InlineData(CommandIds.Crop)]
    public void Editing_commands_are_mock_and_logged_as_mock(string commandId)
    {
        var (dispatcher, workspace, log) = Create();
        var before = workspace.Model.Tabs.ToList();

        var result = dispatcher.Execute(new CommandRequest(commandId, CommandRoute.Ribbon, workspace.Model.SelectedId));

        Assert.Equal(CommandResultKind.Mock, result.Kind);
        Assert.Equal(before, workspace.Model.Tabs);
        var entry = Assert.Single(log.Events);
        Assert.Equal("command.result", entry.EventId);
        Assert.Equal("mock", entry.Result);
        Assert.Equal("ribbon", entry.Route);
        Assert.Equal(commandId, entry.CommandId);
    }

    [Fact]
    public void Copy_of_empty_tab_is_rejected()
    {
        var (dispatcher, workspace, log) = Create();
        var empty = workspace.Model.SelectedId;

        var rejected = dispatcher.Execute(new CommandRequest(CommandIds.Copy, CommandRoute.Key, empty));

        Assert.Equal(CommandResultKind.Rejected, rejected.Kind);
        Assert.Equal("copy.noImage", rejected.ErrorCode);
        Assert.DoesNotContain(log.Events, e => e.CommandId == CommandIds.Copy && e.Result == "success");
    }

    [Fact]
    public void Context_copy_targets_the_right_clicked_tab()
    {
        var (dispatcher, workspace, log) = Create();
        var firstId = workspace.Model.SelectedId;
        dispatcher.Execute(new CommandRequest(CommandIds.NewTab, CommandRoute.Tab));

        dispatcher.Execute(new CommandRequest(CommandIds.SelectTarget, CommandRoute.Context, firstId));
        var result = dispatcher.Execute(new CommandRequest(CommandIds.Copy, CommandRoute.Context, firstId));

        Assert.Equal(firstId, workspace.Model.SelectedId);
        Assert.Equal(CommandResultKind.Rejected, result.Kind); // 空のタブ
        Assert.Equal(firstId, log.Events.Last().DocumentId);
    }

    [Fact]
    public void Unknown_command_and_handler_exception_are_failures()
    {
        var (dispatcher, _, log) = Create();
        dispatcher.Register("test.throw", _ => throw new InvalidOperationException());

        var unknown = dispatcher.Execute(new CommandRequest("no.such", CommandRoute.Menu));
        var thrown = dispatcher.Execute(new CommandRequest("test.throw", CommandRoute.Menu));

        Assert.Equal(CommandResultKind.Failure, unknown.Kind);
        Assert.Equal("command.unknown", unknown.ErrorCode);
        Assert.Equal(CommandResultKind.Failure, thrown.Kind);
        Assert.Equal("InvalidOperationException", thrown.ErrorCode);
        Assert.All(log.Events, e => Assert.Equal("failure", e.Result));
    }

    [Fact]
    public void Move_command_reorders_and_rejects_without_a_position()
    {
        var (dispatcher, workspace, _) = Create();
        var model = workspace.Model;
        dispatcher.Execute(new CommandRequest(CommandIds.NewTab, CommandRoute.Tab));
        var ids = model.Tabs.Select(t => t.Id).ToList();

        var moved = dispatcher.Execute(new CommandRequest(CommandIds.MoveTab, CommandRoute.List, ids[1], Index: 0));
        Assert.Equal(CommandResultKind.Success, moved.Kind);
        Assert.Equal("status.tab.moved", moved.MessageKey);
        Assert.Equal([ids[1], ids[0]], model.Tabs.Select(t => t.Id));
        Assert.Equal(CommandResultKind.Rejected, dispatcher.Execute(new CommandRequest(CommandIds.MoveTab, CommandRoute.List, ids[1])).Kind);
        Assert.Equal(CommandResultKind.Rejected, dispatcher.Execute(new CommandRequest(CommandIds.MoveTab, CommandRoute.List, ids[1], Index: 0)).Kind);
    }

    [Fact]
    public void List_toggles_with_one_tab_and_closing_in_the_image_view_returns_to_the_list()
    {
        var (dispatcher, workspace, _) = Create();
        var model = workspace.Model;

        Assert.True(model.IsListMode);
        Assert.Equal(CommandResultKind.Success, dispatcher.Execute(new CommandRequest(CommandIds.ToggleList, CommandRoute.Tab)).Kind);
        Assert.False(model.IsListMode);
        dispatcher.Execute(new CommandRequest(CommandIds.NewTab, CommandRoute.Tab));
        Assert.False(model.IsListMode);

        var right = model.SelectedId;
        dispatcher.Execute(new CommandRequest(CommandIds.SelectTab, CommandRoute.Tab, model.Tabs[0].Id));
        dispatcher.Execute(new CommandRequest(CommandIds.DeleteTab, CommandRoute.Key, model.SelectedId));
        Assert.True(model.IsListMode);
        Assert.Equal(right, model.SelectedId);

        dispatcher.Execute(new CommandRequest(CommandIds.NewTab, CommandRoute.Tab));
        dispatcher.Execute(new CommandRequest(CommandIds.DeleteTab, CommandRoute.Key, model.SelectedId));
        Assert.True(model.IsListMode);
    }
}
