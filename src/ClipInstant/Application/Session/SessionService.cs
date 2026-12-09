using ClipInstant.Application.Commands;
using ClipInstant.Application.Editing;
using ClipInstant.Application.Ports;
using ClipInstant.Application.Settings;
using ClipInstant.Application.Workspace;
using ClipInstant.Domain.Workspace;

namespace ClipInstant.Application.Session;

/// <summary>
/// 一覧の保持（2026-11-15）。設定がオンでロックを持つときだけ、画像のあるタブの並び・現在画像・一時注釈・結び付け・選択を置き場所へ書き、
/// 次の起動で一覧に戻す。履歴・表示状態・入力中の文字は残さない。保存・復元は編集状態を変えない（復元はタブを加えるだけ）。
/// </summary>
public sealed class SessionService
{
    /// <summary>変更から保存までの間隔（暫定K1）。</summary>
    public const int SaveDelayMs = 2000;

    private readonly WorkspaceService _workspace;
    private readonly ImageEditingCommands _editing;
    private readonly IImageStore _images;
    private readonly IImageFiles _files;
    private readonly ISessionStore _store;
    private readonly SettingsService _settings;
    private readonly IAppLog _log;
    /// <summary>置き場所に書いた画像（画像ID→ファイル名）。復元した画像は前回のファイル名のまま使う。</summary>
    private readonly Dictionary<Guid, string> _written = [];
    private bool _dirty;
    private bool _failureNotified;

    public SessionService(WorkspaceService workspace, ImageEditingCommands editing, IImageStore images, IImageFiles files, ISessionStore store, SettingsService settings, IAppLog log)
    {
        _workspace = workspace;
        _editing = editing;
        _images = images;
        _files = files;
        _store = store;
        _settings = settings;
        _log = log;
    }

    /// <summary>ロックを持ち、保存・削除してよいか。</summary>
    public bool IsOwner { get; private set; }

    public bool Enabled => _settings.Current.RestoreSession == RestoreSessionSetting.On;

    /// <summary>保存していない変更がある。</summary>
    public bool IsDirty => _dirty;

    /// <summary>保存の要求（画面が少し遅らせてSaveを呼ぶ）。</summary>
    public event EventHandler? Dirty;

    /// <summary>起動後に出す通知（保存の失敗）。</summary>
    public event EventHandler<CommandResult>? Notice;

    /// <summary>起動時の通知（復元の結果、ロックを持てないこと）。</summary>
    public CommandResult? StartupNotice { get; private set; }

    /// <summary>起動時: ロックを取り、オンなら前回の一覧を戻す。オフなら残りを消す。</summary>
    public void Start()
    {
        IsOwner = _store.TryLock();
        if (!IsOwner)
        {
            _log.Write(new LogEvent(LogLevel.Info, "session", "session.lock") { Result = "rejected", ErrorCode = "session.locked" });
            if (Enabled) StartupNotice = CommandResult.Success("status.session.notOwner");
            return;
        }

        if (Enabled) Restore();
        else Clear("startupDisabled");

        _workspace.Changed += (_, _) => MarkDirty();
        _editing.PendingChanged += (_, _) => MarkDirty();
        _settings.Changed += OnSettingsChanged;
    }

    /// <summary>保存する。変更がなければ何もしない。triggerはchange / exit。</summary>
    public void Save(string trigger)
    {
        if (!IsOwner || !Enabled || !_dirty) return;
        var model = _workspace.Model;
        var tabs = model.Tabs.Where(t => t.Image is not null).ToList();
        if (tabs.Count == 0)
        {
            Clear("empty");
            _dirty = false;
            return;
        }

        var error = _files.CreateFolder(_store.Folder);
        var entries = new List<SessionTab>();
        var added = 0;
        foreach (var tab in tabs)
        {
            if (error is not null) break;
            var image = tab.Image!.Id;
            if (!_written.TryGetValue(image, out var name))
            {
                name = image.ToString("N") + ".png";
                if (_images.Find(image) is not { } pixels) { error = "session.imageMissing"; break; }
                var written = _files.Write(_store.ImagePath(name), pixels, ImageFileFormat.Png);
                if (written.ErrorCode is { } code) { error = code; break; }
                _written[image] = name;
                added++;
            }

            var binding = tab.Source is { } s ? new SessionFileBinding(s.Path, s.Format, s.LastWriteUtc, _editing.IsModified(tab)) : null;
            entries.Add(new SessionTab(name, _editing.PendingOf(tab.Id), binding));
        }

        error ??= _store.Write(new SessionManifest(entries, Math.Max(0, tabs.FindIndex(t => t.Id == model.SelectedId))));
        if (error is not null)
        {
            _log.Write(new LogEvent(LogLevel.Warning, "session", "session.save")
            {
                Result = "failure",
                ErrorCode = error,
                Data = new Dictionary<string, object?> { ["trigger"] = trigger, ["tabs"] = tabs.Count },
            });
            if (!_failureNotified)
            {
                _failureNotified = true;
                Notice?.Invoke(this, new CommandResult(CommandResultKind.Failure, "status.session.saveFailed", null, error));
            }
            return;
        }

        var names = entries.Select(e => e.ImageName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var stale in _written.Where(p => !names.Contains(p.Value)).Select(p => p.Key).ToArray()) _written.Remove(stale);
        _store.DeleteImagesExcept(names);
        _dirty = false;
        _log.Write(new LogEvent(trigger == "exit" ? LogLevel.Info : LogLevel.Debug, "session", "session.save")
        {
            Result = "success",
            Data = new Dictionary<string, object?> { ["trigger"] = trigger, ["tabs"] = entries.Count, ["addedImages"] = added },
        });
    }

