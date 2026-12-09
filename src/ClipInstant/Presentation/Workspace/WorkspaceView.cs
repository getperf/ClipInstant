using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Editing;
using ClipInstant.Domain.Workspace;
using ClipInstant.Presentation.Annotations;
using ClipInstant.Presentation.Localization;
using ClipInstant.Presentation.Theming;

namespace ClipInstant.Presentation.Workspace;

/// <summary>画像表示と一覧表示を切り替える領域。実画像をIDから借用して描画する。</summary>
public sealed class WorkspaceView : Panel, IThemedControl
{
    private readonly ImageCanvas _canvas = new() { Dock = DockStyle.Fill };
    /// <summary>縮小画像の大きさ（論理px、小・中・大・特大の試作値、L1）。</summary>
    internal static readonly Size[] ThumbnailSizes = [new(128, 112), new(176, 150), new(256, 214), new(384, 310)];
    private const int DefaultThumbnailStep = 1;
    private readonly ThumbnailList _list = new() { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(12), Visible = false };
    // 一覧の縮小画像（画像IDと表示域の寸法ごと）。描くたびに元画像から縮小しないよう保持する（L1）。
    /// <summary>縮小画像。一時注釈を合成するので、画像ID・一時注釈・寸法ごとに保持する。</summary>
    private readonly Dictionary<(Guid Image, Annotation? Pending, Size Area), Bitmap> _thumbnails = [];
    private readonly Dictionary<int, float> _zooms = []; // タブごとの表示倍率（表示状態。画像が変わっても維持する）
    private ThemePalette _palette = ThemePalette.Light;
    private Localizer? _text;
    private WorkspaceModel? _model;
    private (int Tab, Guid? Image) _shown;
    private HashSet<int> _knownTabs = []; // 直前の描画にあったタブ。新しいタブ（貼り付け・開く）と既存のタブへの切替を分ける
    private Size? _shownSize;
    private string? _listSignature;
    private bool _listShown;
    private int _thumbnailStep = DefaultThumbnailStep;
    private readonly ReorderDrag _drag;

    public WorkspaceView()
    {
        Controls.Add(_canvas);
        Controls.Add(_list);

        // 画像上の右クリックは範囲編集用（ui-shell.md）。共通右クリックはタブとサムネイルだけ。
        _canvas.SelectionChanged += (_, _) => SelectionChanged?.Invoke(this, EventArgs.Empty);
        _canvas.ContextRequested += (_, p) => ImageContextRequested?.Invoke(this, p);
        _canvas.WheelZoomRequested += (_, e) => WheelZoomRequested?.Invoke(this, e);
        _list.WheelZoomRequested += (_, direction) => WheelZoomRequested?.Invoke(this, (direction, Point.Empty));
        // ドラッグでの並べ替え（L1）。線は並びの上（この領域）に置く。
        _drag = new ReorderDrag(this, vertical: true, () => _list.RectangleToScreen(_list.ClientRectangle), TileSlotAt, ScrollList);
        _drag.Dropped += (_, e) =>
        {
            if (_model is { } model && e.From < model.Tabs.Count) ItemMoveRequested?.Invoke(this, (model.Tabs[e.From].Id, e.To));
        };
        // ウィンドウの外へ出たら他アプリへのドラッグ（暫定L3）。
        _drag.DragOut = from =>
        {
            if (_model is { } model && from < model.Tabs.Count) ItemDragOutRequested?.Invoke(this, model.Tabs[from].Id);
        };
    }

    /// <summary>一覧のタイルをウィンドウの外へドラッグした（暫定L3）。つかんだタブ。</summary>
    public event EventHandler<int>? ItemDragOutRequested;

    /// <summary>試験用: タイルをウィンドウの外へ出したときと同じ通知を出す。</summary>
    internal void RaiseDragOutForCheck(int id) => ItemDragOutRequested?.Invoke(this, id);

    /// <summary>一覧のドラッグでの並べ替え。タブと移した後の位置。</summary>
    public event EventHandler<(int Id, int Index)>? ItemMoveRequested;

    /// <summary>
    /// 一覧の並べ替えの挿入位置（画面座標）。最も近いタイルの中央より左なら前、右なら後ろ。線はタイルの間に置く。
    /// </summary>
    internal (int Slot, Rectangle Marker)? TileSlotAt(Point screen)
    {
        var tiles = _list.Controls.Cast<ThumbnailTile>().ToList();
        if (tiles.Count == 0) return null;
        var at = _list.PointToClient(screen);
        static int Distance(Rectangle r, Point p) =>
            Math.Max(Math.Max(r.Left - p.X, p.X - r.Right), 0) + Math.Max(Math.Max(r.Top - p.Y, p.Y - r.Bottom), 0) * 4;
        var (tile, index) = tiles.Select((t, i) => (t, i)).MinBy(p => Distance(p.t.Bounds, at));
        var after = at.X > tile.Left + tile.Width / 2;
        var gap = tile.Margin.Horizontal;
        var x = after ? tile.Right + gap / 2 : tile.Left - gap / 2;
        var width = LogicalToDeviceUnits(3);
        return (index + (after ? 1 : 0), _list.RectangleToScreen(new Rectangle(x - width / 2, tile.Top, width, tile.Height)));
    }

    private bool ScrollList(int direction)
    {
        var before = _list.AutoScrollPosition;
        _list.AutoScrollPosition = new Point(-before.X, -before.Y + direction * LogicalToDeviceUnits(40));
        return _list.AutoScrollPosition != before;
    }

    /// <summary>縮小画像の大きさの段階（0=小、1=中、2=大、3=特大）。</summary>
    public int ThumbnailStep => _thumbnailStep;

    /// <summary>一覧の縮小画像を1段大きく（direction&gt;0）・小さく（&lt;0）する。0は既定（中）に戻す。端では変えない。変わればtrue。</summary>
    public bool StepThumbnail(int direction) =>
        SetThumbnailStep(direction == 0 ? DefaultThumbnailStep : _thumbnailStep + Math.Sign(direction));

    /// <summary>縮小画像の大きさの段階を設定する（設定の値・ズーム操作）。範囲外は端に収める。変わればtrue。</summary>
    public bool SetThumbnailStep(int step)
    {
        var next = Math.Clamp(step, 0, ThumbnailSizes.Length - 1);
        if (next == _thumbnailStep)
        {
            return false;
        }

        _thumbnailStep = next;
        ClearThumbnails();
        _list.SuspendLayout();
        foreach (Control tile in _list.Controls)
        {
            tile.Size = TileSize;
        }

        _list.ResumeLayout();
        ScrollToSelectedTile();
        return true;
    }

    private Size TileSize => new(LogicalToDeviceUnits(ThumbnailSizes[_thumbnailStep].Width), LogicalToDeviceUnits(ThumbnailSizes[_thumbnailStep].Height));

    /// <summary>
    /// 一覧のキー（矢印・Home・End）で次に選ぶタブ。左右は前後、上下は窓の幅で決まる隣の行のうち横位置が最も近いタイル。端ではnull。
    /// </summary>
    public int? TileNeighbor(int id, Keys key)
    {
        if (_model is not { IsListMode: true } model) return null;
        var tiles = _list.Controls.Cast<ThumbnailTile>().ToList();
        var index = model.IndexOf(id);
        if (index < 0 || tiles.Count != model.Tabs.Count) return null;
        int? target = key switch
        {
            Keys.Left => index > 0 ? index - 1 : null,
            Keys.Right => index < tiles.Count - 1 ? index + 1 : null,
            Keys.Home => 0,
            Keys.End => tiles.Count - 1,
            Keys.Up or Keys.Down => VerticalNeighbor(tiles, index, key == Keys.Down),
            _ => null,
        };
        return target is int t ? model.Tabs[t].Id : null;
    }

    private static int? VerticalNeighbor(List<ThumbnailTile> tiles, int index, bool down)
    {
        var current = tiles[index].Bounds;
        var rows = tiles.Select(t => t.Top).Where(top => down ? top > current.Top : top < current.Top).ToList();
        if (rows.Count == 0) return null;
        var row = down ? rows.Min() : rows.Max();
        var center = current.Left + current.Width / 2;
        return tiles.Select((t, i) => (t, i)).Where(p => p.t.Top == row)
            .MinBy(p => Math.Abs(p.t.Left + p.t.Width / 2 - center)).i;
    }

