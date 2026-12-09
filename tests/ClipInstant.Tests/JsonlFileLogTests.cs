using System.Text.Json;
using ClipInstant.Application.Ports;
using ClipInstant.Infrastructure.Logging;

namespace ClipInstant.Tests;

public class JsonlFileLogTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 11, 12, 0, 0, TimeSpan.FromHours(9));

    [Fact]
    public void Writes_one_json_object_per_line_with_required_fields()
    {
        using var dir = new TempDir();
        using var log = new JsonlFileLog(dir.Path, "abcd1234", LogLevel.Info, () => Now);

        log.Write(new LogEvent(LogLevel.Info, "command", "command.result")
        {
            CommandId = "edit.paste",
            DocumentId = 3,
            Route = "ribbon",
            Result = "mock",
            DurationMs = 0,
            Data = new Dictionary<string, object?> { ["text"] = "日本語", ["keys"] = new[] { "a", "b" } },
        });
        log.Write(new LogEvent(LogLevel.Info, "app", "app.exit"));

        var lines = File.ReadAllLines(log.FileFor(Now));
        Assert.Equal(2, lines.Length);
        using var doc = JsonDocument.Parse(lines[0]);
        var root = doc.RootElement;
        Assert.Equal("2026-10-11T12:00:00.000+09:00", root.GetProperty("timestamp").GetString());
        Assert.Equal("info", root.GetProperty("level").GetString());
        Assert.Equal("command", root.GetProperty("category").GetString());
        Assert.Equal("command.result", root.GetProperty("eventId").GetString());
        Assert.Equal("abcd1234", root.GetProperty("sessionId").GetString());
        Assert.Equal("edit.paste", root.GetProperty("commandId").GetString());
        Assert.Equal(3, root.GetProperty("documentId").GetInt32());
        Assert.Equal("ribbon", root.GetProperty("route").GetString());
        Assert.Equal("mock", root.GetProperty("result").GetString());
        Assert.Equal("日本語", root.GetProperty("data").GetProperty("text").GetString());
        Assert.Equal(2, root.GetProperty("data").GetProperty("keys").GetArrayLength());
        Assert.EndsWith("clipinstant-20261011.jsonl", log.FileFor(Now));
    }

    [Fact]
    public void Level_filter_applies_and_can_change_at_runtime()
    {
        using var dir = new TempDir();
        using var log = new JsonlFileLog(dir.Path, "s", LogLevel.Info, () => Now);

        log.Write(new LogEvent(LogLevel.Debug, "diag", "hidden"));
        log.MinimumLevel = LogLevel.Debug;
        log.Write(new LogEvent(LogLevel.Debug, "diag", "shown"));

        var lines = File.ReadAllLines(log.FileFor(Now));
        Assert.Single(lines);
        Assert.Contains("\"shown\"", lines[0]);
    }

    [Fact]
    public void Output_failure_stops_logging_and_notifies_once()
    {
        using var dir = new TempDir();
        var blocker = dir.File("logs");
        File.WriteAllText(blocker, "not a directory");
        using var log = new JsonlFileLog(blocker, "s", LogLevel.Info, () => Now);
        var notified = 0;
        log.OutputFailed += (_, _) => notified++;

        log.Write(new LogEvent(LogLevel.Info, "app", "a"));
        log.Write(new LogEvent(LogLevel.Info, "app", "b"));

        Assert.True(log.IsFailed);
        Assert.Equal(1, notified);
        Assert.NotNull(log.FailureCode);
    }

    [Fact]
    public void Daily_file_cap_stops_logging()
    {
        using var dir = new TempDir();
        using var log = new JsonlFileLog(dir.Path, "s", LogLevel.Info, () => Now, totalCapBytes: 200);

        for (var i = 0; i < 10; i++)
        {
            log.Write(new LogEvent(LogLevel.Info, "app", "event" + i));
        }

        Assert.True(log.IsFailed);
        Assert.Equal("log.dailyCapReached", log.FailureCode);
        Assert.True(new FileInfo(log.FileFor(Now)).Length < 400);
    }

    [Fact]
    public void Cleanup_removes_expired_and_over_cap_files_but_keeps_today()
    {
        using var dir = new TempDir();
        void Make(string date, int bytes) => File.WriteAllBytes(dir.File($"clipinstant-{date}.jsonl"), new byte[bytes]);
        Make("20261011", 300);   // 当日。上限超えでも消さない
        Make("20260930", 100);   // 11日前。保持
        Make("20260929", 100);   // 12日前。合計上限で削除
        Make("20260927", 100);   // 14日前。期限切れで削除
        Make("20260901", 10);    // 期限切れ
        File.WriteAllText(dir.File("other.txt"), "x");
        using var log = new JsonlFileLog(dir.Path, "s", LogLevel.Info, () => Now, totalCapBytes: 450);

        var result = log.Cleanup();

        Assert.Equal(3, result.DeletedFiles);
        Assert.True(File.Exists(dir.File("clipinstant-20261011.jsonl")));
        Assert.True(File.Exists(dir.File("clipinstant-20260930.jsonl")));
        Assert.False(File.Exists(dir.File("clipinstant-20260929.jsonl")));
        Assert.False(File.Exists(dir.File("clipinstant-20260927.jsonl")));
        Assert.True(File.Exists(dir.File("other.txt")));
        Assert.Equal(400, result.RemainingBytes);
    }

    [Fact]
    public void Cleanup_keeps_thirteen_days_back()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("clipinstant-20260928.jsonl"), "{}");
        using var log = new JsonlFileLog(dir.Path, "s", LogLevel.Info, () => Now);

        Assert.Equal(0, log.Cleanup().DeletedFiles);
    }
}