    /// <summary>終了時に未保存の変更を書く（異常終了では呼ばない）。</summary>
    public void FlushOnExit() => Save("exit");

    private void MarkDirty()
    {
        if (!IsOwner || !Enabled) return;
        _dirty = true;
        Dirty?.Invoke(this, EventArgs.Empty);
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Previous.RestoreSession == e.Current.RestoreSession) return;
        if (e.Current.RestoreSession == RestoreSessionSetting.On)
        {
            MarkDirty();
            return;
        }

        _dirty = false;
        Clear("disabled");
    }

    private void Clear(string reason)
    {
        _written.Clear();
        if (!_store.Clear()) return;
        _log.Write(new LogEvent(LogLevel.Info, "session", "session.clear")
        {
            Result = "success",
            Data = new Dictionary<string, object?> { ["reason"] = reason },
        });
    }

    private void Restore()
    {
        var read = _store.Read();
        if (read.ErrorCode is { } error)
        {
            _log.Write(new LogEvent(LogLevel.Warning, "session", "session.restore") { Result = "failure", ErrorCode = error });
            Clear("unreadable");
            StartupNotice = new CommandResult(CommandResultKind.Failure, "status.session.unreadable", null, error);
            return;
        }

        if (read.Manifest is not { } manifest) return;
        var (restored, skipped) = (0, read.InvalidEntries);
        int? selected = null;
        for (var i = 0; i < manifest.Tabs.Count; i++)
        {
            var entry = manifest.Tabs[i];
            var file = _files.Read(_store.ImagePath(entry.ImageName));
            if (file.Image is null) { skipped++; continue; }
            var tab = _editing.AddRestored(file.Image, id => Binding(entry, id), entry.Pending);
            if (tab?.Image is not { } image) { skipped++; continue; }
            _written[image.Id] = entry.ImageName;
            restored++;
            if (i == manifest.SelectedIndex) selected = tab.Id;
        }

        var model = _workspace.Model;
        if (!model.IsListMode) model.ShowList();
        if (selected is int id) model.SelectInList(id);
        else if (restored > 0) model.SelectInList(model.Tabs[0].Id);
        _workspace.NotifyChanged();
        // 飛ばした画像があれば、次の保存で目録を書き直して残りを消す。
        _dirty = skipped > 0;
        _log.Write(new LogEvent(skipped > 0 ? LogLevel.Warning : LogLevel.Info, "session", "session.restore")
        {
            Result = "success",
            Data = new Dictionary<string, object?> { ["restored"] = restored, ["skipped"] = skipped, ["invalidEntries"] = read.InvalidEntries },
        });
        StartupNotice = (restored, skipped) switch
        {
            (0, 0) => null,
            (0, _) => new CommandResult(CommandResultKind.Rejected, "status.session.restoreFailed", [skipped], "session.skipped"),
            (_, 0) => CommandResult.Success("status.session.restored", restored),
            _ => new CommandResult(CommandResultKind.Rejected, "status.session.restoredPartly", [restored, skipped], "session.skipped"),
        };
    }

    /// <summary>変更ありだったファイルは、保存時の画像IDを空にして変更ありのまま戻す。</summary>
    private static FileBinding? Binding(SessionTab entry, Guid image) => entry.File is not { } f
        ? null
        : new FileBinding(f.Path, f.Format, f.Modified ? Guid.Empty : image, f.Modified ? null : entry.Pending, f.LastWriteUtc);
}
