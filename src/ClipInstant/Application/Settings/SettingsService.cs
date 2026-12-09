using ClipInstant.Application.Ports;

namespace ClipInstant.Application.Settings;

/// <summary>設定値の保持・変更通知・保存の調整。保存できなくても適用中の値を戻さない。</summary>
public sealed class SettingsService
{
    private readonly ISettingsStore _store;
    private readonly IAppLog _log;

    public SettingsService(ISettingsStore store, IAppLog log, SettingsLoadResult loaded)
    {
        _store = store;
        _log = log;
        LoadResult = loaded;
        Current = loaded.Settings;
        CanSave = loaded.CanSave;
    }

    public AppSettings Current { get; private set; }

    public SettingsLoadResult LoadResult { get; }

    public bool CanSave { get; }

    public bool HasUnsavedChanges { get; private set; }

    public SettingsPersistOutcome? LastPersistOutcome { get; private set; }

    public event EventHandler<SettingsChangedEventArgs>? Changed;

    public event EventHandler<SettingsPersistOutcome>? Persisted;

    public SettingsPersistOutcome Update(AppSettings next)
    {
        if (next == Current)
        {
            return SettingsPersistOutcome.Unchanged;
        }

        var previous = Current;
        Current = next;
        HasUnsavedChanges = true;
        _log.Write(new LogEvent(LogLevel.Info, "settings", "settings.change")
        {
            Result = "success",
            Data = ChangedFields(previous, next),
        });
        Changed?.Invoke(this, new SettingsChangedEventArgs(previous, next));
        return Persist("change");
    }

    /// <summary>終了時に未保存の変更があれば1回だけ再試行する。</summary>
    public SettingsPersistOutcome FlushOnExit() =>
        HasUnsavedChanges ? Persist("exit") : SettingsPersistOutcome.Unchanged;

    private SettingsPersistOutcome Persist(string trigger)
    {
        SettingsPersistOutcome outcome;
        if (!CanSave)
        {
            _log.Write(new LogEvent(LogLevel.Warning, "settings", "settings.save")
            {
                Result = "rejected",
                ErrorCode = "readOnly." + LoadResult.Status,
                Data = new Dictionary<string, object?> { ["trigger"] = trigger },
            });
            outcome = SettingsPersistOutcome.NotSavedReadOnly;
        }
        else
        {
            var result = _store.Save(Current);
            if (result.Success)
            {
                HasUnsavedChanges = false;
            }

            outcome = result.Success ? SettingsPersistOutcome.Saved : SettingsPersistOutcome.SaveFailed;
            _log.Write(new LogEvent(result.Success ? LogLevel.Info : LogLevel.Warning, "settings", "settings.save")
            {
                Result = result.Success ? "success" : "failure",
                ErrorCode = result.ErrorCode,
                Data = new Dictionary<string, object?> { ["trigger"] = trigger },
            });
        }

        LastPersistOutcome = outcome;
        Persisted?.Invoke(this, outcome);
        return outcome;
    }

    private static Dictionary<string, object?> ChangedFields(AppSettings previous, AppSettings next)
    {
        var data = new Dictionary<string, object?>();
        if (previous.Language != next.Language)
        {
            data["language"] = SettingsValues.ToValue(next.Language);
        }

        if (previous.Theme != next.Theme)
        {
            data["theme"] = SettingsValues.ToValue(next.Theme);
        }

        if (previous.LogLevel != next.LogLevel)
        {
            data["logLevel"] = SettingsValues.ToValue(next.LogLevel);
        }

        if (!previous.Annotation.Equals(next.Annotation))
        {
            data["annotationDefaults"] = "changed";
        }

        if (previous.ListThumbnailSize != next.ListThumbnailSize)
        {
            data["listThumbnailSize"] = SettingsValues.ToValue(next.ListThumbnailSize);
        }

        if (previous.RestoreSession != next.RestoreSession)
        {
            data["restoreSession"] = SettingsValues.ToValue(next.RestoreSession);
        }

        // フォルダのパスはログへ出さない。
        if (previous.Files != next.Files)
        {
            data["fileDialogs"] = "changed";
        }

        return data;
    }
}

public sealed record SettingsChangedEventArgs(AppSettings Previous, AppSettings Current);
