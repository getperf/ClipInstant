using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using ClipInstant.Application.Commands;
using ClipInstant.Application.Editing;
using ClipInstant.Application.Files;
using ClipInstant.Application.Memory;
using ClipInstant.Application.Ports;
using ClipInstant.Application.Session;
using ClipInstant.Application.Settings;
using ClipInstant.Application.Workspace;
using ClipInstant.Infrastructure.Configuration;
using ClipInstant.Infrastructure.Clipboard;
using ClipInstant.Infrastructure.Imaging;
using ClipInstant.Infrastructure.Logging;
using ClipInstant.Infrastructure.Session;
using ClipInstant.Infrastructure.Windows;
using ClipInstant.Presentation.Localization;
using ClipInstant.Presentation.Shell;
using ClipInstant.Presentation.Theming;
using WinFormsApp = System.Windows.Forms.Application;

namespace ClipInstant.Bootstrap;

/// <summary>
/// 起動: 設定読込→ログ開始（読込結果を記録）→古いログ整理→言語・テーマ解決→画面作成→実行。
/// 終了: 未保存設定の再試行→画面・資源の解放→終了ログ→ログを閉じる。
/// </summary>
public static class AppHost
{
    public static int Run(string[] args)
    {
        var options = StartupOptions.Parse(args);
        var uptime = Stopwatch.StartNew();
        WinFormsApp.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        ApplicationConfiguration.Initialize();

        var migration = "overridden";
        var dataDirectory = options.DataDirectory
            ?? DataDirectoryMigration.Resolve(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), out migration);
        var logDirectory = Path.Combine(dataDirectory, "logs");
        var version = typeof(AppHost).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

        // 1. 設定読込。結果はログ開始後に記録する。
        var store = new JsonSettingsStore(dataDirectory);
        var loaded = store.Load();

        // 2. ログ開始。
        using var log = new JsonlFileLog(logDirectory, JsonlFileLog.NewSessionId(), ToLogLevel(loaded.Settings.LogLevel));
        var uiCulture = CultureInfo.CurrentUICulture.Name;
        log.Write(new LogEvent(LogLevel.Info, "app", "app.start")
        {
            Result = "success",
            Data = new Dictionary<string, object?>
            {
                ["version"] = version,
                ["runtime"] = Environment.Version.ToString(),
                ["osVersion"] = Environment.OSVersion.Version.ToString(),
                ["uiCulture"] = uiCulture,
                ["dataDirectoryOverridden"] = options.DataDirectory is not null,
            },
        });
        log.Write(new LogEvent(LogLevel.Info, "settings", "settings.migration") { Result = migration == "legacyFallback" ? "failure" : "success", Data = new Dictionary<string, object?> { ["status"] = migration }, });
        LogSettingsLoad(log, loaded);
        LogCleanup(log, log.Cleanup());

        var exitCode = 0;
        MainForm? form = null;
        Localizer? localizer = null;
        var exitReason = "user";
        try
        {
            // 3. 言語・テーマ解決。
            var settings = new SettingsService(store, log, loaded);
            localizer = new Localizer(log, DisplayResolution.ResolveLanguage(settings.Current.Language, uiCulture));
            using var themeSource = new SystemThemeSource();
            var theme = new ThemeManager(themeSource, settings.Current.Theme);
            log.Write(new LogEvent(LogLevel.Info, "app", "display.resolve")
            {
                Result = "success",
                Data = new Dictionary<string, object?>
                {
                    ["language"] = localizer.Language,
                    ["dark"] = theme.Palette.IsDark,
                },
            });
            var text = localizer;
            ConnectSettings(settings, log, text, theme, uiCulture);

            var dispatcher = new CommandDispatcher(log);
            var workspace = new WorkspaceService();
            workspace.Register(dispatcher);
            BitmapImageStore? imageStore = null;
            var memory = new MemoryAdmissionService(new WindowsMemorySource(), log, () => imageStore?.Bytes ?? 0);
            using var images = imageStore = new BitmapImageStore(memory: memory);
            dispatcher.Executed += (_, _) => memory.Observe();
            using var editing = new ImageEditingCommands(workspace, new WindowsClipboardImages(memory), images);
            editing.Register(dispatcher);

            // 4. 画面作成・実行。
            WinFormsApp.ThreadException += (_, e) =>
            {
                exitCode = 1;
                ReportCrash(log, e.Exception, text, options.Unattended, terminating: false);
                if (form is { IsDisposed: false })
                {
                    form.RequestClose("crash");
                }
                else
                {
                    WinFormsApp.Exit();
                }
            };
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                ReportCrash(log, e.ExceptionObject as Exception, null, unattended: true, terminating: e.IsTerminating);
                log.Dispose();
            };

            var imageFiles = new WindowsImageFiles(memory: memory);
            var files = new ImageFileService(workspace, editing, imageFiles, log);
            files.ConnectPaste();
            // 前回の終了で消せなかったドラッグ用の一時ファイルを消す（暫定L3）。
            files.ClearDragFiles();
            // 一覧の保持（2026-11-15）。--data-dirの指定時はその下に置き、利用者の保持に触れない。
            using var sessionStore = options.DataDirectory is { } overridden ? TempSessionStore.Under(overridden) : TempSessionStore.ForTemp();
            var session = new SessionService(workspace, editing, images, imageFiles, sessionStore, settings, log);
            session.Start();
            var context = new ShellContext(dispatcher, workspace, settings, localizer, theme, log, new ExplorerFolderLauncher(), dataDirectory, logDirectory, version, images.FindBitmap,
                editing, new AnnotationPainter(), files, new WinFormsFileDialogs(localizer), session);
            form = new MainForm(context);
            var shownForm = form;
            form.Shown += (_, _) =>
            {
                shownForm.ShowStartupNotices();
                if (options.AutoExitMs is int delay)
                {
                    var timer = new System.Windows.Forms.Timer { Interval = Math.Max(1, delay) };
                    timer.Tick += (_, _) =>
                    {
                        timer.Dispose();
                        shownForm.RequestClose("autoExit");
                    };
                    timer.Start();
                }

                if (options.SimulateCrash)
                {
                    shownForm.BeginInvoke(() => throw new InvalidOperationException("Simulated crash for verification."));
                }
            };

