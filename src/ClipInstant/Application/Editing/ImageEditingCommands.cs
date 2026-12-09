using System.Runtime.InteropServices;
using ClipInstant.Application.Commands;
using ClipInstant.Application.Ports;
using ClipInstant.Application.Workspace;
using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Editing;
using ClipInstant.Domain.Workspace;

namespace ClipInstant.Application.Editing;

/// <summary>
/// 試作: 貼り付け（空タブ以外は新しいタブ、2026-10-25）・置き換えて貼り付けと切り抜きを、タブ別のUndo/Redo合計3段で扱う。切り抜きは選択範囲を新しい画素へ複製して差し替える。
/// 拒否・失敗では画像・履歴・Redoを変更しない。
/// 2026-10-17: タブごとに一時注釈を0〜1個持つ。調整は履歴に入れず、焼き込みは置換として履歴へ積み、成功後に一時注釈を破棄する。
/// 焼き込みの予算超過・描画失敗では一時注釈と後続コマンドを保持する。コピーは合成するが焼き込まない。Undoは一時注釈だけを破棄する。
/// 2026-10-19: モザイクは即座に焼き込み履歴へ1段積む。直前のモザイクは、履歴の最上段である間だけブロックを変えて作り直せる
/// （1つ前の画像から作り直し、その段を置き換える。一時的な重ね表示にしないため、元の画素が出力へ混ざらない）。
/// 同日: リサイズは開始時の画像を基準に、寸法を変えるたびに基準から作り直して1段にまとめる。基準と同じ寸法に戻すと段を取り除く。
/// </summary>
public sealed class ImageEditingCommands : IDisposable
{
    /// <summary>タブ別のUndo/Redo合計段数。</summary>
    public const int HistoryLimit = 3;
    /// <summary>履歴の状態。Sourceは結び付けたファイル（2026-10-20）。貼り付けで外れ、Undoで戻る。</summary>
    private sealed record TabContent(ImageContent? Image, FileBinding? Source = null);
    private readonly Dictionary<int, EditHistory<TabContent>> _history = [];
    private readonly Dictionary<int, Annotation> _pending = [];
    /// <summary>Undoで捨てた直前の一時注釈（2026-10-28）。同じ画像のままRedoされたら戻す。他の注釈の配置・破棄、画像の変更で無効になる。</summary>
    private (int Tab, Annotation Annotation, Guid ImageId)? _undone;
    /// <summary>
    /// 直前の一覧操作（L1）。貼り付けで新しいタブへ追加した、1つのタブを閉じた、並べ替えた直後だけ、Ctrl+Z・Ctrl+Yで1回戻す・やり直す。
    /// 並べ替えはMovedToに移した後の位置、Indexに元の位置を持つ。
    /// 閉じたタブは画素・履歴・一時注釈ごと取っておく（解放しないので戻すときに画素を確保しない）。画像・一時注釈・並びが変わったら解除して解放する。
    /// 選択の変更（カーソルの移動）では解除しない（2026-10-30の実機の報告）。
    /// </summary>
    private sealed record ListOperation(bool Added, TabDocument Tab, int Index, int PreviousSelected, EditHistory<TabContent>? History, Annotation? Pending, int? CreatedEmpty, bool Undone, int? MovedTo = null, IReadOnlyList<ClosedTab>? Batch = null);
    private sealed record ClosedTab(TabDocument Tab, int Index, EditHistory<TabContent>? History, Annotation? Pending);
    private ListOperation? _listOperation;
    private string? _listSignature;
    /// <summary>順にコピー（暫定L3）の組と次に写す位置。1枚のコピーで終える。</summary>
    private (int[] Ids, int Next)? _copySequence;
    private (int Tab, MosaicEdit Edit)? _mosaic;
    private (int Tab, ResizeSession Session)? _resize;
    private readonly WorkspaceService _workspace;
    private readonly IClipboardImages _clipboard;
    private readonly IImageStore _images;
    public ImageEditingCommands(WorkspaceService workspace, IClipboardImages clipboard, IImageStore images)
    {
        _workspace = workspace;
        _clipboard = clipboard;
        _images = images;
        workspace.Changed += OnChanged;
        workspace.TabClosed = OnTabClosed;
        workspace.TabsClosed = OnTabsClosed;
        workspace.TabMoved = (tab, from, to, selected) => Record(new ListOperation(false, tab, from, selected, null, null, null, false, to));
    }
    /// <summary>一時注釈が置かれた・変わった・焼き込まれた・破棄されたタブのID。</summary>
    public event EventHandler<int>? PendingChanged;

    public Annotation? PendingOf(int tabId) => _pending.GetValueOrDefault(tabId);

    /// <summary>次にかける・作り直すモザイクのブロック（画面が設定の値を渡す）。</summary>
    public Func<int> MosaicBlock { get; set; } = () => Mosaic.DefaultBlock;

    /// <summary>貼り付けでクリップボードに画像ファイルの一覧があったときに開く処理（ファイルを開くと同じ）。未設定なら画像なしとして拒否する。</summary>
    public Func<IReadOnlyList<string>, CommandResult>? OpenFiles { get; set; }

    /// <summary>調整できる直前のモザイク。現在画像がそのモザイクの結果で、履歴の最上段にある間だけ返す。</summary>
    public MosaicEdit? AdjustableMosaic(int tabId)
    {
        if (_mosaic is not { } m || m.Tab != tabId) return null;
        var tab = _workspace.Model.Find(tabId);
        var top = _history.GetValueOrDefault(tabId)?.Top;
        if (tab?.Image?.Id == m.Edit.Result && top?.After.Image?.Id == m.Edit.Result) return m.Edit;
        _mosaic = null;
        return null;
    }

