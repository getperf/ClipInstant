namespace ClipInstant.Infrastructure.Configuration;

internal static class DataDirectoryMigration
{
    /// <summary>新設定が無い場合のみ旧設定を複製。失敗時は旧ディレクトリを使い設定喪失を避ける。</summary>
    public static string Resolve(string localAppData, out string outcome)
    {
        var current = Path.Combine(localAppData, "ClipInstant");
        var legacy = Path.Combine(localAppData, "ImageTouch");
        var destination = Path.Combine(current, "settings.json");
        var source = Path.Combine(legacy, "settings.json");
        outcome = "notNeeded";
        if (File.Exists(destination) || !File.Exists(source)) return current;
        var temporary = destination + ".migration-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(current);
            File.Copy(source, temporary, overwrite: false);
            File.Move(temporary, destination, overwrite: false);
            outcome = "copied";
            return current;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (File.Exists(destination)) { outcome = "currentExists"; return current; }
            outcome = "legacyFallback";
            return legacy;
        }
        finally
        {
            try { File.Delete(temporary); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}