            WinFormsApp.Run(form);
            exitReason = form.ExitReason;

            // 終了処理。
            settings.FlushOnExit();
            // 異常終了では確定せず、最後に保存した状態を残す。
            if (exitCode == 0) session.FlushOnExit();
            form.Dispose();
            files.ClearDragFiles();
            theme.StopObserving();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            exitCode = 1;
            exitReason = "crash";
            ReportCrash(log, ex, localizer, options.Unattended, terminating: false);
            form?.Dispose();
        }

        log.Write(new LogEvent(exitCode == 0 ? LogLevel.Info : LogLevel.Error, "app", "app.exit")
        {
            Result = exitCode == 0 ? "success" : "failure",
            DurationMs = uptime.ElapsedMilliseconds,
            Data = new Dictionary<string, object?> { ["reason"] = exitReason, ["exitCode"] = exitCode },
        });
        return exitCode;
    }

    /// <summary>設定変更をログレベル・表示言語・テーマへ即時反映する。</summary>
    internal static void ConnectSettings(SettingsService settings, IAppLog log, Localizer text, ThemeManager theme, string uiCulture)
    {
        settings.Changed += (_, e) =>
        {
            log.MinimumLevel = ToLogLevel(e.Current.LogLevel);
            text.SetLanguage(DisplayResolution.ResolveLanguage(e.Current.Language, uiCulture));
            theme.SetSetting(e.Current.Theme);
        };
    }

    private static LogLevel ToLogLevel(DiagnosticLogLevel level) => level == DiagnosticLogLevel.Debug ? LogLevel.Debug : LogLevel.Info;

    private static void LogSettingsLoad(IAppLog log, SettingsLoadResult loaded)
    {
        var level = loaded.Status switch
        {
            SettingsLoadStatus.Ok or SettingsLoadStatus.Missing => LogLevel.Info,
            _ => LogLevel.Warning,
        };
        log.Write(new LogEvent(level, "settings", "settings.load")
        {
            Result = loaded.Status is SettingsLoadStatus.Ok or SettingsLoadStatus.Missing ? "success" : "rejected",
            ErrorCode = loaded.ErrorCode,
            Data = new Dictionary<string, object?>
            {
                ["status"] = loaded.Status.ToString(),
                ["canSave"] = loaded.CanSave,
                ["invalidKeys"] = loaded.InvalidKeys,
                ["language"] = SettingsValues.ToValue(loaded.Settings.Language),
                ["theme"] = SettingsValues.ToValue(loaded.Settings.Theme),
                ["logLevel"] = SettingsValues.ToValue(loaded.Settings.LogLevel),
            },
        });
    }

    private static void LogCleanup(IAppLog log, LogCleanupResult cleanup)
    {
        var level = cleanup.ErrorCode is not null ? LogLevel.Warning : cleanup.DeletedFiles > 0 ? LogLevel.Info : LogLevel.Debug;
        log.Write(new LogEvent(level, "app", "log.cleanup")
        {
            Result = cleanup.ErrorCode is null ? "success" : "failure",
            ErrorCode = cleanup.ErrorCode,
            Data = new Dictionary<string, object?>
            {
                ["deletedFiles"] = cleanup.DeletedFiles,
                ["remainingBytes"] = cleanup.RemainingBytes,
            },
        });
    }

    /// <summary>例外の型とHRESULTだけを記録する（メッセージにはパス等が入り得るため出さない）。</summary>
    private static void ReportCrash(IAppLog log, Exception? ex, Localizer? text, bool unattended, bool terminating)
    {
        log.Write(new LogEvent(LogLevel.Error, "app", "app.crash")
        {
            Result = "failure",
            ErrorCode = ex?.GetType().FullName ?? "unknown",
            Data = new Dictionary<string, object?>
            {
                ["hresult"] = ex?.HResult ?? 0,
                ["terminating"] = terminating,
            },
        });
        if (!unattended)
        {
            var message = text?.T("crash.message") ?? "An unexpected error occurred and ClipInstant will close.";
            MessageBox.Show(message, "ClipInstant", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

/// <summary>
/// 起動引数。--data-dir は設定・ログの保存先の差替え（内部確認用）、
/// --auto-exit-ms は自動終了、--simulate-crash は異常終了経路の確認に使う。
/// </summary>
internal sealed record StartupOptions(string? DataDirectory, int? AutoExitMs, bool SimulateCrash)
{
    /// <summary>自動終了時はダイアログで止めない。</summary>
    public bool Unattended => AutoExitMs is not null;

    public static StartupOptions Parse(string[] args)
    {
        string? dataDirectory = null;
        int? autoExit = null;
        var simulateCrash = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--data-dir" when i + 1 < args.Length:
                    dataDirectory = Path.GetFullPath(args[++i]);
                    break;
                case "--auto-exit-ms" when i + 1 < args.Length && int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms):
                    autoExit = ms;
                    i++;
                    break;
                case "--simulate-crash":
                    simulateCrash = true;
                    break;
            }
        }

        return new StartupOptions(dataDirectory, autoExit, simulateCrash);
    }
}
