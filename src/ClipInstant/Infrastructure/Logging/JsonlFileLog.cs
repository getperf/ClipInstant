using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using ClipInstant.Application.Ports;

namespace ClipInstant.Infrastructure.Logging;

/// <summary>
/// 日付ごとのJSONLファイルへ同期追記するアプリログ。保持は14日かつ合計50 MiB。
/// 出力不能になったらそのセッションの書込みを止め、失敗を1回だけ通知する。
/// </summary>
public sealed class JsonlFileLog : IAppLog, IDisposable
{
    public const int RetentionDays = 14;
    public const long DefaultTotalCapBytes = 50L * 1024 * 1024;
    private const string Prefix = "clipinstant-";
    private const string Extension = ".jsonl";

    // 日本語・記号をエスケープせず読みやすく出す。値はJSONとして正しくエスケープされる。
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock;
    private readonly long _totalCapBytes;
    private bool _closed;

    public JsonlFileLog(string directory, string sessionId, LogLevel minimumLevel, Func<DateTimeOffset>? clock = null, long totalCapBytes = DefaultTotalCapBytes)
    {
        Directory = directory;
        SessionId = sessionId;
        MinimumLevel = minimumLevel;
        _clock = clock ?? (() => DateTimeOffset.Now);
        _totalCapBytes = totalCapBytes;
    }

    public string Directory { get; }

    public string SessionId { get; }

    public LogLevel MinimumLevel { get; set; }

    public bool IsFailed { get; private set; }

    public string? FailureCode { get; private set; }

    public event EventHandler? OutputFailed;

    public static string NewSessionId() => Guid.NewGuid().ToString("N")[..8];

    public string FileFor(DateTimeOffset time) => Path.Combine(Directory, $"{Prefix}{time:yyyyMMdd}{Extension}");

    public void Write(LogEvent logEvent)
    {
        if (logEvent.Level < MinimumLevel)
        {
            return;
        }

        string? failure = null;
        lock (_gate)
        {
            if (IsFailed || _closed)
            {
                return;
            }

            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                var now = _clock();
                var path = FileFor(now);
                var info = new FileInfo(path);
                if (info.Exists && info.Length >= _totalCapBytes)
                {
                    failure = "log.dailyCapReached";
                }
                else
                {
                    var bytes = Serialize(logEvent, now);
                    using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    stream.Write(bytes);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failure = ex.GetType().Name;
            }

            if (failure is not null)
            {
                IsFailed = true;
                FailureCode = failure;
            }
        }

        if (failure is not null)
        {
            OutputFailed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>保持日数を超えたファイルと、合計上限を超えた古いファイルを削除する。当日のファイルは消さない。</summary>
    public LogCleanupResult Cleanup()
    {
        var today = _clock().Date;
        var deleted = 0;
        string? errorCode = null;
        List<(DateTime Date, FileInfo File)> files;
        try
        {
            if (!System.IO.Directory.Exists(Directory))
            {
                return new LogCleanupResult(0, 0, null);
            }

            files = new DirectoryInfo(Directory).GetFiles(Prefix + "*" + Extension)
                .Select(f => (Date: ParseDate(f.Name), File: f))
                .Where(x => x.Date is not null)
                .Select(x => (x.Date!.Value, x.File))
                .OrderByDescending(x => x.Item1)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new LogCleanupResult(0, 0, ex.GetType().Name);
        }

        long kept = 0;
        foreach (var (date, file) in files)
        {
            var isToday = date >= today;
            var expired = date <= today.AddDays(-RetentionDays);
            var overCap = kept + file.Length > _totalCapBytes;
            if (!isToday && (expired || overCap))
            {
                try
                {
                    file.Delete();
                    deleted++;
                    continue;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errorCode = ex.GetType().Name;
                }
            }

            kept += file.Length;
        }

        return new LogCleanupResult(deleted, kept, errorCode);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _closed = true;
        }
    }

    private static DateTime? ParseDate(string fileName)
    {
        var stem = fileName[Prefix.Length..^Extension.Length];
        return DateTime.TryParseExact(stem, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    }

    private byte[] Serialize(LogEvent e, DateTimeOffset now)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("timestamp", now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture));
            writer.WriteString("level", e.Level.ToString().ToLowerInvariant());
            writer.WriteString("category", e.Category);
            writer.WriteString("eventId", e.EventId);
            writer.WriteString("sessionId", SessionId);
            WriteOptional(writer, "commandId", e.CommandId);
            if (e.DocumentId is int documentId)
            {
                writer.WriteNumber("documentId", documentId);
            }

            WriteOptional(writer, "route", e.Route);
            WriteOptional(writer, "result", e.Result);
            if (e.DurationMs is long duration)
            {
                writer.WriteNumber("durationMs", duration);
            }

            WriteOptional(writer, "errorCode", e.ErrorCode);
            if (e.Data is { Count: > 0 })
            {
                writer.WriteStartObject("data");
                foreach (var (key, value) in e.Data)
                {
                    WriteValue(writer, key, value);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        buffer.WriteByte((byte)'\n');
        return buffer.ToArray();
    }

    private static void WriteOptional(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is not null)
        {
            writer.WriteString(name, value);
        }
    }

    private static void WriteValue(Utf8JsonWriter writer, string key, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNull(key);
                break;
            case bool b:
                writer.WriteBoolean(key, b);
                break;
            case int i:
                writer.WriteNumber(key, i);
                break;
            case long l:
                writer.WriteNumber(key, l);
                break;
            case double d:
                writer.WriteNumber(key, d);
                break;
            case IEnumerable<string> list:
                writer.WriteStartArray(key);
                foreach (var item in list)
                {
                    writer.WriteStringValue(item);
                }

                writer.WriteEndArray();
                break;
            default:
                writer.WriteString(key, Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
    }
}

public sealed record LogCleanupResult(int DeletedFiles, long RemainingBytes, string? ErrorCode);