    /// <summary>表示中タブの倍率。</summary>
    public float Zoom => _model is null ? 1f : _zooms.GetValueOrDefault(_model.Selected.Id, 1f);

    /// <summary>画像表示中で画像があるときだけズームできる。</summary>
    public bool CanZoom => _model is { IsListMode: false } && _canvas.ImageSize is not null;

    /// <summary>表示中の画像全体が収まる倍率（100%を超えない）。</summary>
    public float FitZoom => _canvas.ImageSize is { } size ? ZoomSteps.Fit(size, _canvas.Size) : 1f;

    /// <summary>Ctrl+ホイール。方向とカーソル位置（キャンバスのクライアント座標）。</summary>
    public event EventHandler<(int Direction, Point Anchor)>? WheelZoomRequested;

    /// <summary>表示中タブの倍率を変える。anchorの下の画像位置を保つ。選択は画像座標なので変わらない。</summary>
    public void SetZoom(float zoom, Point? anchor = null)
    {
        if (_model is null || !CanZoom)
        {
            return;
        }

        zoom = Math.Clamp(zoom, ZoomSteps.Min, ZoomSteps.Max);
        _zooms[_model.Selected.Id] = zoom;
        _canvas.SetZoom(zoom, anchor);
    }

    /// <summary>表示中の実画像上の選択（画像座標）。一覧表示中は使わない。</summary>
    public PixelRect? Selection => _model is { IsListMode: false } ? _canvas.Selection : null;

    public event EventHandler? SelectionChanged;

    public event EventHandler? SelectionCompleted
    {
        add => _canvas.SelectionCompleted += value;
        remove => _canvas.SelectionCompleted -= value;
    }

    public event EventHandler? InteractionInterrupted
    {
        add => _canvas.InteractionInterrupted += value;
        remove => _canvas.InteractionInterrupted -= value;
    }

    /// <summary>画像上の右クリック。選択の外なら選択を解除してから発生する。</summary>
    public event EventHandler<Point>? ImageContextRequested;

    public void ClearSelection() => _canvas.ClearSelection();

    /// <summary>選択を画像全体にする（Ctrl+A）。一覧・画像なしではfalse。</summary>
    public bool SelectAll() => _model is { IsListMode: false } && _canvas.SelectAll();

    /// <summary>寸法が変わっても表示位置を保つ（リサイズ中、2026-10-19）。タブが変わったときは左上へ戻す。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool KeepScrollOnResize { get; set; }

    /// <summary>実画像上で通常の選択を始める押下（ツールの待機・一時注釈の操作を除く）。</summary>
    public event EventHandler? ImagePressed
    {
        add => _canvas.ImagePressed += value;
        remove => _canvas.ImagePressed -= value;
    }

    internal ImageCanvas Canvas => _canvas;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<Guid, Bitmap?>? ImageLookup { get; set; }

    /// <summary>タブの一時注釈（一覧の縮小画像へ合成する、2026-11-15）。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<TabDocument, Annotation?>? PendingLookup { get; set; }

    /// <summary>縮小画像へ一時注釈を描く描画処理（画面・出力と同じ）。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IAnnotationPainter? ThumbnailPainter { get; set; }

    public event EventHandler<int>? ItemClicked;

    public event EventHandler<int>? ItemDoubleClicked;

    public event EventHandler<(int Id, Point ScreenPoint)>? ItemRightClicked;

    private readonly HashSet<int> _selectedTiles = [];
    private int[] _selectionOrder = [];
    private int _selectionFocus;
    private int _selectionAnchor;

    public IReadOnlyList<int> SelectedTiles => _selectionOrder.Where(_selectedTiles.Contains).ToArray();

    public void SelectAllTiles()
    {
        if (_model is not { IsListMode: true } model || _text is null) return;
        _selectedTiles.UnionWith(_selectionOrder);
        RebuildList(model, _text);
    }

    public void SelectTile(int id, Keys modifiers)
    {
        if (modifiers == Keys.Shift)
        {
            var start = Array.IndexOf(_selectionOrder, _selectionAnchor);
            var end = Array.IndexOf(_selectionOrder, id);
            _selectedTiles.Clear();
            for (var i = Math.Min(start, end); i <= Math.Max(start, end); i++)
                _selectedTiles.Add(_selectionOrder[i]);
        }
        else
        {
            if (modifiers != Keys.Control) _selectedTiles.Clear();
            if (!_selectedTiles.Add(id)) _selectedTiles.Remove(id);
            _selectionAnchor = id;
        }
        _selectionFocus = id;
    }

    public void Render(WorkspaceModel model, Localizer text)
    {
        _model = model;
        _text = text;
        PruneZooms(model);
        var known = _knownTabs;
        _knownTabs = model.Tabs.Select(t => t.Id).ToHashSet();
        _list.Visible = model.IsListMode;
        _canvas.Visible = !model.IsListMode;
        var fromList = _listShown && !model.IsListMode;
        _listShown = model.IsListMode;
        if (model.IsListMode)
        {
            var order = model.Tabs.Select(tab => tab.Id).ToArray();
            if (!_selectionOrder.SequenceEqual(order) || _selectionFocus != model.SelectedId)
            {
                _selectionOrder = order;
                SelectTile(model.SelectedId, Keys.None);
            }
            RebuildList(model, text);
            return;
        }

        _listSignature = null;
        _selectionOrder = [];

        var tab = model.Selected;
        // タブや画像が変わったら（切替・貼り付け・切り抜き・Undo/Redo・注釈の焼き込み）選択を解除する。
        // 左上へ戻すのはタブか寸法が変わったときだけ（焼き込みは寸法を変えないので表示位置を保つ、ui probeの所見）。
        var shown = (tab.Id, tab.Image?.Id);
        var changed = shown != _shown;
        var size = Dimensions(tab);
        // 一覧から画像表示へ移るときは経路によらず全体表示（あふれる画像は収まる倍率、収まる画像は100%）にして左上から表示する（L1）。
        if (fromList && size is { } fit)
        {
            _zooms[tab.Id] = ZoomSteps.Fit(fit, ClientSize);
        }
        // 画像表示の中で既存のタブへ切り替えたとき、保った倍率であふれるなら全体表示にする（2026-11-06）。
        // 新しいタブへの貼り付け・開くは切替に含めず、倍率を保つ。
        else if (tab.Id != _shown.Tab && known.Contains(tab.Id) && size is { } shownSize)
        {
            var scaled = ZoomSteps.Scaled(shownSize, _zooms.GetValueOrDefault(tab.Id, 1f));
            if (scaled.Width > ClientSize.Width || scaled.Height > ClientSize.Height)
                _zooms[tab.Id] = ZoomSteps.Fit(shownSize, ClientSize);
        }

        var resetView = fromList || tab.Id != _shown.Tab || (size != _shownSize && !KeepScrollOnResize);
        if (tab.Id != _shown.Tab)
        {
            _canvas.DiscardTextEdit();
        }

        _shown = shown;
        _shownSize = size;
        if (changed)
        {
            _canvas.ClearSelection();
        }

        _canvas.Show(() => BitmapFor(tab), text.T("image.empty.hint"), resetView,
            selectable: tab.Image is not null, zoom: _zooms.GetValueOrDefault(tab.Id, 1f));
    }

    /// <summary>言語切替では表示文字列だけを更新し、スクロール・選択・表示モードを保つ。</summary>
    public void ApplyTexts(Localizer text)
    {
        if (_model is null)
        {
            return;
        }

        _text = text;
        if (_model.IsListMode)
        {
            RebuildList(_model, text);
        }
        else
        {
            _canvas.SetTexts(text.T("image.empty.hint"));
        }
    }

