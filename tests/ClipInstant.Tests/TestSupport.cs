using System.Runtime.ExceptionServices;
using ClipInstant.Application.Ports;

namespace ClipInstant.Tests;

internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ClipInstant.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            foreach (var file in new DirectoryInfo(Path).GetFiles("*", SearchOption.AllDirectories))
            {
                file.Attributes = FileAttributes.Normal;
            }

            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

internal sealed class MemoryLog : IAppLog
{
    public List<LogEvent> Events { get; } = [];

    public LogLevel MinimumLevel { get; set; } = LogLevel.Debug;

    public bool IsFailed => false;

    public event EventHandler? OutputFailed
    {
        add { }
        remove { }
    }

    public void Write(LogEvent logEvent)
    {
        if (logEvent.Level >= MinimumLevel)
        {
            Events.Add(logEvent);
        }
    }
}

internal sealed class FakeThemeSource : ISystemThemeSource
{
    public bool Light { get; set; } = true;

    public event EventHandler? Changed;

    public bool AppsUseLightTheme() => Light;

    public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}

internal sealed class FakeFolderLauncher : IFolderLauncher
{
    public List<string> Opened { get; } = [];

    public string? Open(string folder)
    {
        Opened.Add(folder);
        return null;
    }
}

internal static class Sta
{
    /// <summary>WinFormsの部品をSTAスレッドで扱う。</summary>
    public static void Run(Action action)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
    }
}
