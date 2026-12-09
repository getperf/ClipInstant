using System.Globalization;
using System.Text.Json;
using ClipInstant.Application.Commands;
using ClipInstant.Application.Ports;
using ClipInstant.Application.Settings;

namespace ClipInstant.Presentation.Localization;

/// <summary>
/// 埋め込みJSONの翻訳資源から表示文字列を引く。欠落時は英語、英語にもなければキー名を表示しDebugログへ残す。
/// スレッドのカルチャは変更しない（数値書式・注釈入力言語をUI言語と分ける）。
/// </summary>
public sealed class Localizer
{
    public static readonly IReadOnlyList<string> SupportedLanguages = [DisplayResolution.Japanese, DisplayResolution.English];

    private readonly IAppLog _log;
    private readonly IReadOnlyDictionary<string, string> _english;
    private readonly HashSet<string> _reportedMissing = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, string> _current;

    public Localizer(IAppLog log, string language)
    {
        _log = log;
        _english = LoadResource(DisplayResolution.English);
        _current = _english;
        Language = SupportedLanguages.Contains(language) ? language : DisplayResolution.English;
        if (Language != DisplayResolution.English)
        {
            _current = LoadResource(Language);
        }
    }

    public string Language { get; private set; }

    public event EventHandler? LanguageChanged;

    public static IReadOnlyDictionary<string, string> LoadResource(string language)
    {
        var assembly = typeof(Localizer).Assembly;
        using var stream = assembly.GetManifestResourceStream($"ClipInstant.Strings.{language}.json")
            ?? throw new InvalidOperationException($"Missing string resource: {language}");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidOperationException($"Empty string resource: {language}");
    }

    /// <summary>メニュー用のアクセラレータ表記（&amp;X、(&amp;X)）を除いた表示文字列。</summary>
    public static string StripMnemonic(string text)
    {
        var withoutSuffix = System.Text.RegularExpressions.Regex.Replace(text, @"\(&.\)", string.Empty);
        return withoutSuffix.Replace("&&", "\u0001").Replace("&", string.Empty).Replace("\u0001", "&").Replace("...", string.Empty).Trim();
    }

    public void SetLanguage(string language)
    {
        var next = SupportedLanguages.Contains(language) ? language : DisplayResolution.English;
        if (next == Language)
        {
            return;
        }

        _current = next == DisplayResolution.English ? _english : LoadResource(next);
        Language = next;
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public string T(string key)
    {
        if (_current.TryGetValue(key, out var text))
        {
            return text;
        }

        ReportMissing(key);
        return _english.TryGetValue(key, out var fallback) ? fallback : key;
    }

    /// <summary>文全体を翻訳し、引数をプレースホルダーへ入れる。TextRef引数は翻訳してから入れる。</summary>
    public string T(string key, IReadOnlyList<object>? args)
    {
        var format = T(key);
        if (args is null || args.Count == 0)
        {
            return format;
        }

        var resolved = args.Select(a => a is TextRef r ? StripMnemonic(T(r.Key)) : a).ToArray();
        try
        {
            return string.Format(CultureInfo.InvariantCulture, format, resolved);
        }
        catch (FormatException)
        {
            _log.Write(new LogEvent(LogLevel.Warning, "diag", "i18n.formatMismatch") { ErrorCode = key });
            return format;
        }
    }

    public string Plain(string key) => StripMnemonic(T(key));

    private void ReportMissing(string key)
    {
        if (_reportedMissing.Add(Language + ":" + key))
        {
            _log.Write(new LogEvent(LogLevel.Debug, "diag", "i18n.missingKey")
            {
                ErrorCode = key,
                Data = new Dictionary<string, object?> { ["language"] = Language },
            });
        }
    }
}
