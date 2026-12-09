using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClipInstant.Application.Ports;
using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Workspace;

namespace ClipInstant.Infrastructure.Session;

/// <summary>
/// 一覧の保持の置き場所（2026-11-15）。既定は%TEMP%\ClipInstant\session（目録manifest.jsonと画像IDごとのPNG）と、
/// 共有なしで開いて持つロック%TEMP%\ClipInstant\session.lock（閉じると消える）。
/// </summary>
public sealed partial class TempSessionStore(string folder, string lockPath) : ISessionStore
{
    public const int CurrentSchemaVersion = 1;
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private FileStream? _lock;

    /// <summary>Windowsの一時フォルダの下。</summary>
    public static TempSessionStore ForTemp() => Under(Path.Combine(Path.GetTempPath(), "ClipInstant"));

    /// <summary>指定フォルダの下のsessionとsession.lock（--data-dirの指定時）。</summary>
    public static TempSessionStore Under(string parent) => new(Path.Combine(parent, "session"), Path.Combine(parent, "session.lock"));

    public string Folder { get; } = folder;

    public string ManifestPath => Path.Combine(Folder, "manifest.json");

    public bool TryLock()
    {
        if (_lock is not null) return true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
            _lock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public string ImagePath(string name) => Path.Combine(Folder, name);

    public SessionReadResult Read()
    {
        JsonObject? root;
        try
        {
            if (!File.Exists(ManifestPath)) return new(null);
            root = JsonNode.Parse(File.ReadAllText(ManifestPath, Utf8NoBom)) as JsonObject;
        }
        catch (JsonException)
        {
            return new(null, "session.corrupt");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(null, "session.readFailed");
        }

        if (root is null || root["tabs"] is not JsonArray array) return new(null, "session.corrupt");
        if (Int(root["schemaVersion"]) is not int version || version < 1 || version > CurrentSchemaVersion) return new(null, "session.unsupportedVersion");
        var tabs = new List<SessionTab>();
        var invalid = 0;
        var selected = Int(root["selected"]) ?? 0;
        var selectedTab = 0;
        for (var i = 0; i < array.Count; i++)
        {
            if (ReadTab(array[i] as JsonObject) is { } tab)
            {
                if (i == selected) selectedTab = tabs.Count;
                tabs.Add(tab);
            }
            else
            {
                invalid++;
            }
        }

        return new(new SessionManifest(tabs, selectedTab), null, invalid);
    }

    public string? Write(SessionManifest manifest)
    {
        var root = new JsonObject
        {
            ["schemaVersion"] = CurrentSchemaVersion,
            ["selected"] = manifest.SelectedIndex,
            ["tabs"] = new JsonArray(manifest.Tabs.Select(WriteTab).ToArray<JsonNode?>()),
        };
        var temp = ManifestPath + ".tmp";
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), Utf8NoBom);
            File.Move(temp, ManifestPath, overwrite: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            return "session.writeFailed";
        }
    }

    public void DeleteImagesExcept(IReadOnlySet<string> names)
    {
        foreach (var path in Files("*.png"))
        {
            if (!names.Contains(Path.GetFileName(path))) TryDelete(path);
        }
    }

    public bool Clear()
    {
        var any = false;
        foreach (var path in Files("*"))
        {
            any = true;
            TryDelete(path);
        }

        try
        {
            if (Directory.Exists(Folder) && !Directory.EnumerateFileSystemEntries(Folder).Any()) Directory.Delete(Folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return any;
    }

    public void Dispose()
    {
        _lock?.Dispose();
        _lock = null;
    }

    private string[] Files(string pattern)
    {
        try
        {
            return Directory.Exists(Folder) ? Directory.GetFiles(Folder, pattern) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>画像名は32桁の16進数.png（置き場所の外を指さないため）。</summary>
    [GeneratedRegex("^[0-9a-f]{32}\\.png$", RegexOptions.CultureInvariant)]
    private static partial Regex ImageName();

    private static SessionTab? ReadTab(JsonObject? node)
    {
        if (node is null || Str(node["image"]) is not { } name || !ImageName().IsMatch(name)) return null;
        return new SessionTab(name, ReadAnnotation(node["pending"] as JsonObject), ReadFile(node["file"] as JsonObject));
    }

    private static JsonObject WriteTab(SessionTab tab)
    {
        var node = new JsonObject { ["image"] = tab.ImageName };
        if (tab.Pending is { } pending && WriteAnnotation(pending) is { } annotation) node["pending"] = annotation;
        if (tab.File is { } file)
        {
            node["file"] = new JsonObject
            {
                ["path"] = file.Path,
                ["format"] = ImageFileFormats.ToValue(file.Format),
                ["lastWriteUtc"] = file.LastWriteUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                ["modified"] = file.Modified,
            };
        }

        return node;
    }

    /// <summary>完全パスでない・形式や日時が読めない結び付けは捨てる（画像は戻す）。</summary>
    private static SessionFileBinding? ReadFile(JsonObject? node)
    {
        if (node is null || Str(node["path"]) is not { } path || !Path.IsPathFullyQualified(path)) return null;
        if (ImageFileFormats.Parse(Str(node["format"])) is not { } format) return null;
        if (!DateTime.TryParse(Str(node["lastWriteUtc"]), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var lastWrite)) return null;
        var modified = node["modified"] is JsonValue m && m.TryGetValue<bool>(out var b) ? b : true;
        return new SessionFileBinding(path, format, lastWrite.Kind == DateTimeKind.Local ? lastWrite.ToUniversalTime() : DateTime.SpecifyKind(lastWrite, DateTimeKind.Utc), modified);
    }

    private static JsonObject? WriteAnnotation(Annotation annotation) => annotation switch
    {
        ArrowAnnotation a => new JsonObject
        {
            ["kind"] = "arrow",
            ["fromX"] = a.From.X, ["fromY"] = a.From.Y, ["toX"] = a.To.X, ["toY"] = a.To.Y,
            ["argb"] = a.Style.Argb, ["width"] = a.Style.Width,
        },
        BoxAnnotation b => new JsonObject
        {
            ["kind"] = "box",
            ["left"] = b.Left, ["top"] = b.Top, ["right"] = b.Right, ["bottom"] = b.Bottom,
            ["argb"] = b.Style.Argb, ["width"] = b.Style.Width,
        },
        TextAnnotation t => new JsonObject
        {
            ["kind"] = "text",
            ["text"] = t.Text, ["x"] = t.Position.X, ["y"] = t.Position.Y,
            ["fontFamily"] = t.Style.FontFamily, ["sizePx"] = t.Style.PixelSize, ["argb"] = t.Style.Argb,
            ["background"] = t.Style.BackgroundOn, ["backgroundArgb"] = t.Style.BackgroundArgb,
        },
        _ => null,
    };

    /// <summary>読めない注釈は捨てる（画像は戻す）。書式は範囲へ正規化する。</summary>
    private static Annotation? ReadAnnotation(JsonObject? node)
    {
        if (node is null) return null;
        switch (Str(node["kind"]))
        {
            case "arrow" when Float(node["fromX"]) is float fx && Float(node["fromY"]) is float fy && Float(node["toX"]) is float tx && Float(node["toY"]) is float ty
                && Int(node["argb"]) is int argb && Int(node["width"]) is int width:
                return new ArrowAnnotation(new(fx, fy), new(tx, ty), new ArrowStyle(argb, width).Normalized());
            case "box" when Int(node["left"]) is int l && Int(node["top"]) is int t && Int(node["right"]) is int r && Int(node["bottom"]) is int b
                && Int(node["argb"]) is int argb && Int(node["width"]) is int width:
                return BoxAnnotation.Between(l, t, r, b, new BoxStyle(argb, width).Normalized());
            case "text" when Str(node["text"]) is { Length: > 0 } text && Float(node["x"]) is float x && Float(node["y"]) is float y
                && Int(node["sizePx"]) is int size && Int(node["argb"]) is int argb:
                var background = node["background"] is JsonValue bg && bg.TryGetValue<bool>(out var on) && on;
                return new TextAnnotation(text, new(x, y), new TextStyle(Str(node["fontFamily"]) ?? TextStyle.DefaultFontFamily, size, argb, background, Int(node["backgroundArgb"])).Normalized());
            default:
                return null;
        }
    }

    private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static int? Int(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    private static float? Float(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        if (v.TryGetValue<float>(out var f) && float.IsFinite(f)) return f;
        return v.TryGetValue<double>(out var d) && double.IsFinite(d) ? (float)d : null;
    }
}