    /// <summary>リサイズ中の状態。現在画像が最新の結果（段がなければ基準）である間だけ返す。</summary>
    public ResizeSession? ResizeOf(int tabId)
    {
        if (_resize is not { } r || r.Tab != tabId) return null;
        if (_workspace.Model.Find(tabId)?.Image?.Id == (r.Session.Result ?? r.Session.Basis)) return r.Session;
        _resize = null;
        return null;
    }

    /// <summary>
    /// リサイズを始める。一時注釈を先に焼き込み（座標が変わるため）、現在画像を基準として記録する。
    /// 焼き込みが拒否・失敗すれば始めない。
    /// </summary>
    public CommandResult BeginResize(TabDocument tab) => Atomic(() => BeginResizeCore(tab));
    private CommandResult BeginResizeCore(TabDocument tab)
    {
        if (tab.Image is null) return CommandResult.Rejected("status.resize.unavailable", "resize.unavailable");
        if (Bake(tab) is { Kind: not CommandResultKind.Success } blocked) return blocked;
        var image = tab.Image!;
        _mosaic = null;
        _resize = (tab.Id, new ResizeSession(image.Id, new PixelSize(image.Width, image.Height), null, new PixelSize(image.Width, image.Height)));
        return CommandResult.Success("status.resize.started", image.Width, image.Height);
    }

    /// <summary>リサイズを終える（その時点の結果で確定）。画像・履歴は変えない。</summary>
    public bool EndResize()
    {
        if (_resize is null) return false;
        _resize = null;
        return true;
    }

    /// <summary>直前のモザイクの調整を終える（その時点の結果で確定）。画像・履歴は変えない。</summary>
    public bool EndMosaicAdjust()
    {
        if (_mosaic is null) return false;
        _mosaic = null;
        return true;
    }

    /// <summary>一時注釈を置く・差し替える（履歴に入れない）。実画像のないタブ・描けない注釈は置かない。nullで破棄。</summary>
    public bool SetPending(int tabId, Annotation? annotation)
    {
        _undone = null;
        if (annotation is null)
        {
            if (!_pending.Remove(tabId)) return false;
            _listOperation = null;
            NotifyPending(tabId);
            return true;
        }
        if (_workspace.Model.Find(tabId)?.Image is null || annotation is ArrowAnnotation { IsDrawable: false } || annotation is BoxAnnotation { IsDrawable: false } || annotation is TextAnnotation { Text.Length: 0 }) return false;
        _pending[tabId] = annotation;
        _listOperation = null;
        NotifyPending(tabId);
        return true;
    }

    public void Register(CommandDispatcher dispatcher)
    {
        dispatcher.Register(CommandIds.BakeAnnotation, r => Atomic(() => Target(r) is { } tab ? Bake(tab) ?? CommandResult.Success("status.annotation.none") : CommandResult.Rejected("status.tab.notFound", "tab.notFound")));
        dispatcher.Register(CommandIds.Paste, r => Paste(r, replace: false));
        dispatcher.Register(CommandIds.PasteReplace, r => Paste(r, replace: true));
        dispatcher.Register(CommandIds.Crop, r => Atomic(() => Crop(r)));
        dispatcher.Register(CommandIds.Mosaic, r => Atomic(() => ApplyMosaic(r)));
        dispatcher.Register(CommandIds.MosaicAdjust, r => Atomic(() => AdjustMosaic(r)));
        dispatcher.Register(CommandIds.ResizeApply, r => Atomic(() => ApplyResize(r)));
        dispatcher.Register(CommandIds.RotateLeft, r => Atomic(() => Rotate(r, clockwise: false)));
        dispatcher.Register(CommandIds.RotateRight, r => Atomic(() => Rotate(r, clockwise: true)));
        dispatcher.Register(CommandIds.Copy, r => Atomic(() => CopyOne(r, whole: false)));
        dispatcher.Register(CommandIds.CopyAll, r => Atomic(() => CopyOne(r, whole: true)));
        dispatcher.Register(CommandIds.CopySequence, r => Atomic(() => CopySequence(r)));
        dispatcher.Register(CommandIds.Undo, r => Restore(r, false));
        dispatcher.Register(CommandIds.Redo, r => Restore(r, true));
    }
    private TabDocument? Target(CommandRequest request) => request.DocumentId is int id
        ? _workspace.Model.Find(id) : _workspace.Model.Selected;
    private EditHistory<TabContent> HistoryOf(TabDocument tab) =>
        _history.TryGetValue(tab.Id, out var history) ? history : _history[tab.Id] = new(HistoryLimit);
    /// <summary>
    /// 貼り付け（2026-10-25）: 対象が空タブならそこへ、画像があれば新しいタブを右端に作って貼り付け、そのタブを選ぶ。
    /// 置き換えて貼り付け（replace）は従来どおり対象の画像を置き換える。新しいタブへの貼り付けでは元のタブの一時注釈を焼き込まない。
    /// 拒否・失敗では作ったタブを閉じ、元の選択と表示モードへ戻す。
    /// </summary>
    private CommandResult Paste(CommandRequest request, bool replace)
    {
        if (Target(request) is null) return CommandResult.Rejected("status.tab.notFound", "tab.notFound");
        var read = _clipboard.ReadImage();
        // 画像ファイルの一覧は、置き換えて貼り付けでもファイルを開くのと同じに扱う。1件ずつ処理し一部の失敗で他を戻さないため、まとめて戻す操作の外で開く。
        if (read.Files is { Count: > 0 } files)
        {
            read.Image?.Dispose();
            return OpenFiles is { } open ? open(files) : CommandResult.Rejected("status.paste.noImage", "clipboard.noImage");
        }

        return Atomic(() => PasteImage(request, replace, read));
    }