    public void ApplyTheme(ThemePalette palette)
    {
        _palette = palette;
        BackColor = palette.Canvas;
        _list.BackColor = palette.Canvas;
        _drag.MarkerColor = palette.Accent;
        _canvas.ApplyTheme(palette);
        foreach (Control c in _list.Controls)
        {
            ((ThumbnailTile)c).ApplyTheme(palette);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ClearThumbnails();
            _drag.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>ファイルを結び付けたタブの表示名。nullなら「画像 n」。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<TabDocument, string?>? TabTitle { get; set; }

    private void RebuildList(WorkspaceModel model, Localizer text)
    {
        // ファイルを結び付けたタブはファイル名（変更ありは「*」付き、2026-10-20）で示す。
        var captions = model.Tabs.Select((tab, i) => TabTitle?.Invoke(tab) is { } title
            ? Dimensions(tab) is { } d ? text.T("list.item.named", [title, d.Width, d.Height]) : title
            : Dimensions(tab) is { } s
            ? text.T("list.item", [i + 1, s.Width, s.Height])
            : text.T("list.item.empty", [i + 1])).ToList();
        var pending = model.Tabs.ToDictionary(t => t.Id, t => t.Image is null ? null : PendingLookup?.Invoke(t));
        var signature = string.Join(",", model.Tabs.Select(t => $"{t.Id}:{t.Image?.Id}:{pending[t.Id]?.GetHashCode()}")) + "|" + string.Join("|", captions);
        if (signature == _listSignature)
        {
            // 選択だけの変化ではタイルを作り直さない（ダブルクリックの判定を保つ）。
            var tiles = _list.Controls.Cast<ThumbnailTile>().ToList();
            for (var i = 0; i < tiles.Count; i++)
            {
                tiles[i].Current = model.Tabs[i].Id == model.SelectedId;
                tiles[i].Selected = _selectedTiles.Contains(model.Tabs[i].Id);
            }

            ScrollToSelectedTile();
            return;
        }

        _listSignature = signature;
        var shown = model.Tabs.Where(t => t.Image is not null).Select(t => (t.Image!.Id, pending[t.Id])).ToHashSet();
        foreach (var key in _thumbnails.Keys.Where(k => !shown.Contains((k.Image, k.Pending))).ToList())
        {
            _thumbnails[key].Dispose();
            _thumbnails.Remove(key);
        }

        var scroll = _list.AutoScrollPosition;
        _list.SuspendLayout();
        foreach (Control old in _list.Controls.Cast<Control>().ToList())
        {
            old.Dispose();
        }

        for (var i = 0; i < model.Tabs.Count; i++)
        {
            var tab = model.Tabs[i];
            var tile = new ThumbnailTile(area => ThumbnailFor(tab, area), captions[i])
            {
                // 空のタイルは貼り付け先の受け皿として案内を出す（L1）。
                Hint = Dimensions(tab) is null ? text.T("image.empty.hint") : null,
                Current = tab.Id == model.SelectedId,
                Selected = _selectedTiles.Contains(tab.Id),
                Size = TileSize,
                Margin = new Padding(LogicalToDeviceUnits(6)),
            };
            tile.ApplyTheme(_palette);
            _drag.Attach(tile, i);
            tile.MouseUp += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    if (_drag.Consumed) return;
                    ItemClicked?.Invoke(this, tab.Id);
                }
                else if (e.Button == MouseButtons.Right)
                {
                    ItemRightClicked?.Invoke(this, (tab.Id, tile.PointToScreen(e.Location)));
                }
            };
            tile.DoubleClick += (_, _) => ItemDoubleClicked?.Invoke(this, tab.Id);
            _list.Controls.Add(tile);
        }

        _list.ResumeLayout();
        _list.AutoScrollPosition = new Point(-scroll.X, -scroll.Y);
        ScrollToSelectedTile();
    }

    /// <summary>選択中のタイルが見える位置へスクロールする（貼り付け・開く・選択の変更、L1）。</summary>
    private void ScrollToSelectedTile()
    {
        if (_list.Controls.Cast<ThumbnailTile>().FirstOrDefault(t => t.Current) is { } tile)
        {
            _list.ScrollControlIntoView(tile);
        }
    }

    /// <summary>表示域に収まる縮小画像（拡大しない）。一時注釈があれば合成する（完成画像と同じ見た目、2026-11-15）。画像ID・一時注釈・寸法ごとに保持する。</summary>
    internal Bitmap? ThumbnailFor(TabDocument tab, Size area)
    {
        if (area.Width <= 0 || area.Height <= 0 || tab.Image is not { } image || BitmapFor(tab) is not { } source) return null;
        var pending = ThumbnailPainter is null ? null : PendingLookup?.Invoke(tab);
        if (_thumbnails.TryGetValue((image.Id, pending, area), out var cached)) return cached;
        var scale = Math.Min(1.0, Math.Min((double)area.Width / source.Width, (double)area.Height / source.Height));
        var thumbnail = new Bitmap(Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)));
        using (var g = Graphics.FromImage(thumbnail))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(source, new Rectangle(Point.Empty, thumbnail.Size));
            if (pending is not null)
            {
                g.ScaleTransform((float)thumbnail.Width / source.Width, (float)thumbnail.Height / source.Height);
                ThumbnailPainter!.Draw(g, pending);
            }
        }

        _thumbnails[(image.Id, pending, area)] = thumbnail;
        return thumbnail;
    }

    private void ClearThumbnails()
    {
        foreach (var bitmap in _thumbnails.Values) bitmap.Dispose();
        _thumbnails.Clear();
    }

    private static Size? Dimensions(TabDocument tab) => tab.Image is { } image ? new Size(image.Width, image.Height) : null;

    private Bitmap? BitmapFor(TabDocument tab) => tab.Image is { } image ? ImageLookup?.Invoke(image.Id) : null;

    private void PruneZooms(WorkspaceModel model)
    {
        foreach (var id in _zooms.Keys.Where(id => model.Find(id) is null).ToList())
        {
            _zooms.Remove(id);
        }
    }
}

/// <summary>画像上の注釈ツールの待機。切り抜き待機はMainFormが別に扱う。</summary>
public enum AnnotationTool
{
    None,
    Arrow,
    Text,
    Box,
}

/// <summary>
/// 単画像の表示。左上に置き、大きければスクロールする。倍率は表示だけの状態で、選択・切り抜き・コピーは画像の画素座標で扱う。
/// 実画像上の左ドラッグは矩形選択（始点・終点の画素を含む）、クリックだけなら選択解除。選択は表示用の一時状態。
/// 2026-10-17: 注釈ツール（矢印・文字）の待機中は、ドラッグで矢印を描く／クリックかドラッグで文字入力を始める（1回で待機を終える）。
/// 一時注釈はApplicationが持ち、ここでは表示・選択・ハンドル操作・入力欄だけを扱う。外側の押下は選択解除だけで、そのまま通常の操作に続く。
/// </summary>
internal sealed class ImageCanvas : Panel
{
    private enum Grab
    {
        None,
        Start,
        End,
        Body,
        // 四角の角（BoxAnnotation.MoveCornerの番号の順）
        TopLeft,
        TopRight,
        BottomRight,
        BottomLeft,
    }

    private IAnnotationPainter? _painter;
    private Annotation? _pending;
    private bool _pendingSelected;
    private Grab _grab;
    private Annotation? _grabOrigin;
    private Point _grabPress;
    private ImagePoint? _arrowStart;
    private ImagePoint _arrowEnd;
    private Point _arrowPress;
    private Point? _boxStart; // 四角のドラッグ中だけ値を持つ画素
    private Point _boxEnd;
    private Point _boxPress;
    private Point? _textPress;
    private TextEditorOverlay? _editor;
    private TextAnnotation? _reopened; // ダブルクリックで入力し直している元の文字。取消で戻す
    private string _textHint = string.Empty;
    private Func<Bitmap?>? _image;
    private string _emptyHint = string.Empty;
    private ThemePalette _palette = ThemePalette.Light;
    private bool _selectable;
    private Point? _anchor; // 押下位置の画像座標。押下中だけ値を持つ
    private Point _pressed;
    private bool _spaceHeld;
    private Point? _scrollLast; // スクロールのドラッグ中だけ値を持つ画面座標
    private Point _scrollPress;
    private bool _scrollMoved;
    private Point? _rightPress; // 右ボタンの押下中だけ値を持つ画面座標（離したときにメニューかスクロールかを決める）
    private Point _rightLast;
    private bool _rightScrolling;
    private bool _dragging;
    private Bitmap? _scaled; // 縮小表示用の再利用画像（ドラッグ中の再描画を軽くする）
    private Bitmap? _scaledSource;

