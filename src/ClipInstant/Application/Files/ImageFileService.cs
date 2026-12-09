using System.Runtime.InteropServices;
using ClipInstant.Application.Commands;
using ClipInstant.Application.Editing;
using ClipInstant.Application.Ports;
using ClipInstant.Application.Workspace;
using ClipInstant.Domain.Workspace;

namespace ClipInstant.Application.Files;

/// <summary>一括保存の1件。Overwriteは結び付けたファイルの上書き、そうでなければ新規の連番。</summary>
public sealed record SaveItem(TabDocument Tab, string Path, ImageFileFormat Format, bool Overwrite, bool ChangedExternally);

/// <summary>一括保存の計画。Unchangedは変更がないため書かない結び付け済みのタブ数。</summary>
public sealed record SavePlan(IReadOnlyList<SaveItem> Items, int Unchanged)
{
    public IEnumerable<SaveItem> Overwrites => Items.Where(i => i.Overwrite);
    public IEnumerable<SaveItem> News => Items.Where(i => !i.Overwrite);
}

/// <summary>
/// ファイルの読み込み・保存（F1、2026-10-20利用者決定）。ダイアログ・確認は画面が受け持ち、ここはパスを受け取って処理する。
/// 読み込みは開いていないファイルを新しいタブ（今のタブが空ならそこ）へ、開いているファイルはそのタブを置き換える（Undo 1段）。
/// 保存は完成画像（一時注釈を合成、焼き込まない）を書き、成功したら結び付けを更新する。編集状態・履歴は変えない。
/// 複数ファイルは1件ずつ処理し、失敗しても残りを続ける。ログにはファイルパスを出さない。
/// </summary>
/// <param name="dragFolder">他のアプリへのドラッグで書き出す一時ファイルの置き場所（暫定L3）。省略時は%TEMP%\ClipInstant\drag。</param>
public sealed class ImageFileService(WorkspaceService workspace, ImageEditingCommands editing, IImageFiles files, IAppLog log, string? dragFolder = null)
{
    private WorkspaceModel Model => workspace.Model;

    /// <summary>貼り付けたファイルの一覧を開くと同じに扱うため、編集コマンドへ開く処理を渡す。</summary>
    public void ConnectPaste() => editing.OpenFiles = Open;

    /// <summary>ドラッグ用の一時ファイルの置き場所。ドラッグのたびにこの下へ日時のフォルダを作る。</summary>
    public string DragFolder { get; } = dragFolder ?? Path.Combine(Path.GetTempPath(), "ClipInstant", "drag");

    /// <summary>ドラッグ用の一時ファイルを消す（起動時と終了時、暫定L3）。消せないものは残す。</summary>
    public void ClearDragFiles() => files.DeleteFolder(DragFolder);

    /// <summary>
    /// 他のアプリへファイルとしてドラッグするため、選んだタブの完成画像（一時注釈を合成、焼き込まない）を書き出す（暫定L3）。
    /// 結び付けのあるタブは元の形式で、変更がなく外部でも更新されていなければ元のファイルの中身をそのまま写す（作り直さない）。結び付けのないタブはPNG。
    /// 空のタブを除き一覧の順に「01-名前.拡張子」と連番を付ける。名前は結び付けたファイル名（拡張子を除く）、なければ「image-n」（nは一覧の番号）。
    /// 1件でも書けなければ書いた分を消して失敗にする。結び付け・編集状態・履歴は変えない。
    /// </summary>
    public (CommandResult Result, IReadOnlyList<string> Paths) ExportForDrag(IReadOnlyList<int> ids)
    {
        var tabs = ids.Distinct().Select(Model.Find).OfType<TabDocument>().Where(t => t.Image is not null).OrderBy(t => Model.IndexOf(t.Id)).ToList();
        if (tabs.Count == 0) return (CommandResult.Rejected("status.drag.noImage", "file.noImage"), []);
        var folder = Path.Combine(DragFolder, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture));
        if (files.CreateFolder(folder) is { } created) return (Failed("status.drag.failed", DragFolder, created), []);
        var paths = new List<string>();
        foreach (var tab in tabs)
        {
            var stem = tab.Source is { } s ? SafeStem(Path.GetFileNameWithoutExtension(s.Path)) : null;
            var format = tab.Source?.Format ?? ImageFileFormat.Png;
            var path = Path.Combine(folder, $"{paths.Count + 1:00}-{stem ?? "image-" + (Model.IndexOf(tab.Id) + 1)}{ImageFileFormats.Extension(format)}");
            if (CopyOrWrite(tab, path, format) is { } error)
            {
                files.DeleteFolder(folder);
                return (Failed("status.drag.failed", Path.GetFileName(path), error), []);
            }

            paths.Add(path);
        }