    private CommandResult PasteImage(CommandRequest request, bool replace, ClipboardImageResult read)
    {
        var tab = Target(request);
        if (tab is null) { read.Image?.Dispose(); return CommandResult.Rejected("status.tab.notFound", "tab.notFound"); }
        if (read.Image is null)
            return new(read.ErrorCode is "image.capacity" or "memory.commit" or "memory.unavailable" ? CommandResultKind.Rejected : read.ErrorCode is "clipboard.noImage" or "image.tooLarge" ? CommandResultKind.Rejected : CommandResultKind.Failure,
                read.ErrorCode is "image.capacity" or "memory.commit" or "memory.unavailable" ? "status.memory.rejected" : "status.paste." + (read.ErrorCode switch { "clipboard.noImage" => "noImage", "image.tooLarge" => "tooLarge", "clipboard.busy" => "busy", _ => "failed" }), null, read.ErrorCode);
        var width = read.Image.Width;
        var height = read.Image.Height;
        if (!replace && tab is not { HasContent: false, Source: null })
        {
            var model = _workspace.Model;
            var (original, wasList) = (model.SelectedId, model.IsListMode);
            var created = model.AddEmpty();
            if (!TryReplace(created, read.Image, CommandIds.Paste))
            {
                model.Delete(created.Id);
                model.SelectTarget(original);
                if (model.IsListMode != wasList) model.ToggleList();
                NotifyChanged();
                return CommandResult.Rejected("status.paste.capacity", "image.capacity");
            }
            // 新しいタブの追加は画像の履歴に積まず、直前の一覧操作として1回だけ戻せるようにする（L1）。
            _history.Remove(created.Id);
            Record(new ListOperation(true, created, model.IndexOf(created.Id), original, null, null, null, false));
            return CommandResult.Success("status.paste.newTab", width, height);
        }
        // 取得できてから一時注釈を焼き込む。焼き込めなければ取得した画像を捨て、注釈と現在画像を保持する。
        try
        {
            if (Bake(tab) is { Kind: not CommandResultKind.Success } blocked) { read.Image.Dispose(); return blocked; }
        }
        catch { read.Image.Dispose(); throw; }
        // 貼り付けた画像は別の画像なので、ファイルとの結び付けを外す（上書き保存で元のファイルを書き換えないため）。
        if (!TryReplace(tab, read.Image, CommandIds.Paste, source: _ => null))
            return CommandResult.Rejected("status.paste.capacity", "image.capacity");
        return CommandResult.Success("status.paste.done", width, height);
    }
    private CommandResult Crop(CommandRequest request)
    {
        var tab = Target(request);
        if (tab is null) return CommandResult.Rejected("status.tab.notFound", "tab.notFound");
        if (tab.Image is not { } image) return CommandResult.Rejected("status.crop.noImage", "crop.noImage");
        if (request.Selection is not { } rect) return CommandResult.Rejected("status.crop.noSelection", "crop.noSelection");
        var bounds = new PixelRect(0, 0, image.Width, image.Height);
        if (!bounds.Contains(rect)) return CommandResult.Rejected("status.crop.outOfBounds", "crop.outOfBounds");
        if (rect == bounds) return CommandResult.Rejected("status.crop.same", "crop.same");
        // 切り抜きの前に一時注釈を焼き込む（座標の基準が変わるため。履歴は2段進む、10-14決定）。焼き込みは寸法を変えない。
        if (Bake(tab) is { Kind: not CommandResultKind.Success } blocked) return blocked;
        image = tab.Image!;
        IImagePixels cropped;
        try
        {
            cropped = _images.Crop(image.Id, rect);
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or InvalidOperationException or OutOfMemoryException)
        {
            return new(CommandResultKind.Failure, "status.crop.failed", null, "crop.failed");
        }
        if (!TryReplace(tab, cropped, CommandIds.Crop))
            return CommandResult.Rejected("status.crop.capacity", "image.capacity");
        return CommandResult.Success("status.crop.done", rect.Width, rect.Height);
    }
    /// <summary>選択範囲へモザイクをかけ、履歴へ1段積む。一時注釈は先に焼き込む（2段）。成功後は直前のモザイクとして調整できる。</summary>
    private CommandResult ApplyMosaic(CommandRequest request)
    {
        var tab = Target(request);
        if (tab is null) return CommandResult.Rejected("status.tab.notFound", "tab.notFound");
        if (tab.Image is not { } image) return CommandResult.Rejected("status.mosaic.noImage", "mosaic.noImage");
        if (request.Selection is not { } rect) return CommandResult.Rejected("status.mosaic.noSelection", "mosaic.noSelection");
        if (!new PixelRect(0, 0, image.Width, image.Height).Contains(rect)) return CommandResult.Rejected("status.mosaic.outOfBounds", "mosaic.outOfBounds");
        if (Bake(tab) is { Kind: not CommandResultKind.Success } blocked) return blocked;
        var block = Mosaic.Clamp(MosaicBlock());
        if (Pixelate(tab.Image!.Id, rect, block) is not { } pixels)
            return new(CommandResultKind.Failure, "status.mosaic.failed", null, "mosaic.failed");
        if (!TryReplace(tab, pixels, CommandIds.Mosaic, id => _mosaic = (tab.Id, new MosaicEdit(rect, block, id))))
            return CommandResult.Rejected("status.mosaic.capacity", "image.capacity");
        return CommandResult.Success("status.mosaic.done", rect.Width, rect.Height, block);
    }
    /// <summary>
    /// 直前のモザイクを現在のブロックで作り直し、履歴の最上段を置き換える（段数は増えない）。
    /// 予算超過・処理失敗では前の結果と調整対象を保持する。
    /// </summary>
    private CommandResult AdjustMosaic(CommandRequest request)
    {
        var tab = Target(request);
        if (tab is null) return CommandResult.Rejected("status.tab.notFound", "tab.notFound");
        if (AdjustableMosaic(tab.Id) is not { } edit) return CommandResult.Rejected("status.mosaic.notAdjustable", "mosaic.notAdjustable");
        var block = Mosaic.Clamp(MosaicBlock());
        if (block == edit.Block) return CommandResult.Success("status.mosaic.adjusted", block);
        var history = _history[tab.Id];
        var top = history.Top!;
        if (top.Before.Image is not { } before || Pixelate(before.Id, edit.Area, block) is not { } pixels)
            return new(CommandResultKind.Failure, "status.mosaic.failed", null, "mosaic.failed");
        Guid id;
        try
        {
            var kept = history.States.Where(s => s.Image?.Id != edit.Result);
            if (!_images.TryAdd(pixels, Retained(tab.Id, kept), out id))
            {
                pixels.Dispose();
                return CommandResult.Rejected("status.mosaic.capacity", "image.capacity");
            }
        }
        catch { pixels.Dispose(); throw; }
        var after = new TabContent(new ImageContent(id, pixels.Width, pixels.Height), tab.Source);
        history.ReplaceTop(after);
        tab.SetContent(after.Image, after.Source);
        _mosaic = (tab.Id, edit with { Block = block, Result = id });
        NotifyChanged();
        return CommandResult.Success("status.mosaic.adjusted", block);
    }
    /// <summary>
    /// リサイズ中の寸法を反映する。基準から作り直し、段がなければ積み、あれば最上段を置き換える。基準と同じ寸法なら段を取り除く。
    /// 範囲外は拒否し、予算超過・処理失敗では前の結果を保持する。予算は置き換えた後に残る画像で判定する。
    /// </summary>
    private CommandResult ApplyResize(CommandRequest request)
    {
        var tab = Target(request);
        if (tab is null) return CommandResult.Rejected("status.tab.notFound", "tab.notFound");
        if (ResizeOf(tab.Id) is not { } session) return CommandResult.Rejected("status.resize.notActive", "resize.notActive");
        if (request.Size is not { } size || size.Width < 1 || size.Height < 1
            || size.Width > Resize.MaxWidth(session.BasisSize) || size.Height > Resize.MaxHeight(session.BasisSize))
            return CommandResult.Rejected("status.resize.outOfRange", "resize.outOfRange", Resize.MaxPercent);
        var percent = Resize.PercentOf(session.BasisSize, size);
        if (size == session.Size) return CommandResult.Success("status.resize.done", size.Width, size.Height, percent);
        var history = HistoryOf(tab);
        if (size == session.BasisSize)
        {
            // 基準に戻したら段を取り除く（変化のない段を残さない）。
            var removed = history.RemoveTop();
            tab.SetContent(removed.Before.Image, removed.Before.Source);
            _resize = (tab.Id, session with { Result = null, Size = size });
            NotifyChanged();
            return CommandResult.Success("status.resize.reset", size.Width, size.Height);
        }

        IImagePixels pixels;
        try
        {
            pixels = _images.Resize(session.Basis, size);
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or InvalidOperationException or OutOfMemoryException)
        {
            return new(CommandResultKind.Failure, "status.resize.failed", null, "resize.failed");
        }
        if (session.Result is not { } previous)
        {
            if (!TryReplace(tab, pixels, CommandIds.ResizeTool, id => _resize = (tab.Id, session with { Result = id, Size = size })))
                return CommandResult.Rejected("status.resize.capacity", "image.capacity");
            return CommandResult.Success("status.resize.done", size.Width, size.Height, percent);
        }
        Guid result;
        try
        {
            if (!_images.TryAdd(pixels, Retained(tab.Id, history.States.Where(s => s.Image?.Id != previous)), out result))
            {
                pixels.Dispose();
                return CommandResult.Rejected("status.resize.capacity", "image.capacity");
            }
        }
        catch { pixels.Dispose(); throw; }
        var after = new TabContent(new ImageContent(result, size.Width, size.Height), tab.Source);
        history.ReplaceTop(after);
        tab.SetContent(after.Image, after.Source);
        _resize = (tab.Id, session with { Result = result, Size = size });
        NotifyChanged();
        return CommandResult.Success("status.resize.done", size.Width, size.Height, percent);
    }
    /// <summary>
    /// 左右90°の回転（2026-11-10）。画像表示中の実画像だけで、一時注釈を先に焼き込み（2段）、回した画素で置き換えて1段積む。
    /// 進行中のリサイズ・直前のモザイクの調整は終える（その時点の結果で確定）。続けて回しても段をまとめない。結び付けは保つ。
    /// </summary>
    private CommandResult Rotate(CommandRequest request, bool clockwise)
    {
        var tab = Target(request);
        if (tab is null) return CommandResult.Rejected("status.tab.notFound", "tab.notFound");
        if (_workspace.Model.IsListMode || tab.Image is null) return CommandResult.Rejected("status.rotate.unavailable", "rotate.unavailable");
        _resize = null;
        _mosaic = null;
        if (Bake(tab) is { Kind: not CommandResultKind.Success } blocked) return blocked;
        IImagePixels pixels;
        try
        {
            pixels = _images.Rotate(tab.Image!.Id, clockwise);
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or InvalidOperationException or OutOfMemoryException)
        {
            return new(CommandResultKind.Failure, "status.rotate.failed", null, "rotate.failed");
        }
        var (width, height) = (pixels.Width, pixels.Height);
        if (!TryReplace(tab, pixels, clockwise ? CommandIds.RotateRight : CommandIds.RotateLeft))
            return CommandResult.Rejected("status.rotate.capacity", "image.capacity");
        return CommandResult.Success(clockwise ? "status.rotate.right" : "status.rotate.left", width, height);
    }
    private IImagePixels? Pixelate(Guid image, PixelRect rect, int block)
    {
        try
        {
            return _images.Mosaic(image, rect, block);
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or InvalidOperationException or OutOfMemoryException)
        {
            return null;
        }
    }
    /// <summary>
    /// コピー（M2、2026-10-14利用者決定）: 選択があれば選択範囲、なければ画像全体。全体コピーは選択を使わない。
    /// 選択範囲は一時的に複製して書き込み後に破棄する。画像・履歴・選択は変更しない。
    /// </summary>
    /// <summary>1枚のコピーは順にコピーの続きを終える（次の順にコピーは先頭から）。</summary>
    private CommandResult CopyOne(CommandRequest request, bool whole)
    {
        _copySequence = null;
        return Copy(request, whole);
    }

