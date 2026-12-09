using ClipInstant.Application.Commands;
using ClipInstant.Domain.Workspace;

namespace ClipInstant.Tests;

/// <summary>
/// 試験用の画像編集コマンドのモック。クリップボード・画像・履歴を変更せず、結果をmockとして返す。
/// 画像編集を登録しない画面・コマンド窓口の試験で使う。製品は常にImageEditingCommandsを登録する。
/// </summary>
internal static class MockEditingCommands
{
    public static readonly IReadOnlyList<string> Ids =
    [
        CommandIds.Paste,
        CommandIds.PasteReplace,
        CommandIds.Copy,
        CommandIds.CopyAll,
        CommandIds.Undo,
        CommandIds.Redo,
        CommandIds.Crop,
        CommandIds.Mosaic,
        CommandIds.RotateLeft,
        CommandIds.RotateRight,
    ];

    public static void Register(CommandDispatcher dispatcher, WorkspaceModel workspace)
    {
        foreach (var id in Ids)
        {
            var commandId = id;
            dispatcher.Register(commandId, request => Execute(commandId, request, workspace));
        }
    }

    private static CommandResult Execute(string commandId, CommandRequest request, WorkspaceModel workspace)
    {
        if (commandId is CommandIds.Copy or CommandIds.CopyAll)
        {
            var target = request.DocumentId is int id ? workspace.Find(id) : workspace.Selected;
            if (target is null)
            {
                return CommandResult.Rejected("status.tab.notFound", "tab.notFound");
            }

            if (!target.HasContent)
            {
                return CommandResult.Rejected("status.copy.noImage", "copy.noImage", workspace.IndexOf(target.Id) + 1);
            }
        }

        return CommandResult.Mock("status.mock", new TextRef("command." + commandId));
    }
}
