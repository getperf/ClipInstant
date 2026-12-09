namespace ClipInstant.Application.Settings;

public enum SettingsLoadStatus
{
    /// <summary>正常に読めた。</summary>
    Ok,
    /// <summary>ファイルがない。既定値。</summary>
    Missing,
    /// <summary>一部の項目が不正。該当項目だけ既定値。</summary>
    InvalidValues,
    /// <summary>JSONが壊れていたので退避し、既定値で復旧。</summary>
    CorruptRecovered,
    /// <summary>JSONが壊れており退避に失敗。原本を守るため保存しない。</summary>
    CorruptBackupFailed,
    /// <summary>未知の将来版。既知項目だけ使い、保存しない。</summary>
    FutureVersion,
    /// <summary>読込時のIOエラー。既定値で、保存しない。</summary>
    ReadFailed,
}

public sealed record SettingsLoadResult(
    AppSettings Settings,
    SettingsLoadStatus Status,
    IReadOnlyList<string> InvalidKeys,
    bool CanSave,
    string? ErrorCode = null);

public sealed record SettingsSaveResult(bool Success, string? ErrorCode = null)
{
    public static SettingsSaveResult Ok { get; } = new(true);
}

public enum SettingsPersistOutcome
{
    Unchanged,
    Saved,
    /// <summary>読込時の状態により保存を止めている。適用中の値は維持。</summary>
    NotSavedReadOnly,
    /// <summary>保存に失敗。適用中の値は維持し、次の変更時と終了時に再試行。</summary>
    SaveFailed,
}