    public ImageCanvas()
    {
        AutoScroll = true;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Cross;
        // Spaceを画像の表示部で受けるため、ここではIMEを使わない。文字の入力欄は従来どおり（TextEditorOverlayがNoControl）。
        ImeMode = ImeMode.Disable;
    }

    public PixelRect? Selection { get; private set; }

    private PixelRect? _flash;
    private System.Windows.Forms.Timer? _flashTimer;

    /// <summary>
    /// 画像のスクロール（2026-10-22）。Spaceを押している間か、このツールを選んだ後の1回は、左ドラッグで表示をスクロールする。
    /// 押した瞬間に判定し、途中では切り替えない。選択・一時注釈・履歴は変えない。
    /// </summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool ScrollArmed
    {
        get;
        set
        {
            field = value;
            UpdateIdleCursor();
        }
    }

    public bool CanScroll => _selectable && _image?.Invoke() is not null && (HorizontalScroll.Visible || VerticalScroll.Visible);

    public bool ScrollReady => (_spaceHeld || ScrollArmed) && _editor is null && CanScroll;

    /// <summary>スクロールのドラッグを終えた。動かしたか（ドラッグの判定量以上）を渡す。</summary>
    public event EventHandler<bool>? ScrollEnded;

    /// <summary>押下で画像の表示部がフォーカスを取る直前。設定バーの欄の確定していない入力を戻すために使う。</summary>
    public event EventHandler? FocusTaking;