    /// <summary>
    /// 順にコピー（暫定L3）。空のタブを除き、一覧の順に並べた組の次の1枚を画像全体（一時注釈を合成）でコピーする。
    /// 組が前回と違えば先頭から。コピーが拒否・失敗したら位置を進めない（もう一度で同じ画像を試す）。
    /// </summary>
    private CommandResult CopySequence(CommandRequest request)
    {
        var model = _workspace.Model;
        var ids = (request.DocumentIds ?? []).Distinct().Where(id => model.Find(id)?.Image is not null).OrderBy(model.IndexOf).ToArray();
        if (ids.Length == 0)
        {
            _copySequence = null;
            return CommandResult.Rejected("status.copy.sequenceNone", "copy.noImage");
        }

        var position = _copySequence is { } s && s.Ids.SequenceEqual(ids) ? s.Next : 0;
        var id = ids[position];
        var result = Copy(new CommandRequest(CommandIds.CopyAll, request.Route, id), whole: true);
        if (result.Kind != CommandResultKind.Success) return result;
        _copySequence = (ids, (position + 1) % ids.Length);
        return CommandResult.Success(position + 1 == ids.Length ? "status.copy.sequenceLast" : "status.copy.sequence",
            position + 1, ids.Length, model.IndexOf(id) + 1, result.Args![0], result.Args[1]);
    }

