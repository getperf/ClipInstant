using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClipInstant.Application.Ports;
using ClipInstant.Application.Settings;
using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Editing;
using ClipInstant.Domain.Workspace;

namespace ClipInstant.Infrastructure.Configuration;

/// <summary>
/// settings.jsonの読込・保存。不存在・不正値・破損・将来版・IO失敗を区別し、原本を不必要に失わない。
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    public const int CurrentSchemaVersion = 1;
    public const string FileName = "settings.json";

    private static readonly string[] KnownKeys = ["schemaVersion", "language", "theme", "logLevel", "annotationDefaults", "fileDialogs", "listThumbnailSize", "restoreSession"];
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Func<DateTimeOffset> _clock;

    /// <summary>読込時の未知キー。保存時に残す。</summary>
    private JsonObject _unknownKeys = [];

    public JsonSettingsStore(string directory, Func<DateTimeOffset>? clock = null)
    {
        Directory = directory;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public string Directory { get; }

    public string SettingsPath => Path.Combine(Directory, FileName);

    public string TempPath => SettingsPath + ".tmp";

    public SettingsLoadResult Load()
    {
        _unknownKeys = [];
        if (!File.Exists(SettingsPath))
        {
            return new SettingsLoadResult(AppSettings.Default, SettingsLoadStatus.Missing, [], CanSave: true);
        }

        string text;
        try
        {
            text = File.ReadAllText(SettingsPath, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SettingsLoadResult(AppSettings.Default, SettingsLoadStatus.ReadFailed, [], CanSave: false, ex.GetType().Name);
        }

        if (TryParseObject(text) is not JsonObject root)
        {
            return RecoverCorrupt();
        }

        var invalid = new List<string>();
        int? version = root["schemaVersion"] is JsonValue v && v.TryGetValue<int>(out var parsed) ? parsed : null;
        var future = version > CurrentSchemaVersion;
        if (version is null or < 1)
        {
            invalid.Add("schemaVersion");
        }

        var settings = new AppSettings(
            ReadValue(root, "language", SettingsValues.ParseLanguage, AppSettings.Default.Language, invalid),
            ReadValue(root, "theme", SettingsValues.ParseTheme, AppSettings.Default.Theme, invalid),
            ReadValue(root, "logLevel", SettingsValues.ParseLogLevel, AppSettings.Default.LogLevel, invalid))
        {
            Annotation = ReadAnnotation(root, invalid),
            Files = ReadFiles(root, invalid),
            ListThumbnailSize = ReadValue(root, "listThumbnailSize", SettingsValues.ParseThumbnailSize, ThumbnailSize.Medium, invalid),
            RestoreSession = ReadValue(root, "restoreSession", SettingsValues.ParseRestoreSession, RestoreSessionSetting.Off, invalid),
        };

        foreach (var (key, value) in root)
        {
            if (!KnownKeys.Contains(key))
            {
                _unknownKeys[key] = value?.DeepClone();
            }
        }

        if (future)
        {
            return new SettingsLoadResult(settings, SettingsLoadStatus.FutureVersion, invalid, CanSave: false, "settings.futureVersion");
        }

        return invalid.Count == 0
            ? new SettingsLoadResult(settings, SettingsLoadStatus.Ok, [], CanSave: true)
            : new SettingsLoadResult(settings, SettingsLoadStatus.InvalidValues, invalid, CanSave: true);
    }

    public SettingsSaveResult Save(AppSettings settings)
    {
        var root = new JsonObject
        {
            ["schemaVersion"] = CurrentSchemaVersion,
            ["language"] = SettingsValues.ToValue(settings.Language),
            ["theme"] = SettingsValues.ToValue(settings.Theme),
            ["logLevel"] = SettingsValues.ToValue(settings.LogLevel),
            ["annotationDefaults"] = WriteAnnotation(settings.Annotation),
            ["fileDialogs"] = WriteFiles(settings.Files),
            ["listThumbnailSize"] = SettingsValues.ToValue(settings.ListThumbnailSize),
            ["restoreSession"] = SettingsValues.ToValue(settings.RestoreSession),
        };
        foreach (var (key, value) in _unknownKeys)
        {
            root[key] = value?.DeepClone();
        }

        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(TempPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), Utf8NoBom);
            File.Move(TempPath, SettingsPath, overwrite: true);
            return SettingsSaveResult.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteTemp();
            return new SettingsSaveResult(false, ex.GetType().Name);
        }
    }

    private SettingsLoadResult RecoverCorrupt()
    {
        var backup = Path.Combine(Directory, $"settings.corrupt-{_clock():yyyyMMddHHmmss}.json");
        try
        {
            File.Move(SettingsPath, backup, overwrite: false);
            return new SettingsLoadResult(AppSettings.Default, SettingsLoadStatus.CorruptRecovered, [], CanSave: true, "settings.corrupt");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SettingsLoadResult(AppSettings.Default, SettingsLoadStatus.CorruptBackupFailed, [], CanSave: false, "settings.corrupt." + ex.GetType().Name);
        }
    }

    private static JsonObject? TryParseObject(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static T ReadValue<T>(JsonObject root, string key, Func<string?, T?> parse, T fallback, List<string> invalid)
        where T : struct
    {
        if (!root.ContainsKey(key))
        {
            return fallback;
        }

        string? text = root[key] is JsonValue value && value.TryGetValue<string>(out var s) ? s : null;
        if (parse(text) is T parsed)
        {
            return parsed;
        }

        invalid.Add(key);
        return fallback;
    }

    /// <summary>
    /// 注釈の書式（2026-10-17）。節がなければ既定値。不正な項目だけ既定値へ戻しinvalidへ「annotationDefaults.…」で記録する。
    /// フォント名はインストールの有無を問わず保持する（ない場合の代替は描画側）。
    /// </summary>
    private static AnnotationDefaults ReadAnnotation(JsonObject root, List<string> invalid)
    {
        var fallback = AnnotationDefaults.Default;
        if (!root.ContainsKey("annotationDefaults"))
        {
            return fallback;
        }

        if (root["annotationDefaults"] is not JsonObject node)
        {
            invalid.Add("annotationDefaults");
            return fallback;
        }

        var text = node["text"] as JsonObject;
        var arrow = node["arrow"] as JsonObject;
        var t = fallback.Text;
        var a = fallback.Arrow;
        var textStyle = new TextStyle(
            Field(text, "fontFamily", "annotationDefaults.text.fontFamily", v => v.TryGetValue<string>(out var f) && !string.IsNullOrWhiteSpace(f) ? (true, f) : (false, ""), t.FontFamily, invalid),
            Field(text, "sizePx", "annotationDefaults.text.sizePx", v => v.TryGetValue<int>(out var n) && n is >= TextStyle.MinSize and <= TextStyle.MaxSize ? (true, n) : (false, 0), t.PixelSize, invalid),
            Field(text, "color", "annotationDefaults.text.color", v => ParseColor(v) is int c ? (true, c) : (false, 0), t.Argb, invalid),
            true,
            null);
        var background = text?["background"];
        if (background is JsonValue bv && bv.TryGetValue<string>(out var b))
        {
            if (b == "none") textStyle = textStyle with { BackgroundOn = false };
            else if (b == "auto") textStyle = textStyle with { BackgroundOn = true, BackgroundArgb = null };
            else if (ParseColor(bv) is int bg) textStyle = textStyle with { BackgroundOn = true, BackgroundArgb = bg };
            else invalid.Add("annotationDefaults.text.background");
        }
        else if (background is not null)
        {
            invalid.Add("annotationDefaults.text.background");
        }

        var arrowStyle = new ArrowStyle(
            Field(arrow, "color", "annotationDefaults.arrow.color", v => ParseColor(v) is int c ? (true, c) : (false, 0), a.Argb, invalid),
            Field(arrow, "width", "annotationDefaults.arrow.width", v => v.TryGetValue<int>(out var n) && n is >= ArrowStyle.MinWidth and <= ArrowStyle.MaxWidth ? (true, n) : (false, 0), a.Width, invalid));
        var recent = new List<int>();
        if (node["recentColors"] is JsonArray colors)
        {
            foreach (var item in colors)
            {
                if (item is JsonValue cv && ParseColor(cv) is int c) recent.Add(c);
                else { invalid.Add("annotationDefaults.recentColors"); break; }
            }
        }
        else if (node.ContainsKey("recentColors"))
        {
            invalid.Add("annotationDefaults.recentColors");
        }

        var mosaic = node["mosaic"] as JsonObject;
        if (mosaic is null && node.ContainsKey("mosaic"))
        {
            invalid.Add("annotationDefaults.mosaic");
        }

        var block = Field(mosaic, "blockPx", "annotationDefaults.mosaic.blockPx", v => v.TryGetValue<int>(out var n) && n is >= Mosaic.MinBlock and <= Mosaic.MaxBlock ? (true, n) : (false, 0), fallback.MosaicBlock, invalid);
        // 四角（2026-10-22）。節がなければ既定値（それ以前の設定ファイル）。
        var box = node["box"] as JsonObject;
        if (box is null && node.ContainsKey("box"))
        {
            invalid.Add("annotationDefaults.box");
        }

        var x = fallback.Box;
        var boxStyle = new BoxStyle(
            Field(box, "color", "annotationDefaults.box.color", v => ParseColor(v) is int c ? (true, c) : (false, 0), x.Argb, invalid),
            Field(box, "width", "annotationDefaults.box.width", v => v.TryGetValue<int>(out var n) && n is >= BoxStyle.MinWidth and <= BoxStyle.MaxWidth ? (true, n) : (false, 0), x.Width, invalid));
        return new AnnotationDefaults(arrowStyle, textStyle, recent.Distinct().Take(AnnotationDefaults.RecentLimit).ToList()) { MosaicBlock = block, Box = boxStyle };
    }

    /// <summary>開く・保存の既定値（2026-10-20）。節がなければ既定値。フォルダは存在の有無を問わず保持する（ない場合の代替は画面側）。</summary>
    private static FileDialogDefaults ReadFiles(JsonObject root, List<string> invalid)
    {
        var fallback = FileDialogDefaults.Default;
        if (!root.ContainsKey("fileDialogs"))
        {
            return fallback;
        }

        if (root["fileDialogs"] is not JsonObject node)
        {
            invalid.Add("fileDialogs");
            return fallback;
        }

        string? folder = null;
        if (node["folder"] is JsonValue fv && fv.TryGetValue<string>(out var f) && Path.IsPathFullyQualified(f))
        {
            folder = f;
        }
        else if (node.ContainsKey("folder") && node["folder"] is not null)
        {
            invalid.Add("fileDialogs.folder");
        }

        return new FileDialogDefaults(
            folder,
            Field(node, "format", "fileDialogs.format", v => v.TryGetValue<string>(out var s) && ImageFileFormats.Parse(s) is { } p ? (true, p) : (false, default), fallback.Format, invalid),
            Field(node, "baseName", "fileDialogs.baseName", v => v.TryGetValue<string>(out var s) && FileDialogDefaults.IsValidBaseName(s) ? (true, s) : (false, ""), fallback.BaseName, invalid));
    }

    private static JsonObject WriteFiles(FileDialogDefaults files) => new()
    {
        ["folder"] = files.Folder,
        ["format"] = ImageFileFormats.ToValue(files.Format),
        ["baseName"] = files.BaseName,
    };

    private static T Field<T>(JsonObject? parent, string key, string name, Func<JsonValue, (bool Ok, T Value)> parse, T fallback, List<string> invalid)
    {
        if (parent is null || !parent.ContainsKey(key))
        {
            return fallback;
        }

        if (parent[key] is JsonValue value && parse(value) is (true, var parsed))
        {
            return parsed;
        }

        invalid.Add(name);
        return fallback;
    }

    /// <summary>「#RRGGBB」を不透明のARGBへ。</summary>
    private static int? ParseColor(JsonValue value) =>
        value.TryGetValue<string>(out var text) && text.Length == 7 && text[0] == '#'
        && int.TryParse(text.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out var rgb)
            ? rgb | unchecked((int)0xFF000000)
            : null;

    private static string ColorText(int argb) => $"#{argb & 0xFFFFFF:X6}";

    private static JsonObject WriteAnnotation(AnnotationDefaults defaults) => new()
    {
        ["text"] = new JsonObject
        {
            ["fontFamily"] = defaults.Text.FontFamily,
            ["sizePx"] = defaults.Text.PixelSize,
            ["color"] = ColorText(defaults.Text.Argb),
            ["background"] = !defaults.Text.BackgroundOn ? "none" : defaults.Text.BackgroundArgb is int bg ? ColorText(bg) : "auto",
        },
        ["arrow"] = new JsonObject
        {
            ["width"] = defaults.Arrow.Width,
            ["color"] = ColorText(defaults.Arrow.Argb),
        },
        ["box"] = new JsonObject
        {
            ["width"] = defaults.Box.Width,
            ["color"] = ColorText(defaults.Box.Argb),
        },
        ["mosaic"] = new JsonObject
        {
            ["blockPx"] = defaults.MosaicBlock,
        },
        ["recentColors"] = new JsonArray(defaults.RecentColors.Select(c => (JsonNode?)JsonValue.Create(ColorText(c))).ToArray()),
    };

    private void TryDeleteTemp()
    {
        try
        {
            if (File.Exists(TempPath))
            {
                File.Delete(TempPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 一時ファイルの残存は次回保存で上書きされる。原本は変更していない。
        }
    }
}
