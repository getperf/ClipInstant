using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Workspace;

namespace ClipInstant.Application.Settings;

public enum LanguageSetting
{
    Auto,
    Ja,
    En,
}

public enum ThemeSetting
{
    System,
    Light,
    Dark,
}

/// <summary>一覧の縮小画像の大きさ（L1）。</summary>
public enum ThumbnailSize
{
    Small,
    Medium,
    Large,
    ExtraLarge,
}

/// <summary>終了時の一覧を次回の起動に戻すか（一覧の保持、2026-11-15）。既定はオフ。</summary>
public enum RestoreSessionSetting
{
    Off,
    On,
}

public enum DiagnosticLogLevel
{
    Info,
    Debug,
}

/// <summary>利用者単位で保存するアプリ設定。画像・一時注釈・製品パラメータは含めない（一覧の保持は別の置き場所）。</summary>
public sealed record AppSettings(LanguageSetting Language, ThemeSetting Theme, DiagnosticLogLevel LogLevel)
{
    public static AppSettings Default { get; } = new(LanguageSetting.Auto, ThemeSetting.System, DiagnosticLogLevel.Info);

    /// <summary>注釈ツールの最後の書式（2026-10-17利用者決定で保存）。設定画面には出さない。</summary>
    public AnnotationDefaults Annotation { get; init; } = AnnotationDefaults.Default;

    /// <summary>開く・保存のダイアログの既定値（2026-10-20利用者決定で保存）。設定画面には出さない。</summary>
    public FileDialogDefaults Files { get; init; } = FileDialogDefaults.Default;

    /// <summary>一覧の縮小画像の大きさ（L1）。設定画面と一覧のズーム操作で変える。</summary>
    public ThumbnailSize ListThumbnailSize { get; init; } = ThumbnailSize.Medium;

    /// <summary>終了時の一覧を次回の起動に戻すか（2026-11-15）。設定画面の一般で変える。</summary>
    public RestoreSessionSetting RestoreSession { get; init; } = RestoreSessionSetting.Off;
}

/// <summary>
/// 最後に使ったフォルダ（開く・保存で共用、なければピクチャ）、最後の保存形式、一括保存の基本名。
/// </summary>
public sealed record FileDialogDefaults(string? Folder, ImageFileFormat Format, string BaseName)
{
    public const string DefaultBaseName = "image";
    public static FileDialogDefaults Default { get; } = new(null, ImageFileFormat.Png, DefaultBaseName);

    /// <summary>基本名に使える名前か（空・ファイル名に使えない文字・パス区切りを含まない）。</summary>
    public static bool IsValidBaseName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.Trim() == name;
}

/// <summary>保存形式・ログで使う言語非依存の値。</summary>
public static class SettingsValues
{
    public static string ToValue(LanguageSetting value) => value switch
    {
        LanguageSetting.Ja => "ja",
        LanguageSetting.En => "en",
        _ => "auto",
    };

    public static string ToValue(ThemeSetting value) => value switch
    {
        ThemeSetting.Light => "light",
        ThemeSetting.Dark => "dark",
        _ => "system",
    };

    public static string ToValue(DiagnosticLogLevel value) => value == DiagnosticLogLevel.Debug ? "debug" : "info";

    public static string ToValue(ThumbnailSize value) => value switch
    {
        ThumbnailSize.Small => "small",
        ThumbnailSize.Large => "large",
        ThumbnailSize.ExtraLarge => "extraLarge",
        _ => "medium",
    };

    public static string ToValue(RestoreSessionSetting value) => value == RestoreSessionSetting.On ? "on" : "off";

    public static RestoreSessionSetting? ParseRestoreSession(string? value) => value switch
    {
        "off" => RestoreSessionSetting.Off,
        "on" => RestoreSessionSetting.On,
        _ => null,
    };

    public static ThumbnailSize? ParseThumbnailSize(string? value) => value switch
    {
        "small" => ThumbnailSize.Small,
        "medium" => ThumbnailSize.Medium,
        "large" => ThumbnailSize.Large,
        "extraLarge" => ThumbnailSize.ExtraLarge,
        _ => null,
    };

    public static LanguageSetting? ParseLanguage(string? value) => value switch
    {
        "auto" => LanguageSetting.Auto,
        "ja" => LanguageSetting.Ja,
        "en" => LanguageSetting.En,
        _ => null,
    };

    public static ThemeSetting? ParseTheme(string? value) => value switch
    {
        "system" => ThemeSetting.System,
        "light" => ThemeSetting.Light,
        "dark" => ThemeSetting.Dark,
        _ => null,
    };

    public static DiagnosticLogLevel? ParseLogLevel(string? value) => value switch
    {
        "info" => DiagnosticLogLevel.Info,
        "debug" => DiagnosticLogLevel.Debug,
        _ => null,
    };
}

/// <summary>設定値から実際の表示言語・配色を解決する。autoやsystemを解決済みの値へ書き換えない。</summary>
public static class DisplayResolution
{
    public const string Japanese = "ja";
    public const string English = "en";

    /// <param name="windowsUiCultureName">Windows表示言語のカルチャ名（例: ja-JP）。</param>
    public static string ResolveLanguage(LanguageSetting setting, string windowsUiCultureName) => setting switch
    {
        LanguageSetting.Ja => Japanese,
        LanguageSetting.En => English,
        _ => PrimaryLanguage(windowsUiCultureName) == Japanese ? Japanese : English,
    };

    public static bool ResolveDark(ThemeSetting setting, bool systemUsesLightTheme) => setting switch
    {
        ThemeSetting.Light => false,
        ThemeSetting.Dark => true,
        _ => !systemUsesLightTheme,
    };

    private static string PrimaryLanguage(string cultureName)
    {
        var dash = cultureName.IndexOf('-');
        var primary = dash < 0 ? cultureName : cultureName[..dash];
        return primary.ToLowerInvariant();
    }
}