    private CommandResult Copy(CommandRequest request, bool whole)
    {
        var tab = Target(request);
        if (tab is null) return CommandResult.Rejected("status.tab.notFound", "tab.notFound");
        if (tab.Image is not { } image || _images.Find(image.Id) is not { } pixels)
            return CommandResult.Rejected("status.copy.noImage", "copy.noImage", _workspace.Model.IndexOf(tab.Id) + 1);
        var bounds = new PixelRect(0, 0, image.Width, image.Height);
        var pending = PendingOf(tab.Id);
        PixelRect? area = whole || request.Selection is not { } selected || selected == bounds ? null : selected;
        if (area is { } a && !bounds.Contains(a)) return CommandResult.Rejected("status.copy.outOfBounds", "copy.outOfBounds");
        if (area is null && pending is null)
            return Write(pixels, "status.copy.done");
        // 一時注釈は合成してから選択範囲で切り出す。合成画素は書き込み後に捨て、履歴・予算に入れない。
        IImagePixels part;
        try
        {
            part = pending is null ? _images.Crop(image.Id, area!.Value) : _images.Render(image.Id, pending, area);
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or InvalidOperationException or OutOfMemoryException)
        {
            return new(CommandResultKind.Failure, "status.copy.failed", null, "copy.failed");
        }
        using (part) return Write(part, area is null ? "status.copy.done" : "status.copy.selection");
    }
    private CommandResult Write(IImagePixels pixels, string messageKey)
    {
        var error = _clipboard.WriteImage(pixels);
        return error is null
            ? CommandResult.Success(messageKey, pixels.Width, pixels.Height)
            : error is "image.capacity" or "memory.commit" or "memory.unavailable"
                ? CommandResult.Rejected("status.memory.rejected", error)
            : new(CommandResultKind.Failure, error == "clipboard.busy" ? "status.copy.busy" : "status.copy.failed", null, error);
    }
    /// <summary>
    /// 新しい画素で現在画像を置換し履歴へ積む。予算外なら画素を破棄し何も変更しない。
    /// 直前のモザイクの調整は終える。replacedは変更の通知より前に呼ぶ（新しい調整対象を画面が読めるように）。
    /// sourceは新しい画像IDから結び付けを決める（省略時は今の結び付けを保つ）。
    /// </summary>
    private bool TryReplace(TabDocument tab, IImagePixels pixels, string label, Action<Guid>? replaced = null, Func<Guid, FileBinding?>? source = null)
    {
        var history = HistoryOf(tab);
        var before = new TabContent(tab.Image, tab.Source);
        Guid id;
        try
        {
            if (!_images.TryAdd(pixels, Retained(tab.Id, history.StatesAfterPush(before)), out id))
            {
                pixels.Dispose();
                return false;
            }
        }
        catch { pixels.Dispose(); throw; }
        var after = new TabContent(new ImageContent(id, pixels.Width, pixels.Height), source is null ? tab.Source : source(id));
        history.Push(before, after, label);
        _mosaic = null;
        _resize = null;
        replaced?.Invoke(id);
        tab.SetContent(after.Image, after.Source);
        NotifyChanged();
        return true;
    }
    private void Record(ListOperation operation)
    {
        _listOperation = operation;
        _listSignature = null; // 操作の後の状態を次の変更の通知で記録する
    }

    /// <summary>1つのタブを閉じた直後。空のタブ（画像・結び付け・履歴なし）は記録しない。</summary>
    private void OnTabClosed(TabDocument tab, int index, int? createdEmpty)
    {
        _listOperation = null;
        var history = _history.GetValueOrDefault(tab.Id);
        if (!tab.HasContent && tab.Source is null && history is null) return;
        Record(new ListOperation(false, tab, index, tab.Id, history, _pending.GetValueOrDefault(tab.Id), createdEmpty, false));
    }

    private void OnTabsClosed(IReadOnlyList<(TabDocument Tab, int Index)> closing, int selected, int? createdEmpty)
    {
        var batch = closing.Select(entry => new ClosedTab(entry.Tab, entry.Index,
            _history.GetValueOrDefault(entry.Tab.Id), _pending.GetValueOrDefault(entry.Tab.Id))).ToArray();
        var first = batch[0];
        Record(new ListOperation(false, first.Tab, first.Index, selected, null, null, createdEmpty, false, Batch: batch));
    }

