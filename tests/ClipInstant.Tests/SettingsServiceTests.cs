using ClipInstant.Application.Ports;
using ClipInstant.Application.Settings;

namespace ClipInstant.Tests;

public class SettingsServiceTests
{
    private sealed class FakeStore : ISettingsStore
    {
        public bool Fail { get; set; }

        public List<AppSettings> Saved { get; } = [];

        public SettingsLoadResult Load() => throw new NotSupportedException();

        public SettingsSaveResult Save(AppSettings settings)
        {
            if (Fail)
            {
                return new SettingsSaveResult(false, "IOException");
            }

            Saved.Add(settings);
            return SettingsSaveResult.Ok;
        }
    }

    private static SettingsLoadResult Loaded(bool canSave = true, SettingsLoadStatus status = SettingsLoadStatus.Ok) =>
        new(AppSettings.Default, status, [], canSave);

    [Fact]
    public void Change_is_applied_notified_saved_and_logged()
    {
        var store = new FakeStore();
        var log = new MemoryLog();
        var service = new SettingsService(store, log, Loaded());
        SettingsChangedEventArgs? changed = null;
        service.Changed += (_, e) => changed = e;

        var outcome = service.Update(service.Current with { Language = LanguageSetting.En });

        Assert.Equal(SettingsPersistOutcome.Saved, outcome);
        Assert.Equal(LanguageSetting.En, changed?.Current.Language);
        Assert.Single(store.Saved);
        Assert.False(service.HasUnsavedChanges);
        Assert.Contains(log.Events, e => e.EventId == "settings.change" && (string?)e.Data!["language"] == "en");
        Assert.Contains(log.Events, e => e.EventId == "settings.save" && e.Result == "success");
    }

    [Fact]
    public void Same_value_is_not_saved()
    {
        var store = new FakeStore();
        var service = new SettingsService(store, new MemoryLog(), Loaded());

        Assert.Equal(SettingsPersistOutcome.Unchanged, service.Update(service.Current));
        Assert.Empty(store.Saved);
    }

    [Fact]
    public void Save_failure_keeps_applied_value_and_retries_on_exit()
    {
        var store = new FakeStore { Fail = true };
        var log = new MemoryLog();
        var service = new SettingsService(store, log, Loaded());

        var outcome = service.Update(service.Current with { Theme = ThemeSetting.Dark });

        Assert.Equal(SettingsPersistOutcome.SaveFailed, outcome);
        Assert.Equal(ThemeSetting.Dark, service.Current.Theme);
        Assert.True(service.HasUnsavedChanges);
        Assert.Contains(log.Events, e => e.EventId == "settings.save" && e.Result == "failure" && e.ErrorCode == "IOException");

        store.Fail = false;
        Assert.Equal(SettingsPersistOutcome.Saved, service.FlushOnExit());
        Assert.Equal(ThemeSetting.Dark, store.Saved.Single().Theme);
        Assert.Equal(SettingsPersistOutcome.Unchanged, service.FlushOnExit());
    }

    [Fact]
    public void Read_only_load_never_writes()
    {
        var store = new FakeStore();
        var log = new MemoryLog();
        var service = new SettingsService(store, log, Loaded(canSave: false, SettingsLoadStatus.FutureVersion));

        var outcome = service.Update(service.Current with { Theme = ThemeSetting.Light });

        Assert.Equal(SettingsPersistOutcome.NotSavedReadOnly, outcome);
        Assert.Equal(ThemeSetting.Light, service.Current.Theme);
        Assert.Equal(SettingsPersistOutcome.NotSavedReadOnly, service.FlushOnExit());
        Assert.Empty(store.Saved);
        Assert.Contains(log.Events, e => e.EventId == "settings.save" && e.Result == "rejected" && e.ErrorCode == "readOnly.FutureVersion");
    }
}
