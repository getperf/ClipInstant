using System.Text.Json.Nodes;
using ClipInstant.Application.Settings;
using ClipInstant.Infrastructure.Configuration;

namespace ClipInstant.Tests;

public class SettingsStoreTests
{
    private static readonly DateTimeOffset FixedTime = new(2026, 10, 11, 9, 30, 0, TimeSpan.FromHours(9));

    [Fact]
    public void Missing_file_uses_defaults_and_does_not_create_file()
    {
        using var dir = new TempDir();
        var store = new JsonSettingsStore(dir.Path);

        var result = store.Load();

        Assert.Equal(SettingsLoadStatus.Missing, result.Status);
        Assert.Equal(AppSettings.Default, result.Settings);
        Assert.True(result.CanSave);
        Assert.False(File.Exists(store.SettingsPath));
    }

    [Fact]
    public void Valid_file_round_trips_and_auto_is_not_rewritten()
    {
        using var dir = new TempDir();
        var store = new JsonSettingsStore(dir.Path);
        var settings = new AppSettings(LanguageSetting.Auto, ThemeSetting.Dark, DiagnosticLogLevel.Debug);

        Assert.True(store.Save(settings).Success);
        var result = new JsonSettingsStore(dir.Path).Load();

        Assert.Equal(SettingsLoadStatus.Ok, result.Status);
        Assert.Equal(settings, result.Settings);
        var json = JsonNode.Parse(File.ReadAllText(store.SettingsPath))!;
        Assert.Equal("auto", (string?)json["language"]);
        Assert.Equal(1, (int?)json["schemaVersion"]);
        Assert.False(File.Exists(store.TempPath));
    }

    [Fact]
    public void Invalid_values_fall_back_per_item()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("settings.json"), """{ "schemaVersion": 1, "language": "fr", "theme": "dark", "logLevel": 3 }""");

        var result = new JsonSettingsStore(dir.Path).Load();

        Assert.Equal(SettingsLoadStatus.InvalidValues, result.Status);
        Assert.Equal(LanguageSetting.Auto, result.Settings.Language);
        Assert.Equal(ThemeSetting.Dark, result.Settings.Theme);
        Assert.Equal(DiagnosticLogLevel.Info, result.Settings.LogLevel);
        Assert.Equal(["language", "logLevel"], result.InvalidKeys);
        Assert.True(result.CanSave);
    }

    [Fact]
    public void Missing_schema_version_is_reported_as_invalid()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("settings.json"), """{ "language": "ja" }""");

        var result = new JsonSettingsStore(dir.Path).Load();

        Assert.Equal(SettingsLoadStatus.InvalidValues, result.Status);
        Assert.Equal(LanguageSetting.Ja, result.Settings.Language);
        Assert.Contains("schemaVersion", result.InvalidKeys);
    }

    [Fact]
    public void Corrupt_json_is_moved_aside_and_defaults_are_used()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("settings.json"), "{ not json");
        var store = new JsonSettingsStore(dir.Path, () => FixedTime);

        var result = store.Load();

        Assert.Equal(SettingsLoadStatus.CorruptRecovered, result.Status);
        Assert.True(result.CanSave);
        Assert.Equal(AppSettings.Default, result.Settings);
        Assert.False(File.Exists(store.SettingsPath));
        Assert.Equal("{ not json", File.ReadAllText(dir.File("settings.corrupt-20261011093000.json")));
    }

    [Fact]
    public void Corrupt_json_keeps_original_when_backup_fails()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("settings.json"), "[1, 2");
        Directory.CreateDirectory(dir.File("settings.corrupt-20261011093000.json"));
        var store = new JsonSettingsStore(dir.Path, () => FixedTime);

        var result = store.Load();

        Assert.Equal(SettingsLoadStatus.CorruptBackupFailed, result.Status);
        Assert.False(result.CanSave);
        Assert.Equal("[1, 2", File.ReadAllText(store.SettingsPath));
    }

    [Fact]
    public void Non_object_json_is_treated_as_corrupt()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("settings.json"), "42");

        var result = new JsonSettingsStore(dir.Path, () => FixedTime).Load();

        Assert.Equal(SettingsLoadStatus.CorruptRecovered, result.Status);
    }

    [Fact]
    public void Future_version_uses_known_values_and_disables_saving()
    {
        using var dir = new TempDir();
        var original = """{ "schemaVersion": 2, "language": "en", "theme": "light", "newThing": true }""";
        File.WriteAllText(dir.File("settings.json"), original);

        var result = new JsonSettingsStore(dir.Path).Load();

        Assert.Equal(SettingsLoadStatus.FutureVersion, result.Status);
        Assert.False(result.CanSave);
        Assert.Equal(LanguageSetting.En, result.Settings.Language);
        Assert.Equal(ThemeSetting.Light, result.Settings.Theme);
        Assert.Equal(original, File.ReadAllText(dir.File("settings.json")));
    }

    [Fact]
    public void Read_failure_disables_saving()
    {
        using var dir = new TempDir();
        var path = dir.File("settings.json");
        File.WriteAllText(path, """{ "schemaVersion": 1 }""");
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

        var result = new JsonSettingsStore(dir.Path).Load();

        Assert.Equal(SettingsLoadStatus.ReadFailed, result.Status);
        Assert.False(result.CanSave);
        Assert.Equal("IOException", result.ErrorCode);
    }

    [Fact]
    public void Unknown_keys_are_preserved_on_save()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("settings.json"), """{ "schemaVersion": 1, "language": "ja", "window": { "w": 800 } }""");
        var store = new JsonSettingsStore(dir.Path);
        var loaded = store.Load();

        store.Save(loaded.Settings with { Theme = ThemeSetting.Dark });

        var json = JsonNode.Parse(File.ReadAllText(store.SettingsPath))!;
        Assert.Equal(800, (int?)json["window"]?["w"]);
        Assert.Equal("dark", (string?)json["theme"]);
        Assert.Equal("ja", (string?)json["language"]);
    }

    [Fact]
    public void Save_failure_keeps_existing_file()
    {
        using var dir = new TempDir();
        var store = new JsonSettingsStore(dir.Path);
        store.Save(AppSettings.Default with { Language = LanguageSetting.Ja });
        var before = File.ReadAllText(store.SettingsPath);
        Directory.CreateDirectory(store.TempPath);

        var result = store.Save(AppSettings.Default with { Language = LanguageSetting.En });

        Assert.False(result.Success);
        Assert.NotNull(result.ErrorCode);
        Assert.Equal(before, File.ReadAllText(store.SettingsPath));
    }
}