    private CommandResult RestoreBatchClose(ListOperation op, IReadOnlyList<ClosedTab> batch, bool redo)
    {
        var model = _workspace.Model;
        var empty = op.CreatedEmpty;
        if (redo)
        {
            var all = batch.Count == model.Tabs.Count;
            if (!model.DeleteMany(batch.Select(entry => entry.Tab.Id).ToHashSet()))
                return CommandResult.Rejected("status.command.notApplicable", "command.notApplicable");
            model.ShowList();
            empty = all ? model.SelectedId : null;
        }
        else
        {
            foreach (var entry in batch)
            {
                model.Insert(entry.Tab, entry.Index);
                if (entry.History is { } history) _history[entry.Tab.Id] = history;
                if (entry.Pending is { } pending) _pending[entry.Tab.Id] = pending;
            }
            if (empty is int id) model.Remove(id);
            model.SelectTarget(op.PreviousSelected);
        }

        Record(op with { Undone = !redo, CreatedEmpty = empty });
        _mosaic = null;
        _resize = null;
        NotifyChanged();
        foreach (var entry in batch)
            if (entry.Pending is not null) NotifyPending(entry.Tab.Id);
        return CommandResult.Success(redo ? "status.tab.closedMany" : "status.list.closeManyUndone", batch.Count);
    }

    /// <summary>直前の一覧操作を戻す（redo=falseで戻す、trueでやり直す）。</summary>
    private CommandResult RestoreListOperation(ListOperation op, bool redo)
    {
        var model = _workspace.Model;
        if (op.Batch is { } batch) return RestoreBatchClose(op, batch, redo);
        if (op.MovedTo is int movedTo)
        {
            // 並べ替えは元の位置と選択へ戻し、やり直しで同じ位置へ移す（移したタブを選ぶ）。
            var position = redo ? movedTo : op.Index;
            model.Move(op.Tab.Id, position);
            if (!redo && model.Find(op.PreviousSelected) is not null) model.SelectTarget(op.PreviousSelected);
            Record(op with { Undone = !redo });
            NotifyChanged();
            return CommandResult.Success(redo ? "status.tab.moved" : "status.list.moveUndone", position + 1);
        }

        var number = op.Index + 1;
        var removing = op.Added != redo; // 追加の取り消し・閉じるのやり直しはタブを除く
        if (removing)
        {
            if (op.Added)
            {
                if (!model.Remove(op.Tab.Id)) return CommandResult.Rejected("status.command.notApplicable", "command.notApplicable");
                if (model.Find(op.PreviousSelected) is not null) model.SelectTarget(op.PreviousSelected);
            }
            else
            {
                model.Delete(op.Tab.Id);
                model.ShowList();
            }
            _history.Remove(op.Tab.Id);
            _pending.Remove(op.Tab.Id);
        }
        else
        {
            model.Insert(op.Tab, op.Index);
            if (op.CreatedEmpty is int empty && model.Find(empty) is { HasContent: false, Source: null } && !_history.ContainsKey(empty)) model.Remove(empty);
            model.SelectTarget(op.Tab.Id);
            if (op.History is { } history) _history[op.Tab.Id] = history;
            if (op.Pending is { } pending) _pending[op.Tab.Id] = pending;
        }
        // 最後の1つをやり直しで閉じたときは、作り直した空のタブを記録し直す。
        var createdEmpty = !op.Added && redo && model.Tabs.Count == 1 && model.Tabs[0].Id != op.Tab.Id ? model.Tabs[0].Id : op.CreatedEmpty;
        Record(op with { Undone = !redo, CreatedEmpty = createdEmpty });
        _mosaic = null;
        _resize = null;
        NotifyChanged();
        if (op.Pending is not null) NotifyPending(op.Tab.Id);
        var key = (op.Added, redo) switch
        {
            (true, false) => "status.list.addUndone",
            (true, true) => "status.list.addRedone",
            (false, false) => "status.list.closeUndone",
            _ => "status.list.closeRedone",
        };
        return CommandResult.Success(key, number);
    }

    /// <summary>直前の一覧操作の後の状態。並び・各タブの画像・一時注釈が変われば解除する（選択・表示モード・結び付けは含めない）。</summary>
    private string ListSignature() =>
        string.Join(",", _workspace.Model.Tabs.Select(t => $"{t.Id}:{t.Image?.Id}:{_pending.ContainsKey(t.Id)}"));