    /// <summary>大きさを調整できる直前のモザイクの範囲（2026-10-19）。選択とは別の枠で示し、画像には含めない。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public PixelRect? MosaicFrame
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Invalidate();
        }
    }

    public float Zoom { get; private set; } = 1f;

    public Size? ImageSize => _image?.Invoke()?.Size;

    public event EventHandler? SelectionChanged;

    public event EventHandler? SelectionCompleted;
    public event EventHandler? InteractionInterrupted;

    public event EventHandler? ImagePressed;

    public event EventHandler<Point>? ContextRequested;

    /// <summary>Ctrl+ホイール。方向（+1拡大／-1縮小）と、倍率変更で動かさないクライアント座標。</summary>
    public event EventHandler<(int Direction, Point Anchor)>? WheelZoomRequested;

    /// <summary>画面の操作で一時注釈を置く・動かす・取り除く（文字の入力し直し）。Applicationへ渡して反映してもらう。</summary>
    public event EventHandler<Annotation?>? PendingUpdated;

    /// <summary>注釈ツールの待機を1回使い終えた（矢印を描いた、文字入力を始めた）。</summary>
    public event EventHandler? ToolConsumed;

    /// <summary>一時注釈の選択・文字入力の開始と終了。</summary>
    public event EventHandler? AnnotationStateChanged;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public AnnotationTool Tool
    {
        get;
        set
        {
            field = value;
            if (value != AnnotationTool.Arrow && _arrowStart is not null)
            {
                _arrowStart = null;
                Capture = false;
                Invalidate();
            }

            if (value != AnnotationTool.Box && _boxStart is not null)
            {
                _boxStart = null;
                Capture = false;
                Invalidate();
            }

            _textPress = value == AnnotationTool.Text ? _textPress : null;
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<ArrowStyle> ArrowDefaults { get; set; } = () => ArrowStyle.Default;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<BoxStyle> BoxDefaults { get; set; } = () => BoxStyle.Default;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<TextStyle> TextDefaults { get; set; } = () => TextStyle.Default;

    public void SetPainter(IAnnotationPainter? painter, string textHint)
    {
        _painter = painter;
        _textHint = textHint;
    }

    /// <summary>表示中タブの一時注釈（Applicationの値）。nullなら選択も解く。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Annotation? Pending
    {
        get => _pending;
        set
        {
            if (_grab != Grab.None)
            {
                _grab = Grab.None;
                Capture = false;
            }

            _pending = value;
            if (value is null)
            {
                _pendingSelected = false;
            }

            Invalidate();
        }
    }

    public bool PendingSelected => _pending is not null && _pendingSelected;

    public bool IsEditingText => _editor is not null;

    /// <summary>入力中の文字の書式（設定バーの変更を反映する）。入力中でなければnull。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public TextStyle? EditingStyle
    {
        get => _editor?.Style;
        set
        {
            if (_editor is not null && value is not null)
            {
                _editor.Style = value;
            }
        }
    }

    internal TextEditorOverlay? Editor => _editor;

    public void SelectPending(bool selected)
    {
        if (_pending is null || _pendingSelected == selected)
        {
            return;
        }

        _pendingSelected = selected;
        Invalidate();
        AnnotationStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>入力を終えて一時注釈にする（空なら取消）。他のコマンドの前に呼ぶ。</summary>
    public void CommitTextEdit()
    {
        if (_editor is not { } editor)
        {
            return;
        }

        _editor = null;
        _reopened = null;
        var origin = AutoScrollPosition;
        var at = editor.TextOrigin;
        var text = editor.InputText;
        var position = new ImagePoint(MathF.Round((at.X - origin.X) / Zoom), MathF.Round((at.Y - origin.Y) / Zoom));
        var style = editor.Style;
        Controls.Remove(editor);
        editor.Dispose();
        Focus();
        if (text.Length > 0)
        {
            _pendingSelected = true;
            PendingUpdated?.Invoke(this, new TextAnnotation(text, position, style));
        }

        AnnotationStateChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    /// <summary>タブが変わった後の入力欄は対象を失うため捨てる（通常はコマンドの前に入力を終えている）。</summary>
    public void DiscardTextEdit()
    {
        if (_editor is null)
        {
            return;
        }

        Controls.Remove(_editor);
        _editor.Dispose();
        _editor = null;
        _reopened = null;
        AnnotationStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>入力を取り消す。入力し直していた文字は元に戻す。</summary>
    public void CancelTextEdit()
    {
        if (_editor is not { } editor)
        {
            return;
        }

        _editor = null;
        Controls.Remove(editor);
        editor.Dispose();
        Focus();
        if (_reopened is { } original)
        {
            _reopened = null;
            _pendingSelected = true;
            PendingUpdated?.Invoke(this, original);
        }

        AnnotationStateChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    public void Show(Func<Bitmap?> image, string emptyHint, bool resetScroll, bool selectable, float zoom)
    {
        _image = image;
        _emptyHint = emptyHint;
        _selectable = selectable;
        Zoom = zoom;

        AutoScrollMinSize = image() is { } bitmap ? ZoomSteps.Scaled(bitmap.Size, zoom) : Size.Empty;
        if (resetScroll)
        {
            AutoScrollPosition = Point.Empty;
        }

        Invalidate();
    }

    /// <summary>倍率を変える。anchor（既定は表示域の中央）の下にある画像の位置を保つようにスクロールする。</summary>
    public void SetZoom(float zoom, Point? anchor = null)
    {
        if (_image?.Invoke() is not { } image)
        {
            return;
        }

        var a = anchor ?? new Point(ClientSize.Width / 2, ClientSize.Height / 2);
        var origin = AutoScrollPosition;
        float ix = (a.X - origin.X) / Zoom, iy = (a.Y - origin.Y) / Zoom;
        Zoom = zoom;
        AutoScrollMinSize = ZoomSteps.Scaled(image.Size, zoom);
        AutoScrollPosition = new Point(Math.Max(0, (int)Math.Round(ix * zoom - a.X)), Math.Max(0, (int)Math.Round(iy * zoom - a.Y)));
        Invalidate();
    }

    /// <summary>選択を画像全体にする（2026-10-25）。選べない表示（空タブ・一覧）ではfalse。</summary>
    public bool SelectAll()
    {
        if (!_selectable || _image?.Invoke() is not { } image) return false;
        _anchor = null;
        _dragging = false;
        Capture = false;
        var all = new PixelRect(0, 0, image.Width, image.Height);
        if (Selection == all) return true;
        Selection = all;
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// 画像全体をコピーしたことを、全体を囲む強調色の枠で短く示す（2026-10-25）。選択とは別の表示で、画像には含めない。
    /// </summary>
    public void FlashWholeFrame()
    {
        if (_image?.Invoke() is not { } image) return;
        _flash = new PixelRect(0, 0, image.Width, image.Height);
        _flashTimer ??= CreateFlashTimer();
        _flashTimer.Stop();
        _flashTimer.Start();
        Invalidate();
    }

    internal bool FlashingForCheck => _flash is not null;

    private System.Windows.Forms.Timer CreateFlashTimer()
    {
        var timer = new System.Windows.Forms.Timer { Interval = 600 };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _flash = null;
            Invalidate();
        };
        return timer;
    }

    public void ClearSelection()
    {
        _anchor = null;
        _dragging = false;
        Capture = false;
        if (Selection is null)
        {
            return;
        }

        Selection = null;
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetTexts(string emptyHint)
    {
        _emptyHint = emptyHint;
        Invalidate();
    }

    public void ApplyTheme(ThemePalette palette)
    {
        _palette = palette;
        BackColor = palette.Canvas;
        Invalidate();
    }

    internal void DragForCheck(Point from, Point to, Action? midway = null)
    {
        OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, from.X, from.Y, 0));
        midway?.Invoke();
        OnMouseMove(new MouseEventArgs(MouseButtons.Left, 0, to.X, to.Y, 0));
        OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, to.X, to.Y, 0));
    }

    internal void ClickForCheck(Point point, int clicks = 1)
    {
        OnMouseDown(new MouseEventArgs(MouseButtons.Left, clicks, point.X, point.Y, 0));
        OnMouseUp(new MouseEventArgs(MouseButtons.Left, clicks, point.X, point.Y, 0));
    }

    internal void SpaceForCheck(bool down)
    {
        var e = new KeyEventArgs(Keys.Space);
        if (down) OnKeyDown(e);
        else OnKeyUp(e);
    }

    internal void LostFocusForCheck() => OnLostFocus(EventArgs.Empty);

    internal void RightDragForCheck(Point from, Point to)
    {
        OnMouseDown(new MouseEventArgs(MouseButtons.Right, 1, from.X, from.Y, 0));
        OnMouseMove(new MouseEventArgs(MouseButtons.Right, 0, to.X, to.Y, 0));
        OnMouseUp(new MouseEventArgs(MouseButtons.Right, 1, to.X, to.Y, 0));
    }

    internal void RightClickForCheck(Point point) => OnMouseUp(new MouseEventArgs(MouseButtons.Right, 1, point.X, point.Y, 0));

    internal bool WheelForCheck(Point point, int delta, bool control) =>
        HandleWheel(new HandledMouseEventArgs(MouseButtons.None, 0, point.X, point.Y, delta), control);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ReleaseScaled();
            _flashTimer?.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (!HandleWheel(e, (ModifierKeys & Keys.Control) != 0))
        {
            base.OnMouseWheel(e);
        }
    }

    private bool HandleWheel(MouseEventArgs e, bool control)
    {
        if (!control || e.Delta == 0 || _image?.Invoke() is null)
        {
            return false;
        }

        if (e is HandledMouseEventArgs handled)
        {
            handled.Handled = true;
        }

        WheelZoomRequested?.Invoke(this, (Math.Sign(e.Delta), e.Location));
        return true;
    }

    // Spaceは画像の表示部にフォーカスがあるときだけ受ける。文字の入力欄・設定バーの欄の入力は奪わない。
    protected override bool IsInputKey(Keys keyData) => keyData == Keys.Space || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyData != Keys.Space) return;
        e.Handled = e.SuppressKeyPress = true;
        if (_spaceHeld) return; // キーリピート
        _spaceHeld = true;
        UpdateIdleCursor();
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.KeyCode != Keys.Space) return;
        _spaceHeld = false;
        UpdateIdleCursor();
    }

    // 別のウィンドウでSpaceを離してもKeyUpは届かないので、フォーカスを失ったら押下を解く（Alt+Tab・設定バーの欄）。
    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        _spaceHeld = false;
        UpdateIdleCursor();
    }

    // ドラッグ中は押下時に決めた操作のカーソルを保つ。
    private void UpdateIdleCursor()
    {
        if (_rightScrolling || _scrollLast is not null || _anchor is not null || _grab != Grab.None || _arrowStart is not null || _boxStart is not null || _textPress is not null) return;
        Cursor = ScrollReady ? Cursors.Hand : Cursors.Cross;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        // 入力欄の外の押下は入力を終えて一時注釈にし、押下はそのまま続ける。
        if (e.Button == MouseButtons.Left) CommitTextEdit();
        if (!Focused && _editor is null)
        {
            FocusTaking?.Invoke(this, EventArgs.Empty);
            Focus();
        }

        // 右ドラッグのスクロール（2026-10-25）。左の操作の途中・文字入力中は使わない。判定幅を超えるまではメニューの押下として扱う。
        if (e.Button == MouseButtons.Right && _selectable && _editor is null && _image?.Invoke() is not null
            && _scrollLast is null && _anchor is null && _grab == Grab.None && _arrowStart is null && _boxStart is null && _textPress is null)
        {
            _rightPress = _rightLast = PointToScreen(e.Location);
            _rightScrolling = false;
            Capture = true;
            return;
        }

        if (e.Button != MouseButtons.Left || !_selectable || _image?.Invoke() is not { } image)
        {
            return;
        }

        if (ScrollReady)
        {
            _scrollPress = PointToScreen(e.Location);
            _scrollLast = _scrollPress;
            _scrollMoved = false;
            Capture = true;
            Cursor = Cursors.SizeAll;
            return;
        }

        if (_pending is not null)
        {
            var hit = HitPending(e.Location);
            if (hit != Grab.None)
            {
                if (e.Clicks == 2 && _pending is TextAnnotation text)
                {
                    ReopenText(text);
                    return;
                }

                SelectPending(true);
                _grab = hit;
                _grabOrigin = _pending;
                _grabPress = e.Location;
                Capture = true;
                return;
            }

            SelectPending(false);
        }

        if (!ToClient(new PixelRect(0, 0, image.Width, image.Height)).Contains(e.Location)) return;
        if (Tool == AnnotationTool.Arrow)
        {
            _arrowPress = e.Location;
            _arrowStart = _arrowEnd = ToImageF(e.Location, image.Size);
            Capture = true;
            Invalidate();
            return;
        }

        if (Tool == AnnotationTool.Box)
        {
            _boxPress = e.Location;
            _boxStart = _boxEnd = ToImage(e.Location, image.Size);
            Capture = true;
            Invalidate();
            return;
        }

        if (Tool == AnnotationTool.Text)
        {
            _textPress = e.Location;
            Capture = true;
            return;
        }

        ImagePressed?.Invoke(this, EventArgs.Empty);
        _anchor = ToImage(e.Location, image.Size);
        _pressed = e.Location;
        _dragging = false;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_rightPress is { } press)
        {
            var now = PointToScreen(e.Location);
            var size = SystemInformation.DragSize;
            if (!_rightScrolling && CanScroll && (Math.Abs(now.X - press.X) >= size.Width || Math.Abs(now.Y - press.Y) >= size.Height))
            {
                _rightScrolling = true;
                Cursor = Cursors.SizeAll;
            }

            if (_rightScrolling && now != _rightLast)
            {
                var origin = AutoScrollPosition;
                AutoScrollPosition = new Point(-origin.X - (now.X - _rightLast.X), -origin.Y - (now.Y - _rightLast.Y));
            }

            _rightLast = now;
            return;
        }

        if (_scrollLast is { } last)
        {
            // 画像の表示部自身がスクロールするので、画面座標の差だけ動かす（端では止まる）。
            var now = PointToScreen(e.Location);
            if (now == last) return;
            _scrollLast = now;
            var size = SystemInformation.DragSize;
            _scrollMoved |= Math.Abs(now.X - _scrollPress.X) >= size.Width || Math.Abs(now.Y - _scrollPress.Y) >= size.Height;
            var origin = AutoScrollPosition;
            AutoScrollPosition = new Point(-origin.X - (now.X - last.X), -origin.Y - (now.Y - last.Y));
            return;
        }

        if (_grab != Grab.None)
        {
            DragPending(e.Location);
            return;
        }

        if (_arrowStart is not null && _image?.Invoke() is { } image)
        {
            _arrowEnd = ToImageF(VisiblePoint(e.Location), image.Size);
            Invalidate();
            return;
        }

        if (_boxStart is not null && _image?.Invoke() is { } boxImage)
        {
            _boxEnd = ToImage(VisiblePoint(e.Location), boxImage.Size);
            Invalidate();
            return;
        }

        if (_anchor is null)
        {
            if (ScrollReady)
            {
                Cursor = Cursors.Hand;
            }
            else if (_textPress is null)
            {
                Cursor = HitPending(e.Location) switch { Grab.Body => Cursors.SizeAll, Grab.None => Cursors.Cross, _ => Cursors.Hand };
            }

            return;
        }

        var drag = SystemInformation.DragSize;
        _dragging |= Math.Abs(e.X - _pressed.X) >= drag.Width || Math.Abs(e.Y - _pressed.Y) >= drag.Height;
        if (_dragging)
        {
            UpdateSelection(e.Location);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Right)
        {
            // 右ドラッグでスクロールしたら、メニューを出さず選択も残す。
            var scrolled = _rightScrolling;
            _rightPress = null;
            _rightScrolling = false;
            Capture = false;
            if (scrolled)
            {
                UpdateIdleCursor();
                return;
            }

            if (_selectable && _image?.Invoke() is not null)
            {
                if (Selection is { } rect && !ToClient(rect).Contains(e.Location))
                {
                    ClearSelection();
                }

                ContextRequested?.Invoke(this, PointToScreen(e.Location));
            }

            return;
        }

        // 途中でSpaceを離しても、ボタンを離すまでスクロールを続ける。
        if (e.Button == MouseButtons.Left && _scrollLast is not null)
        {
            _scrollLast = null;
            Capture = false;
            ScrollEnded?.Invoke(this, _scrollMoved);
            UpdateIdleCursor();
            return;
        }

        if (e.Button == MouseButtons.Left && _grab != Grab.None)
        {
            DragPending(e.Location);
            _grab = Grab.None;
            _grabOrigin = null;
            Capture = false;
            if (_pending is { } moved)
            {
                PendingUpdated?.Invoke(this, moved);
            }

            return;
        }

        if (e.Button == MouseButtons.Left && _arrowStart is { } start)
        {
            var end = _arrowEnd;
            _arrowStart = null;
            Capture = false;
            Invalidate();
            // 短いドラッグは誤操作として描かず、待機を続ける（試作値: 8画面px）。
            var minimum = LogicalToDeviceUnits(8);
            if (Math.Abs(e.X - _arrowPress.X) < minimum && Math.Abs(e.Y - _arrowPress.Y) < minimum)
            {
                return;
            }

            _pendingSelected = true;
            ToolConsumed?.Invoke(this, EventArgs.Empty);
            PendingUpdated?.Invoke(this, new ArrowAnnotation(start, end, ArrowDefaults()));
            AnnotationStateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (e.Button == MouseButtons.Left && _boxStart is { } boxStart)
        {
            var end = _boxEnd;
            _boxStart = null;
            Capture = false;
            Invalidate();
            // 矢印と同じく、短いドラッグは描かず待機を続ける。
            var minimum = LogicalToDeviceUnits(8);
            var box = BoxAnnotation.Between(boxStart.X, boxStart.Y, end.X, end.Y, BoxDefaults());
            if ((Math.Abs(e.X - _boxPress.X) < minimum && Math.Abs(e.Y - _boxPress.Y) < minimum) || !box.IsDrawable)
            {
                return;
            }

            _pendingSelected = true;
            ToolConsumed?.Invoke(this, EventArgs.Empty);
            PendingUpdated?.Invoke(this, box);
            AnnotationStateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (e.Button == MouseButtons.Left && _textPress is { } press && _image?.Invoke() is { } textImage)
        {
            _textPress = null;
            Capture = false;
            // クリックはその位置、ドラッグは範囲の左上から入力を始める。
            var corner = new Point(Math.Min(press.X, e.X), Math.Min(press.Y, e.Y));
            var at = ToImageF(corner, textImage.Size);
            // 入力欄を作ってから待機を終える（設定バーを作り直さず、入力欄のフォーカスを保つ）。
            BeginText(new ImagePoint(MathF.Round(at.X), MathF.Round(at.Y)), string.Empty, TextDefaults());
            ToolConsumed?.Invoke(this, EventArgs.Empty);
            _editor?.FocusBox();
            return;
        }

        if (e.Button != MouseButtons.Left || _anchor is null)
        {
            return;
        }

        if (_dragging)
        {
            UpdateSelection(e.Location);
            _anchor = null;
            _dragging = false;
            Capture = false;
            SelectionCompleted?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            ClearSelection();
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture)
        {
            if (_grab != Grab.None)
            {
                // 掴んでいる途中で中断されたら元の位置へ戻す。
                _pending = _grabOrigin;
                _grab = Grab.None;
                _grabOrigin = null;
                Invalidate();
            }

            if (_arrowStart is not null)
            {
                _arrowStart = null;
                Invalidate();
            }

            if (_boxStart is not null)
            {
                _boxStart = null;
                Invalidate();
            }

            _textPress = null;
            if (_rightPress is not null)
            {
                _rightPress = null;
                _rightScrolling = false;
                UpdateIdleCursor();
            }

            if (_scrollLast is not null)
            {
                _scrollLast = null;
                UpdateIdleCursor();
            }
        }

        if (!Capture && _anchor is not null)
        {
            ClearSelection();
            InteractionInterrupted?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var image = _image?.Invoke();
        if (image is null)
        {
            ReleaseScaled();
            var area = Rectangle.Inflate(ClientRectangle, -LogicalToDeviceUnits(24), -LogicalToDeviceUnits(24));
            TextRenderer.DrawText(e.Graphics, _emptyHint, Font, area, _palette.MutedText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return;
        }

        var origin = AutoScrollPosition;
        var g = e.Graphics;
        // 画像の解像度情報で拡大縮小されないよう、常に画素単位で描く（選択座標と画素を一致させる）。
        if (Zoom < 1f)
        {
            var scaled = ScaledFor(image);
            g.DrawImage(scaled, new Rectangle(origin, scaled.Size), 0, 0, scaled.Width, scaled.Height, GraphicsUnit.Pixel);
        }
        else
        {
            ReleaseScaled();
            // 拡大時は見えている画素だけを最近傍で描く（大きな拡大画像を作らない）。端に背景色が混ざらないよう端の画素を折り返す。
            using var edges = new ImageAttributes();
            edges.SetWrapMode(WrapMode.TileFlipXY);
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            var clip = e.ClipRectangle;
            int x0 = Math.Clamp((int)Math.Floor((clip.Left - origin.X) / Zoom), 0, image.Width);
            int x1 = Math.Clamp((int)Math.Ceiling((clip.Right - origin.X) / Zoom), x0, image.Width);
            int y0 = Math.Clamp((int)Math.Floor((clip.Top - origin.Y) / Zoom), 0, image.Height);
            int y1 = Math.Clamp((int)Math.Ceiling((clip.Bottom - origin.Y) / Zoom), y0, image.Height);
            if (x1 > x0 && y1 > y0)
            {
                var dest = Rectangle.FromLTRB(origin.X + (int)Math.Round(x0 * Zoom), origin.Y + (int)Math.Round(y0 * Zoom),
                    origin.X + (int)Math.Round(x1 * Zoom), origin.Y + (int)Math.Round(y1 * Zoom));
                g.DrawImage(image, dest, x0, y0, x1 - x0, y1 - y0, GraphicsUnit.Pixel, edges);
            }

            g.PixelOffsetMode = PixelOffsetMode.Default;
        }

        if (Selection is { } selection)
        {
            // どの背景でも見えるよう白の実線に黒の破線を重ねる。選択枠は画像に含めない。
            var r = ToClient(selection);
            var frame = new Rectangle(r.X, r.Y, Math.Max(0, r.Width - 1), Math.Max(0, r.Height - 1));
            using var white = new Pen(Color.White);
            using var dash = new Pen(Color.Black) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(white, frame);
            g.DrawRectangle(dash, frame);
        }

        if (MosaicFrame is { } mosaic)
        {
            // 調整中のモザイクは強調色の点線で示す（選択の白黒の破線と区別する）。
            var r = ToClient(mosaic);
            var frame = new Rectangle(r.X, r.Y, Math.Max(0, r.Width - 1), Math.Max(0, r.Height - 1));
            using var white = new Pen(Color.White);
            using var dot = new Pen(_palette.Accent) { DashStyle = DashStyle.Dot };
            g.DrawRectangle(white, frame);
            g.DrawRectangle(dot, frame);
        }

        if (_flash is { } flash && image.Width == flash.Width && image.Height == flash.Height)
        {
            // 全体コピーの枠は強調色の実線（選択の破線・モザイクの点線と区別する）。
            var r = ToClient(flash);
            var width = LogicalToDeviceUnits(3);
            using var accent = new Pen(_palette.Accent, width) { Alignment = PenAlignment.Inset };
            g.DrawRectangle(accent, new Rectangle(r.X, r.Y, Math.Max(0, r.Width - 1), Math.Max(0, r.Height - 1)));
        }

        PaintAnnotations(g, origin);
    }

    /// <summary>一時注釈とドラッグ中の矢印を、出力と同じ描画で倍率・スクロールに合わせて描く。ハンドル・枠は画面の大きさのまま。</summary>
    private void PaintAnnotations(Graphics g, Point origin)
    {
        if (_painter is null)
        {
            return;
        }

        if (_pending is { } pending)
        {
            var state = g.Save();
            g.TranslateTransform(origin.X, origin.Y);
            g.ScaleTransform(Zoom, Zoom);
            _painter.Draw(g, pending);
            g.Restore(state);
            if (_pendingSelected)
            {
                PaintHandles(g, pending);
            }
        }

        if (_arrowStart is { } start)
        {
            var style = ArrowDefaults();
            _painter.DrawArrow(g, ToClientF(start), ToClientF(_arrowEnd), style.Width * Zoom, Color.FromArgb(style.Argb));
        }

        // ドラッグ中の四角は確定後と同じ描画で示す。
        if (_boxStart is { } corner && BoxAnnotation.Between(corner.X, corner.Y, _boxEnd.X, _boxEnd.Y, BoxDefaults()) is { IsDrawable: true } box)
        {
            var state = g.Save();
            g.TranslateTransform(origin.X, origin.Y);
            g.ScaleTransform(Zoom, Zoom);
            _painter.Draw(g, box);
            g.Restore(state);
        }
    }

    private void PaintHandles(Graphics g, Annotation pending)
    {
        using var white = new Pen(Color.White);
        using var dash = new Pen(Color.Black) { DashStyle = DashStyle.Dash };
        if (pending is ArrowAnnotation arrow)
        {
            var size = LogicalToDeviceUnits(10);
            foreach (var p in new[] { ToClientF(arrow.From), ToClientF(arrow.To) })
            {
                var r = new RectangleF(p.X - size / 2f, p.Y - size / 2f, size, size);
                g.FillRectangle(Brushes.White, r);
                g.DrawRectangle(Pens.Black, r.X, r.Y, r.Width, r.Height);
            }
        }
        else if (pending is BoxAnnotation box)
        {
            var size = LogicalToDeviceUnits(10);
            foreach (var p in BoxCorners(box))
            {
                var r = new RectangleF(p.X - size / 2f, p.Y - size / 2f, size, size);
                g.FillRectangle(Brushes.White, r);
                g.DrawRectangle(Pens.Black, r.X, r.Y, r.Width, r.Height);
            }
        }
        else if (pending is TextAnnotation text)
        {
            var b = TextClientBounds(text);
            g.DrawRectangle(white, b.X, b.Y, b.Width, b.Height);
            g.DrawRectangle(dash, b.X, b.Y, b.Width, b.Height);
        }
    }

    private RectangleF TextClientBounds(TextAnnotation text)
    {
        var b = _painter!.TextBounds(text);
        var origin = AutoScrollPosition;
        var pad = LogicalToDeviceUnits(2);
        return new RectangleF(origin.X + b.X * Zoom - pad, origin.Y + b.Y * Zoom - pad, b.Width * Zoom + pad * 2, b.Height * Zoom + pad * 2);
    }

    /// <summary>画面の画素で判定する。矢印の線は描いた太さより少し広く掴める。端点は選択中だけ個別に掴める。</summary>
    private Grab HitPending(Point p)
    {
        if (_painter is null)
        {
            return Grab.None;
        }

        if (_pending is ArrowAnnotation a)
        {
            var reach = LogicalToDeviceUnits(10) / 2f + 2;
            bool Near(ImagePoint q)
            {
                var c = ToClientF(q);
                return Math.Abs(p.X - c.X) <= reach && Math.Abs(p.Y - c.Y) <= reach;
            }

            if (_pendingSelected && Near(a.To)) return Grab.End;
            if (_pendingSelected && Near(a.From)) return Grab.Start;
            if (Near(a.To) || Near(a.From)) return Grab.Body;
            return DistanceToSegment(p, ToClientF(a.From), ToClientF(a.To)) <= a.Style.Width * Zoom / 2 + LogicalToDeviceUnits(5) ? Grab.Body : Grab.None;
        }

        if (_pending is BoxAnnotation box)
        {
            // 角は選択中だけ個別に掴める。辺の近くだけを掴み、内側の押下は通常の範囲選択にする。
            var reach = LogicalToDeviceUnits(10) / 2f + 2;
            var corners = BoxCorners(box);
            for (var i = 0; i < corners.Length; i++)
            {
                if (Math.Abs(p.X - corners[i].X) <= reach && Math.Abs(p.Y - corners[i].Y) <= reach)
                    return _pendingSelected ? Grab.TopLeft + i : Grab.Body;
            }

            var outer = BoxClientBounds(box);
            var band = LogicalToDeviceUnits(5);
            var inset = box.Style.Width * Zoom + band;
            var inner = RectangleF.Inflate(outer, -inset, -inset);
            outer.Inflate(band, band);
            return outer.Contains(p) && !(inner.Width > 0 && inner.Height > 0 && inner.Contains(p)) ? Grab.Body : Grab.None;
        }

        return _pending is TextAnnotation t && TextClientBounds(t).Contains(p) ? Grab.Body : Grab.None;
    }

    /// <summary>四角が囲む範囲（画素の外周）の画面座標。</summary>
    private RectangleF BoxClientBounds(BoxAnnotation box)
    {
        var origin = AutoScrollPosition;
        return new RectangleF(origin.X + box.Left * Zoom, origin.Y + box.Top * Zoom, box.Width * Zoom, box.Height * Zoom);
    }

    /// <summary>左上・右上・右下・左下の順（Grab.TopLeft以降・MoveCornerと同じ順）。</summary>
    private PointF[] BoxCorners(BoxAnnotation box)
    {
        var b = BoxClientBounds(box);
        return [new(b.Left, b.Top), new(b.Right, b.Top), new(b.Right, b.Bottom), new(b.Left, b.Bottom)];
    }

    private static float DistanceToSegment(Point p, PointF a, PointF b)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y, lengthSquared = dx * dx + dy * dy;
        var t = lengthSquared == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lengthSquared, 0, 1);
        float x = a.X + t * dx - p.X, y = a.Y + t * dy - p.Y;
        return MathF.Sqrt(x * x + y * y);
    }

    private void DragPending(Point client)
    {
        if (_grabOrigin is null || _image?.Invoke() is not { } image)
        {
            return;
        }

        float dx = (client.X - _grabPress.X) / Zoom, dy = (client.Y - _grabPress.Y) / Zoom;
        _pending = (_grabOrigin, _grab) switch
        {
            (ArrowAnnotation a, Grab.Start) => a.MoveFrom(dx, dy, image.Width, image.Height),
            (ArrowAnnotation a, Grab.End) => a.MoveTo(dx, dy, image.Width, image.Height),
            (BoxAnnotation b, >= Grab.TopLeft) => b.MoveCorner(_grab - Grab.TopLeft, dx, dy, image.Width, image.Height),
            (var origin, _) => origin.MoveBy(dx, dy, image.Width, image.Height),
        };
        Invalidate();
    }

    private void ReopenText(TextAnnotation text)
    {
        _reopened = text;
        _pendingSelected = false;
        PendingUpdated?.Invoke(this, null);
        BeginText(text.Position, text.Text, text.Style);
    }

    private void BeginText(ImagePoint position, string text, TextStyle style)
    {
        if (_painter is null || _editor is not null)
        {
            return;
        }

        var origin = AutoScrollPosition;
        var editor = new TextEditorOverlay(style, Zoom, _painter, _textHint, _palette)
        {
            TextAnchor = new Point(origin.X + (int)Math.Round(position.X * Zoom), origin.Y + (int)Math.Round(position.Y * Zoom)),
        };
        editor.Committed += (_, _) => CommitTextEdit();
        editor.Cancelled += (_, _) => CancelTextEdit();
        editor.SetText(text);
        _editor = editor;
        Controls.Add(editor);
        AnnotationStateChanged?.Invoke(this, EventArgs.Empty);
        // 状態の更新（設定バーの切替など）が終わった後に入力欄へフォーカスを置く。
        editor.FocusBox();
    }

    private Point VisiblePoint(Point client) => new(Math.Clamp(client.X, 0, ClientSize.Width - 1), Math.Clamp(client.Y, 0, ClientSize.Height - 1));

    private ImagePoint ToImageF(Point client, Size image) => new(
        Math.Clamp((client.X - AutoScrollPosition.X) / Zoom, 0, image.Width - 1),
        Math.Clamp((client.Y - AutoScrollPosition.Y) / Zoom, 0, image.Height - 1));

    private PointF ToClientF(ImagePoint p) => new(AutoScrollPosition.X + p.X * Zoom, AutoScrollPosition.Y + p.Y * Zoom);

    /// <summary>縮小表示用の画像。元画像と寸法が同じ間は作り直さない。</summary>
    private Bitmap ScaledFor(Bitmap source)
    {
        var size = ZoomSteps.Scaled(source.Size, Zoom);
        size = new Size(Math.Max(1, size.Width), Math.Max(1, size.Height));
        if (_scaled is { } cached && ReferenceEquals(source, _scaledSource) && cached.Size == size)
        {
            return cached;
        }

        ReleaseScaled();
        var scaled = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        try
        {
            using var g = Graphics.FromImage(scaled);
            using var edges = new ImageAttributes();
            edges.SetWrapMode(WrapMode.TileFlipXY);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(source, new Rectangle(Point.Empty, size), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, edges);
        }
        catch
        {
            scaled.Dispose();
            throw;
        }

        _scaled = scaled;
        _scaledSource = source;
        return scaled;
    }

    private void ReleaseScaled()
    {
        _scaled?.Dispose();
        _scaled = null;
        _scaledSource = null;
    }

    private void UpdateSelection(Point client)
    {
        if (_anchor is not { } anchor || _image?.Invoke() is not { } image)
        {
            return;
        }

        // 終点は表示中の範囲へ制限する。ドラッグ中は自動スクロールしないため、見えない部分を選ばせない。
        var visible = new Point(Math.Clamp(client.X, 0, ClientSize.Width - 1), Math.Clamp(client.Y, 0, ClientSize.Height - 1));
        var end = ToImage(visible, image.Size);
        var next = PixelRect.FromPoints(anchor.X, anchor.Y, end.X, end.Y, image.Width, image.Height);
        if (next == Selection)
        {
            return;
        }

        Selection = next;
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>クライアント座標を画像内の画素へ。画像外は端の画素へ寄せる。</summary>
    private Point ToImage(Point client, Size image) => new(
        Math.Clamp((int)Math.Floor((client.X - AutoScrollPosition.X) / Zoom), 0, image.Width - 1),
        Math.Clamp((int)Math.Floor((client.Y - AutoScrollPosition.Y) / Zoom), 0, image.Height - 1));

    private Rectangle ToClient(PixelRect rect)
    {
        var origin = AutoScrollPosition;
        int Scale(int v) => (int)Math.Round(v * Zoom);
        var left = origin.X + Scale(rect.X);
        var top = origin.Y + Scale(rect.Y);
        return Rectangle.FromLTRB(left, top, Math.Max(left + 1, origin.X + Scale(rect.Right)), Math.Max(top + 1, origin.Y + Scale(rect.Bottom)));
    }
}

/// <summary>
/// 一覧の並び。一覧の上のCtrl+ホイールはスクロールせず、縮小画像の大きさの変更として渡す（L1）。
/// ホイールはフォーカスのあるコントロールへ届くため、メッセージの段階で受け取る（タブ列と同じ）。
/// </summary>
internal sealed class ThumbnailList : FlowLayoutPanel, IMessageFilter
{
    private const int WmMouseWheel = 0x020A;
    private bool _filtering;

    public event EventHandler<int>? WheelZoomRequested;

    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != WmMouseWheel || !Visible || !IsHandleCreated || (ModifierKeys & Keys.Control) == 0) return false;
        if (!RectangleToScreen(ClientRectangle).Contains(Cursor.Position)) return false;
        var delta = (short)((long)m.WParam >> 16 & 0xFFFF);
        if (delta != 0) WheelZoomRequested?.Invoke(this, Math.Sign(delta));
        return true;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!_filtering)
        {
            System.Windows.Forms.Application.AddMessageFilter(this);
            _filtering = true;
        }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (_filtering)
        {
            System.Windows.Forms.Application.RemoveMessageFilter(this);
            _filtering = false;
        }

        base.OnHandleDestroyed(e);
    }
}

