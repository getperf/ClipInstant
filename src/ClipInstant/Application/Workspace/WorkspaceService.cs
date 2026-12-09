using ClipInstant.Application.Commands;
using ClipInstant.Domain.Workspace;

namespace ClipInstant.Application.Workspace;

/// <summary>タブ・一覧の表示用状態を操作するコマンド。画像の取得・所有・履歴は扱わない。</summary>
public sealed class WorkspaceService
{
    public WorkspaceModel Model { get; } = new();

    public event EventHandler? Changed;

    internal void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public void Register(CommandDispatcher dispatcher)
    {
        dispatcher.Register(CommandIds.NewTab, _ => Apply(() => { Model.AddEmpty(); return true; }, "status.tab.added"));
        dispatcher.Register(CommandIds.SelectTab, ClickTab);
        dispatcher.Register(CommandIds.SelectInList, r => WithTarget(r, id => Model.SelectInList(id), "status.tab.selected"));
        dispatcher.Register(CommandIds.SelectTarget, r => WithTarget(r, id => Model.SelectTarget(id), "status.tab.target"));
        dispatcher.Register(CommandIds.ShowImage, r => WithTarget(r, id => Model.ShowImage(id), "status.tab.selected"));
        // 画像表示中に閉じたら一覧へ戻る（L1）。
        dispatcher.Register(CommandIds.DeleteTab, r => WithTarget(r, Close, "status.tab.deleted"));
        dispatcher.Register(CommandIds.DeleteSelectedTabs, CloseSelected);
        dispatcher.Register(CommandIds.MoveTab, Move);
        dispatcher.Register(CommandIds.CloseTabsLeft, r => CloseSide(r, left: true));
        dispatcher.Register(CommandIds.CloseTabsRight, r => CloseSide(r, left: false));
        dispatcher.Register(CommandIds.NextTab, _ => Step(+1));
        dispatcher.Register(CommandIds.PreviousTab, _ => Step(-1));
        dispatcher.Register(CommandIds.ToggleList, _ => ToggleList());
    }

    /// <summary>
    /// まとめて閉じる前の確認（画面が設定する）。閉じるタブを受け取り、falseなら閉じない。未設定なら確認しない。
    /// 確認するかどうか（変更ありのファイルを含むか）は画面が判断する。
    /// </summary>
    public Func<IReadOnlyList<TabDocument>, bool>? ConfirmCloseMany { get; set; }

    private CommandResult CloseSide(CommandRequest request, bool left)
    {
        if (request.DocumentId is not int id || Model.Find(id) is null)
        {
            return CommandResult.Rejected("status.tab.notFound", "tab.notFound");
        }

        var closing = Model.SideOf(id, left);
        if (closing.Count == 0)
        {
            return CommandResult.Rejected("status.tab.closeNone", "tab.closeNone");
        }

        if (ConfirmCloseMany?.Invoke(closing) == false)
        {
            return CommandResult.Success("status.tab.closeCancelled");
        }

        Model.CloseSide(id, left);
        Changed?.Invoke(this, EventArgs.Empty);
        return CommandResult.Success("status.tab.closedMany", closing.Count);
    }

    private CommandResult Step(int delta)
    {
        if (!Model.Step(delta))
        {
            return CommandResult.Rejected("status.tab.single", "tab.single");
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return CommandResult.Success("status.tab.selected", Model.IndexOf(Model.SelectedId) + 1);
    }

    /// <summary>
    /// 1つのタブを閉じた直後（変更の通知より前）。閉じたタブ・元の位置・最後の1つを閉じて作った空のタブのID。
    /// 直前の一覧操作として取っておくために編集の調整役が受け取る（L1）。
    /// </summary>
    public Action<TabDocument, int, int?>? TabClosed { get; set; }

    internal Action<IReadOnlyList<(TabDocument Tab, int Index)>, int, int?>? TabsClosed { get; set; }

    private CommandResult CloseSelected(CommandRequest request)
    {
        var ids = request.DocumentIds?.ToHashSet();
        if (!Model.IsListMode || ids is null || ids.Count == 0)
            return CommandResult.Rejected("status.command.notApplicable", "command.notApplicable");
        if (ids.Count == 1)
            return WithTarget(request with { DocumentId = ids.Single() }, Close, "status.tab.deleted");

        var selected = Model.SelectedId;
        var closing = Model.Tabs.Select((tab, index) => (tab, index)).Where(entry => ids.Contains(entry.tab.Id)).ToArray();
        var all = closing.Length == Model.Tabs.Count;
        if (!Model.DeleteMany(ids))
            return CommandResult.Rejected("status.tab.notFound", "tab.notFound");

        TabsClosed?.Invoke(closing, selected, all ? Model.SelectedId : null);
        NotifyChanged();
        return CommandResult.Success("status.tab.closedMany", closing.Length);
    }

    private bool Close(int id)
    {
        var tab = Model.Find(id)!;
        var index = Model.IndexOf(id);
        var only = Model.Tabs.Count == 1;
        Model.Delete(id);
        Model.ShowList();
        TabClosed?.Invoke(tab, index, only ? Model.Tabs[0].Id : null);
        return true;
    }

    /// <summary>並べ替えた直後（変更の通知より前）。タブ・元の位置・移した後の位置・移す前の選択。直前の一覧操作として記録する（L1）。</summary>
    public Action<TabDocument, int, int, int>? TabMoved { get; set; }

    /// <summary>ドラッグでの並べ替え（L1）。</summary>
    private CommandResult Move(CommandRequest request)
    {
        if (request.DocumentId is not int id || Model.Find(id) is null)
        {
            return CommandResult.Rejected("status.tab.notFound", "tab.notFound");
        }

        var (from, selected) = (Model.IndexOf(id), Model.SelectedId);
        if (request.Index is not int index || !Model.Move(id, index))
        {
            return CommandResult.Rejected("status.command.notApplicable", "command.notApplicable");
        }

        TabMoved?.Invoke(Model.Find(id)!, from, Model.IndexOf(id), selected);
        Changed?.Invoke(this, EventArgs.Empty);
        return CommandResult.Success("status.tab.moved", Model.IndexOf(id) + 1);
    }

    /// <summary>タブのクリック。画像表示中の選択中のタブなら一覧へ戻る（L1）。</summary>
    private CommandResult ClickTab(CommandRequest request)
    {
        if (request.DocumentId is not int id || Model.Find(id) is null)
        {
            return CommandResult.Rejected("status.tab.notFound", "tab.notFound");
        }

        Model.ClickTab(id);
        Changed?.Invoke(this, EventArgs.Empty);
        return Model.IsListMode ? CommandResult.Success("status.list.shown") : CommandResult.Success("status.tab.selected", Model.IndexOf(id) + 1);
    }

    private CommandResult ToggleList()
    {
        Model.ToggleList();
        Changed?.Invoke(this, EventArgs.Empty);
        return CommandResult.Success(Model.IsListMode ? "status.list.shown" : "status.list.hidden");
    }

    private CommandResult WithTarget(CommandRequest request, Func<int, bool> action, string messageKey)
    {
        if (request.DocumentId is not int id || Model.Find(id) is null)
        {
            return CommandResult.Rejected("status.tab.notFound", "tab.notFound");
        }

        var number = Model.IndexOf(id) + 1;
        return Apply(() => action(id), messageKey, number);
    }

    private CommandResult Apply(Func<bool> action, string messageKey, params object[] args)
    {
        if (!action())
        {
            return CommandResult.Rejected("status.command.notApplicable", "command.notApplicable");
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return CommandResult.Success(messageKey, args);
    }
}