    private CommandResult Restore(CommandRequest request, bool redo)
    {
        // 直前の追加・閉じるは、一時注釈・画像の履歴より先に戻す（L1）。
        if (_listOperation is { } operation && operation.Undone == redo) return RestoreListOperation(operation, redo);
        // 一覧では一覧の操作だけを戻す。画像の履歴・一時注釈は画像表示で戻す（見えない画像を変えないため、2026-10-30の実機の報告）。
        if (_workspace.Model.IsListMode)
            return CommandResult.Rejected(redo ? "status.list.nothingToRedo" : "status.list.nothingToUndo", "list.historyInImage");
        var tab = Target(request);
        if (tab is null) return CommandResult.Rejected("status.tab.notFound", "tab.notFound");
        // 一時注釈は履歴にないため、元に戻すは注釈だけを捨てる。やり直しは注釈を残したまま拒否する（焼き込むとRedoが消えるため）。
        // 2026-10-28: 捨てた直後のやり直しは、同じ画像のままなら注釈を戻す（画像の履歴より先）。
        if (_pending.TryGetValue(tab.Id, out var pending))
        {
            if (redo) return CommandResult.Rejected("status.annotation.redoBlocked", "annotation.pending");
            SetPending(tab.Id, null);
            if (tab.Image is { } current) _undone = (tab.Id, pending, current.Id);
            return CommandResult.Success("status.annotation.discarded");
        }
        if (redo && _undone is { } undone && undone.Tab == tab.Id && tab.Image?.Id == undone.ImageId)
        {
            SetPending(tab.Id, undone.Annotation);
            return CommandResult.Success("status.annotation.restored");
        }
        if (!_history.TryGetValue(tab.Id, out var history) || !(redo ? history.CanRedo : history.CanUndo))
            return CommandResult.Rejected("status.history.empty", "history.empty");
        var entry = redo ? history.Redo() : history.Undo();
        _mosaic = null;
        _resize = null;
        var state = redo ? entry.After : entry.Before;
        tab.SetContent(state.Image, state.Source);
        NotifyChanged();
        return CommandResult.Success(redo ? "status.history.redone" : "status.history.undone", new TextRef("command." + entry.Label));
    }
    /// <summary>
    /// タブの一時注釈を焼き込む。注釈がなければnull。成功時は置換として履歴へ積み、注釈を破棄する。
    /// 予算超過・描画失敗では画像・履歴・Redo・注釈を保持し、呼び出し側は後続の処理を行わない。
    /// </summary>
    public CommandResult? Bake(TabDocument tab) => PendingOf(tab.Id) is null ? null : Atomic(() => BakeCore(tab) ?? CommandResult.Success("status.annotation.none"));
    private CommandResult? BakeCore(TabDocument tab)
    {
        if (PendingOf(tab.Id) is not { } annotation) return null;
        if (tab.Image is not { } image) { SetPending(tab.Id, null); return null; }
        IImagePixels baked;
        try
        {
            baked = _images.Render(image.Id, annotation);
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or InvalidOperationException or OutOfMemoryException)
        {
            return new(CommandResultKind.Failure, "status.annotation.failed", null, "annotation.failed");
        }
        var label = annotation switch
        {
            TextAnnotation => CommandIds.ToolText,
            BoxAnnotation => CommandIds.ToolBox,
            _ => CommandIds.ToolArrow,
        };
        if (!TryReplace(tab, baked, label))
            return CommandResult.Rejected("status.annotation.capacity", "image.capacity");
        _pending.Remove(tab.Id);
        NotifyPending(tab.Id);
        return CommandResult.Success("status.annotation.baked", new TextRef("command." + label));
    }

    /// <summary>
    /// 結び付けたファイルから変更したか（2026-10-20）。最後に読み込んだ・保存した時点と現在画像か一時注釈が違えば変更あり。
    /// 結び付けのないタブはfalse（新規の印は付けない）。Undoで読み込み時の画像へ戻れば変更なしに戻る。
    /// </summary>
    public bool IsModified(TabDocument tab) =>
        tab.Source is { } s && (tab.Image?.Id != s.SavedImage || !Equals(PendingOf(tab.Id), s.SavedPending));

    /// <summary>
    /// ファイルから読んだ画素で現在画像を置き換え、結び付けを付けて履歴へ1段積む。一時注釈は先に焼き込む（貼り付けと同じ）。
    /// 焼き込みの拒否・失敗、予算超過では画素を破棄し、画像・履歴・注釈を保持する。
    /// </summary>
    public CommandResult ReplaceFromFile(TabDocument tab, IImagePixels pixels, Func<Guid, FileBinding> binding) =>
        Atomic(() => ReplaceFromFileCore(tab, pixels, binding));
    private CommandResult ReplaceFromFileCore(TabDocument tab, IImagePixels pixels, Func<Guid, FileBinding> binding)
    {
        try
        {
            if (Bake(tab) is { Kind: not CommandResultKind.Success } blocked) { pixels.Dispose(); return blocked; }
        }
        catch { pixels.Dispose(); throw; }
        if (!TryReplace(tab, pixels, CommandIds.FileOpen, source: id => binding(id)))
            return CommandResult.Rejected("status.file.capacity", "image.capacity");
        return CommandResult.Success("status.file.loaded");
    }

    /// <summary>
    /// 一覧の保持（2026-11-15）: 前回の一覧の画像を、履歴のないタブとして右端に加える（起動時の空のタブが1つだけならそこへ入れる）。
    /// 一時注釈は焼き込まずに戻す。予算超過・確保前の拒否では画素を破棄してnull。直前の一覧操作には記録しない。
    /// </summary>
    public TabDocument? AddRestored(IImagePixels pixels, Func<Guid, FileBinding?> source, Annotation? pending)
    {
        var model = _workspace.Model;
        var reuse = model.Tabs is [{ HasContent: false, Source: null } only] && !_history.ContainsKey(only.Id) ? only : null;
        Guid id;
        try
        {
            if (!_images.TryAdd(pixels, Retained(-1, []), out id)) { pixels.Dispose(); return null; }
        }
        catch (MemoryAdmissionException) { pixels.Dispose(); return null; }
        catch { pixels.Dispose(); throw; }
        var tab = reuse ?? model.AddEmpty();
        tab.SetContent(new ImageContent(id, pixels.Width, pixels.Height), source(id));
        if (pending is not null) SetPending(tab.Id, pending);
        _listOperation = null;
        NotifyChanged();
        return tab;
    }

    /// <summary>
    /// 保存する完成画像。一時注釈があれば合成した新しい画素（owned=true、呼び出し側が破棄）、なければ保持画像の借用。
    /// 焼き込まず、画像・履歴・注釈は変えない。
    /// </summary>
    public IImagePixels? Compose(TabDocument tab, out bool owned)
    {
        owned = false;
        if (tab.Image is not { } image || _images.Find(image.Id) is not { } pixels) return null;
        if (PendingOf(tab.Id) is not { } pending) return pixels;
        owned = true;
        return _images.Render(image.Id, pending);
    }