internal sealed class ThumbnailTile : Control
{
    private readonly Func<Size, Bitmap?> _thumbnail;
    private ThemePalette _palette = ThemePalette.Light;
    private bool _selected;

    /// <param name="thumbnail">表示域の寸法に収めた縮小画像（拡大しない）。</param>
    public ThumbnailTile(Func<Size, Bitmap?> thumbnail, string caption)
    {
        _thumbnail = thumbnail;
        Text = caption;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.StandardDoubleClick, true);
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.ListItem;
    }

    /// <summary>画像のないタイルの枠内に出す案内。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? Hint { get; set; }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Current { get; set; }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            Invalidate();
        }
    }

    public void ApplyTheme(ThemePalette palette)
    {
        _palette = palette;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Selected ? _palette.Selected : _palette.Surface);
        var pad = LogicalToDeviceUnits(8);
        var captionHeight = Font.Height + pad;
        var imageArea = new Rectangle(pad, pad, Width - pad * 2, Height - pad * 2 - captionHeight);
        var image = _thumbnail(imageArea.Size);
        if (image is not null)
        {
            g.DrawImageUnscaled(image, imageArea.X + (imageArea.Width - image.Width) / 2, imageArea.Y + (imageArea.Height - image.Height) / 2);
        }
        else
        {
            using var pen = new Pen(_palette.Border) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(pen, imageArea);
            if (Hint is { } hint)
            {
                var inner = Rectangle.Inflate(imageArea, -pad / 2, -pad / 2);
                TextRenderer.DrawText(g, hint, Font, inner, _palette.MutedText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }

        var captionRect = new Rectangle(pad / 2, Height - captionHeight, Width - pad, captionHeight - pad / 2);
        TextRenderer.DrawText(g, Text, Font, captionRect, _palette.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        using var border = new Pen(Current || Selected ? _palette.Accent : _palette.Border, Current ? LogicalToDeviceUnits(3) : 1);
        g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
    }
}