        return (CommandResult.Success("status.drag.ready", paths.Count), paths);
    }

    /// <summary>変更がなく外部でも更新されていない結び付けは元のファイルを写し、それ以外は完成画像を書く。</summary>
    private string? CopyOrWrite(TabDocument tab, string path, ImageFileFormat format)
    {
        if (tab.Source is not { } source || editing.IsModified(tab) || ChangedExternally(tab) || files.LastWriteUtc(source.Path) is null)
            return Write(tab, path, format, bind: false);
        var error = files.CopyFile(source.Path, path);
        LogFile("file.dragOut", tab.Id, error, format, tab.Image is { } image ? (image.Width, image.Height) : null, new() { ["copied"] = true });
        return error;
    }

    private static string? SafeStem(string stem)
    {
        var safe = string.Concat(stem.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        return safe.Length == 0 ? null : safe.Length > 60 ? safe[..60] : safe;
    }

    public bool IsModified(TabDocument tab) => editing.IsModified(tab);

    /// <summary>読み込んだ後・保存した後に、他のアプリでファイルが更新されたか。ファイルがなければfalse（作り直す）。</summary>
    public bool ChangedExternally(TabDocument tab) =>
        tab.Source is { } s && files.LastWriteUtc(s.Path) is { } now && now != s.LastWriteUtc;

    public CommandResult Open(IReadOnlyList<string> paths)
    {
        var ordered = paths.Select(ImageFileFormats.Normalize).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(NaturalFileNameComparer.Instance).ToList();
        if (ordered.Count == 0) return CommandResult.Rejected("status.file.noFiles", "file.noFiles");
        var original = Model.SelectedId;
        var empty = Model.Selected is { HasContent: false, Source: null } selected ? selected : null;
        var opened = new List<TabDocument>();
        var failures = new List<(string Name, string Code)>();
        var animated = false;
        foreach (var path in ordered)
        {
            var name = Path.GetFileName(path);
            var existing = Model.Tabs.FirstOrDefault(t => t.Source is { } s && ImageFileFormats.SamePath(s.Path, path));
            var read = files.Read(path);
            if (read.Image is not { } pixels)
            {
                failures.Add((name, read.ErrorCode ?? "file.readFailed"));
                LogFile("file.open", existing?.Id, read.ErrorCode ?? "file.readFailed", read.Format, null);
                continue;
            }

            var width = pixels.Width;
            var height = pixels.Height;
            TabDocument? created = null;
            var target = existing ?? empty ?? (created = Model.AddEmpty());
            var result = editing.ReplaceFromFile(target, pixels, id => new FileBinding(path, read.Format, id, null, read.LastWriteUtc));
            if (result.Kind != CommandResultKind.Success)
            {
                if (created is not null) Model.Delete(created.Id);
                failures.Add((name, result.ErrorCode ?? "file.readFailed"));
                LogFile("file.open", target.Id, result.ErrorCode ?? "file.readFailed", read.Format, (width, height));
                continue;
            }

            if (target == empty) empty = null;
            animated |= read.Animated;
            opened.Add(target);
            LogFile("file.open", target.Id, null, read.Format, (width, height), new() { ["replaced"] = existing is not null, ["animated"] = read.Animated });
        }

        // 2件以上開けたら一覧で最初の画像を選び、1件なら画像表示で開く（L1）。
        if (opened.Count > 1)
        {
            Model.SelectTarget(opened[0].Id);
            Model.ShowList();
        }
        else if (opened.Count == 1) Model.Select(opened[0].Id);
        else Model.SelectTarget(original);
        workspace.NotifyChanged();
        if (failures.Count == 0)
        {
            if (opened.Count > 1) return CommandResult.Success("status.file.openedMany", opened.Count);
            var image = opened[0].Image!;
            return CommandResult.Success(animated ? "status.file.openedAnimated" : "status.file.opened", opened[0].Source!.FileName, image.Width, image.Height);
        }

        var (firstName, code) = failures[0];
        return opened.Count == 0 && failures.Count == 1
            ? new(KindOf(code), "status.file.openFailed", [firstName, Reason(code)], code)
            : new(CommandResultKind.Failure, "status.file.openPartial", [opened.Count, failures.Count, firstName, Reason(code)], code);
    }

    /// <summary>
    /// 上書き保存。結び付けのないタブは画面が名前を付けて保存へ回す。変更がなければ書かない（JPEG・GIFの再エンコードを避ける）。
    /// 外部で更新されていればconfirmedでない限り拒否し、画面が確認する。
    /// </summary>
    public CommandResult Save(TabDocument tab, bool confirmed)
    {
        if (Unsavable(tab) is { } rejected) return rejected;
        if (tab.Source is not { } source) return CommandResult.Rejected("status.file.needPath", "file.needPath");
        if (!editing.IsModified(tab)) return CommandResult.Success("status.file.unchanged", source.FileName);
        if (!confirmed && ChangedExternally(tab))
            return CommandResult.Rejected("status.file.changedExternally", "file.changedExternally", source.FileName);
        return Write(tab, source.Path, source.Format) is { } error
            ? Failed("status.file.saveFailed", source.FileName, error)
            : CommandResult.Success("status.file.saved", source.FileName);
    }

    /// <summary>名前を付けて保存。保存先をそのタブの新しい結び付けにする。上書きの確認は保存ダイアログが受け持つ。</summary>
    public CommandResult SaveAs(TabDocument tab, string path, ImageFileFormat format)
    {
        if (Unsavable(tab) is { } rejected) return rejected;
        var name = Path.GetFileName(path);
        return Write(tab, path, format) is { } error
            ? Failed("status.file.saveFailed", name, error)
            : CommandResult.Success("status.file.saved", name);
    }

    /// <summary>一括保存で新規の連番にするタブの数（0なら基本名を聞かない）。</summary>
    public int NewCount() => Model.Tabs.Count(t => t.Image is not null && t.Source is null);

    /// <summary>
    /// 一括保存の計画。変更した結び付け済みのタブは上書き、新規のタブはタブの並び順に連番（既存の最大番号の次から）。
    /// 空タブは除く。新規があるのにbasePathがなければ例外。
    /// </summary>
    public SavePlan PlanSaveAll(string? basePath, ImageFileFormat format)
    {
        var items = new List<SaveItem>();
        var news = new List<TabDocument>();
        var unchanged = 0;
        foreach (var tab in Model.Tabs.Where(t => t.Image is not null))
        {
            if (tab.Source is not { } source) news.Add(tab);
            else if (editing.IsModified(tab)) items.Add(new(tab, source.Path, source.Format, true, ChangedExternally(tab)));
            else unchanged++;
        }

        if (news.Count > 0)
        {
            ArgumentNullException.ThrowIfNull(basePath);
            var folder = Path.GetDirectoryName(Path.GetFullPath(basePath)) ?? "";
            var paths = SerialFileNames.Next(basePath, format, news.Count, files.FileNames(folder));
            items.AddRange(news.Select((t, i) => new SaveItem(t, paths[i], format, false, false)));
        }

        return new(items, unchanged);
    }

    public CommandResult SaveAll(SavePlan plan)
    {
        if (plan.Items.Count == 0) return CommandResult.Rejected("status.file.saveAllNothing", "file.nothingToSave", plan.Unchanged);
        var saved = 0;
        var failures = new List<(string Name, string Code)>();
        foreach (var item in plan.Items)
        {
            // 計画の後にタブが消えた・空になった場合は飛ばす。
            if (Model.Find(item.Tab.Id) is null || item.Tab.Image is null) continue;
            if (Write(item.Tab, item.Path, item.Format) is { } error) failures.Add((Path.GetFileName(item.Path), error));
            else saved++;
        }

        if (failures.Count == 0) return CommandResult.Success("status.file.savedAll", saved, plan.Unchanged);
        var (name, code) = failures[0];
        return new(CommandResultKind.Failure, "status.file.saveAllPartial", [saved, failures.Count, name, Reason(code)], code);
    }

    /// <summary>保存できないタブ（空タブは拒否）。保存できればnull。</summary>
    public CommandResult? Unsavable(TabDocument tab)
    {
        if (tab.Image is null) return CommandResult.Rejected("status.file.noImage", "file.noImage", Model.IndexOf(tab.Id) + 1);
        return null;
    }

    /// <summary>完成画像を書き、成功したら結び付けを更新する。失敗ならエラーコード（画像・履歴・結び付けは変えない）。</summary>
    private string? Write(TabDocument tab, string path, ImageFileFormat format, bool bind = true)
    {
        IImagePixels? pixels;
        bool owned;
        try
        {
            pixels = editing.Compose(tab, out owned);
        }
        catch (MemoryAdmissionException ex)
        {
            LogFile(bind ? "file.save" : "file.dragOut", tab.Id, ex.ErrorCode, format, null);
            return ex.ErrorCode;
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or InvalidOperationException or OutOfMemoryException)
        {
            LogFile(bind ? "file.save" : "file.dragOut", tab.Id, "image.encodeFailed", format, null);
            return "image.encodeFailed";
        }

        if (pixels is null) return "file.noImage";
        var size = (pixels.Width, pixels.Height);
        (DateTime? LastWriteUtc, string? ErrorCode) written;
        try
        {
            written = files.Write(path, pixels, format);
        }
        finally
        {
            if (owned) pixels.Dispose();
        }

        if (!bind)
        {
            LogFile("file.dragOut", tab.Id, written.ErrorCode, format, size);
            return written.ErrorCode;
        }

        var overwrite = tab.Source is { } s && ImageFileFormats.SamePath(s.Path, path);
        LogFile("file.save", tab.Id, written.ErrorCode, format, size, new() { ["overwrite"] = overwrite });
        if (written.ErrorCode is { } error) return error;
        editing.Rebind(tab, new FileBinding(ImageFileFormats.Normalize(path), format, tab.Image!.Id, editing.PendingOf(tab.Id), written.LastWriteUtc ?? DateTime.MinValue));
        return null;
    }

    private static CommandResult Failed(string key, string name, string code) => new(KindOf(code), key, [name, Reason(code)], code);

    /// <summary>前提を満たさない（形式・容量）は拒否、入出力の失敗は失敗。</summary>
    private static CommandResultKind KindOf(string code) =>
        code is "memory.unavailable" or "memory.commit" or "image.unsupported" or "image.tooLarge" or "image.capacity" or "file.notFound" ? CommandResultKind.Rejected : CommandResultKind.Failure;

    private static TextRef Reason(string code) => new("error." + code);

    private void LogFile(string eventId, int? tabId, string? error, ImageFileFormat format, (int Width, int Height)? size, Dictionary<string, object?>? extra = null)
    {
        var data = extra ?? [];
        data["format"] = ImageFileFormats.ToValue(format);
        if (size is { } s)
        {
            data["width"] = s.Width;
            data["height"] = s.Height;
        }

        log.Write(new LogEvent(error is null ? LogLevel.Info : LogLevel.Warning, "file", eventId)
        {
            DocumentId = tabId,
            Result = error is null ? "success" : KindOf(error) == CommandResultKind.Rejected ? "rejected" : "failure",
            ErrorCode = error,
            Data = data,
        });
    }
}