    /// <summary>
    /// 保存した後の結び付けへ差し替える。履歴のうち同じ結び付けの状態も差し替え、Undoしても前の保存先へ戻らないようにする。
    /// 結び付けのなかったタブは、今の画像の状態だけを結び付ける（貼り付け前の状態は新規のまま）。
    /// </summary>
    public void Rebind(TabDocument tab, FileBinding next)
    {
        var old = tab.Source;
        var current = tab.Image?.Id;
        if (_history.TryGetValue(tab.Id, out var history))
            history.Map(s => (old is not null ? ReferenceEquals(s.Source, old) : s.Source is null && s.Image?.Id == current) ? s with { Source = next } : s);
        tab.SetContent(tab.Image, next);
        NotifyChanged();
    }

    /// <summary>指定タブの状態を差し替えた後も保持する画像ID（他タブの現在画像と履歴を含む）。</summary>
    private HashSet<Guid> Retained(int tabId, IEnumerable<TabContent> tabStates) =>
        _workspace.Model.Tabs.Where(t => t.Id != tabId).Select(t => t.Image?.Id)
            .Concat(_history.Where(h => h.Key != tabId).SelectMany(h => h.Value.States).Select(s => s.Image?.Id))
            .Concat(tabStates.Select(s => s.Image?.Id)).OfType<Guid>().ToHashSet();
    private bool _inOperation;
    private bool _changed;
    private readonly HashSet<int> _pendingNotifications = [];
    private void NotifyChanged()
    {
        if (_inOperation) _changed = true;
        else _workspace.NotifyChanged();
    }
    private void NotifyPending(int tabId)
    {
        if (_inOperation) _pendingNotifications.Add(tabId);
        else PendingChanged?.Invoke(this, tabId);
    }

    // 中間の履歴・画素は通知せず保持する。成功後に通知し、拒否・失敗時は操作前へ戻す。
    private CommandResult Atomic(Func<CommandResult> action)
    {
        if (_inOperation) return action();
        var model = _workspace.Model;
        var contents = model.Tabs.ToDictionary(t => t.Id, t => new TabContent(t.Image, t.Source));
        var histories = _history.ToDictionary(p => p.Key, p => p.Value.Clone());
        var pending = new Dictionary<int, Annotation>(_pending);
        var (mosaic, resize, selected, list) = (_mosaic, _resize, model.SelectedId, model.IsListMode);
        _inOperation = true;
        _changed = false;
        _pendingNotifications.Clear();
        CommandResult? result = null;
        try
        {
            try { result = action(); }
            catch (MemoryAdmissionException ex) { result = CommandResult.Rejected(ex.ErrorCode == "image.tooLarge" ? "status.paste.tooLarge" : "status.memory.rejected", ex.ErrorCode); }
            catch (OutOfMemoryException) { result = new(CommandResultKind.Failure, "status.memory.failed", null, "memory.allocationFailed"); }
            return result;
        }
        finally
        {
            if (result?.Kind != CommandResultKind.Success)
            {
                foreach (var tab in model.Tabs.Where(t => !contents.ContainsKey(t.Id)).ToArray()) model.Delete(tab.Id);
                foreach (var (id, state) in contents) model.Find(id)!.SetContent(state.Image, state.Source);
                _history.Clear();
                foreach (var (id, history) in histories) _history.Add(id, history);
                _pending.Clear();
                foreach (var (id, annotation) in pending) _pending.Add(id, annotation);
                (_mosaic, _resize) = (mosaic, resize);
                model.SelectTarget(selected);
                if (model.IsListMode != list) model.ToggleList();
                _changed = false;
                _pendingNotifications.Clear();
            }
            _inOperation = false;
            OnChanged(this, EventArgs.Empty);
            var notifications = _pendingNotifications.ToArray();
            _pendingNotifications.Clear();
            if (_changed) _workspace.NotifyChanged();
            foreach (var id in notifications) PendingChanged?.Invoke(this, id);
        }
    }
    private void OnChanged(object? sender, EventArgs e)
    {
        if (_inOperation) return;
        if (_listOperation is not null)
        {
            var signature = ListSignature();
            if (_listSignature is null) _listSignature = signature;
            else if (_listSignature != signature) _listOperation = null;
        }
        foreach (var id in _history.Keys.Where(id => _workspace.Model.Find(id) is null).ToArray()) _history.Remove(id);
        foreach (var id in _pending.Keys.Where(id => _workspace.Model.Find(id)?.Image is null).ToArray()) _pending.Remove(id);
        var ids = _workspace.Model.Tabs.Select(t => t.Image?.Id)
            .Concat(_history.Values.SelectMany(h => h.States).Select(s => s.Image?.Id)).OfType<Guid>().ToHashSet();
        // 直前の一覧操作で取っておいたタブの画素は、解除するまで解放しない。
        if (_listOperation?.Batch is { } batch)
        {
            foreach (var entry in batch)
            {
                if (_workspace.Model.Find(entry.Tab.Id) is not null) continue;
                if (entry.Tab.Image is { } kept) ids.Add(kept.Id);
                if (entry.History is { } history) ids.UnionWith(history.States.Select(s => s.Image?.Id).OfType<Guid>());
            }
        }
        else if (_listOperation is { } op && _workspace.Model.Find(op.Tab.Id) is null)
        {
            if (op.Tab.Image is { } kept) ids.Add(kept.Id);
            if (op.History is { } history) ids.UnionWith(history.States.Select(s => s.Image?.Id).OfType<Guid>());
        }
        _images.RetainOnly(ids);
    }
    public void Dispose()
    {
        _workspace.Changed -= OnChanged;
        _history.Clear();
        _pending.Clear();
        _undone = null;
        _listOperation = null;
        if (_workspace.TabClosed == OnTabClosed) _workspace.TabClosed = null;
        _workspace.TabMoved = null;
        _workspace.TabsClosed = null;
        _mosaic = null;
        _resize = null;
        _images.Dispose();
    }
}
