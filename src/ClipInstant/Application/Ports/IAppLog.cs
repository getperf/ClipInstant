namespace ClipInstant.Application.Ports;

public enum LogLevel
{
    Debug,
    Info,
    Warning,
    Error,
}

/// <summary>一行一イベントの構造化ログ。識別子は言語非依存とし、画素・クリップボード内容・注釈本文・任意パスを入れない。</summary>
public sealed record LogEvent(LogLevel Level, string Category, string EventId)
{
    public string? CommandId { get; init; }
    public int? DocumentId { get; init; }
    public string? Route { get; init; }
    public string? Result { get; init; }
    public long? DurationMs { get; init; }
    public string? ErrorCode { get; init; }
    public IReadOnlyDictionary<string, object?>? Data { get; init; }
}

public interface IAppLog
{
    LogLevel MinimumLevel { get; set; }

    /// <summary>出力不能になった後はtrue。以後の書込みは捨て、失敗をログへ再帰的に書かない。</summary>
    bool IsFailed { get; }

    /// <summary>出力不能になった最初の1回だけ発生する。</summary>
    event EventHandler? OutputFailed;

    void Write(LogEvent logEvent);
}
