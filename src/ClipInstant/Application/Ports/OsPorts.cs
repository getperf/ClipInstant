using ClipInstant.Application.Settings;

namespace ClipInstant.Application.Ports;

public interface ISettingsStore
{
    SettingsLoadResult Load();

    SettingsSaveResult Save(AppSettings settings);
}

public interface ISystemThemeSource
{
    bool AppsUseLightTheme();

    /// <summary>OSの配色設定が変わった可能性があるときに発生する。UIスレッドとは限らない。</summary>
    event EventHandler? Changed;
}

public interface IFolderLauncher
{
    /// <summary>フォルダをOSのファイル管理画面で開く。成功時null、失敗時はエラー分類を返す。</summary>
    string? Open(string folder);
}
