using System.Diagnostics;
using ClipInstant.Application.Memory;
using ClipInstant.Application.Ports;

namespace ClipInstant.Application.Commands;

/// <summary>全入力経路の共通窓口。受付と結果をcommand.resultとして1行で記録する。</summary>
public sealed class CommandDispatcher
{
    private readonly Dictionary<string, Func<CommandRequest, CommandResult>> _handlers = new(StringComparer.Ordinal);
    private readonly IAppLog _log;

    public CommandDispatcher(IAppLog log)
    {
        _log = log;
    }

    public event EventHandler<CommandExecutedEventArgs>? Executed;

    public void Register(string commandId, Func<CommandRequest, CommandResult> handler)
    {
        if (!_handlers.TryAdd(commandId, handler))
        {
            throw new InvalidOperationException($"Command already registered: {commandId}");
        }
    }

    public bool IsRegistered(string commandId) => _handlers.ContainsKey(commandId);

    public CommandResult Execute(CommandRequest request)
    {
        using var memoryOperation = new MemoryOperationScope();
        var watch = Stopwatch.StartNew();
        CommandResult result;
        if (!_handlers.TryGetValue(request.CommandId, out var handler))
        {
            result = new CommandResult(CommandResultKind.Failure, "status.command.unknown", null, "command.unknown");
        }
        else
        {
            try
            {
                result = handler(request);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result = new CommandResult(CommandResultKind.Failure, "status.command.failed", null, ex.GetType().Name);
            }
        }

        watch.Stop();
        _log.Write(new LogEvent(result.Kind == CommandResultKind.Failure ? LogLevel.Warning : LogLevel.Info, "command", "command.result")
        {
            CommandId = request.CommandId,
            DocumentId = request.DocumentId,
            Route = request.Route.ToLogValue(),
            Result = result.Kind.ToLogValue(),
            DurationMs = watch.ElapsedMilliseconds,
            ErrorCode = result.ErrorCode,
            Data = new Dictionary<string, object?> { ["operationId"] = MemoryOperationScope.Id },
        });
        Executed?.Invoke(this, new CommandExecutedEventArgs(request, result));
        return result;
    }
}
