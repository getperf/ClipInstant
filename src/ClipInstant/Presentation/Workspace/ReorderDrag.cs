namespace ClipInstant.Presentation.Workspace;

/// <summary>
/// アプリ内のドラッグでの並べ替え（L1）。左ボタンで押して判定幅（Windows標準）を超えたら始め、挿入位置を線で示し、離した位置へ移す。
/// Esc・キャプチャの喪失・領域の外で離すと取り消す。端に近づけると自動でスクロールする。並べ替えにはOSのドラッグ＆ドロップを使わない。
/// DragOutがあれば、ドラッグ中にウィンドウの外へ出た時点で並べ替えを終え、他アプリへのドラッグ（OSのドラッグ＆ドロップ）へ切り替える（暫定L3）。
/// </summary>
internal sealed class ReorderDrag : IMessageFilter, IDisposable
{
    private const int WmKeyDown = 0x0100;
    private readonly Control _host;
    private readonly bool _vertical;
    private readonly Func<Rectangle> _area;
    private readonly Func<Point, (int Slot, Rectangle Marker)?> _slotAt;
    private readonly Func<int, bool> _scroll;
    private readonly Panel _marker = new() { Visible = false };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 80 };
    private Control? _source;
    private int _from = -1;
    private Point _start;
    private int? _slot;
    private bool _filtering;

    /// <param name="host">挿入位置の線を置くコントロール（並びそのものではない親）。</param>
    /// <param name="area">並べ替えを受け付ける範囲（画面座標）。</param>
    /// <param name="slotAt">画面座標の挿入位置（0〜件数）と、線の範囲（画面座標）。</param>
    /// <param name="scroll">端での自動スクロール（負で前、正で後ろ）。動けばtrue。</param>
    public ReorderDrag(Control host, bool vertical, Func<Rectangle> area, Func<Point, (int Slot, Rectangle Marker)?> slotAt, Func<int, bool> scroll)
    {
        _host = host;
        _vertical = vertical;
        _area = area;
        _slotAt = slotAt;
        _scroll = scroll;
        _host.Controls.Add(_marker);
        _timer.Tick += (_, _) =>
        {
            if (!Active) { _timer.Stop(); return; }
            var edge = Edge(Cursor.Position);
            if (edge != 0 && _scroll(edge)) Track();
        };
    }

    public bool Active { get; private set; }

    /// <summary>直前の左ボタンの離しがドラッグ（取り消しを含む）で終わったか。クリックとして扱わないために、クリックの処理より先に読む。</summary>
    public bool Consumed { get; private set; }

    /// <summary>並べ替えの確定。元の位置と移した後の位置。</summary>
    public event EventHandler<(int From, int To)>? Dropped;

    public Color MarkerColor
    {
        get => _marker.BackColor;
        set => _marker.BackColor = value;
    }

    /// <summary>挿入位置（移す前の並びでの0〜件数）から、移した後の位置を求める。</summary>
    public static int TargetIndex(int from, int slot) => slot > from ? slot - 1 : slot;

    /// <summary>ウィンドウの外へ出たときに呼ぶ他アプリへのドラッグ（元の位置を渡す）。nullなら外へ出ても並べ替えのまま。</summary>
    public Action<int>? DragOut { get; set; }

    /// <summary>並べ替えの対象にする。クリックの処理より先に登録する。</summary>
    public void Attach(Control source, int index)
    {
        source.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            Consumed = false;
            _source = source;
            _from = index;
            _start = Cursor.Position;
        };
        source.MouseMove += (_, _) =>
        {
            if (_source != source || (Control.MouseButtons & MouseButtons.Left) == 0) return;
            if (!Active)
            {
                var size = SystemInformation.DragSize;
                var at = Cursor.Position;
                if (Math.Abs(at.X - _start.X) <= size.Width / 2 && Math.Abs(at.Y - _start.Y) <= size.Height / 2) return;
                Begin();
            }

            if (DragOut is { } dragOut && _host.FindForm() is { } form && !form.Bounds.Contains(Cursor.Position))
            {
                // 並べ替えを終えてから渡す（OSのドラッグが終わるまで戻らない。離したときのクリックとして扱わない）。
                var from = _from;
                End();
                Consumed = true;
                dragOut(from);
                return;
            }

            Track();
        };
        source.MouseUp += (_, e) =>
        {
            if (_source != source || e.Button != MouseButtons.Left) return;
            if (!Active)
            {
                _source = null;
                return;
            }

            Consumed = true;
            var slot = _area().Contains(Cursor.Position) ? _slot : null;
            var from = _from;
            End();
            if (slot is int s && TargetIndex(from, s) != from) Dropped?.Invoke(this, (from, TargetIndex(from, s)));
        };
        source.MouseCaptureChanged += (_, _) =>
        {
            if (!Active || _source != source) return;
            Consumed = true;
            End();
        };
    }

    public bool PreFilterMessage(ref Message m)
    {
        if (!Active || m.Msg != WmKeyDown || (Keys)(int)(long)m.WParam != Keys.Escape) return false;
        Consumed = true;
        End();
        return true;
    }

    public void Dispose()
    {
        End();
        _timer.Dispose();
        _marker.Dispose();
    }

    private void Begin()
    {
        Active = true;
        if (!_filtering)
        {
            System.Windows.Forms.Application.AddMessageFilter(this);
            _filtering = true;
        }

        _timer.Start();
    }

    private void Track()
    {
        var at = Cursor.Position;
        var found = _area().Contains(at) ? _slotAt(at) : null;
        _slot = found?.Slot;
        if (found is { } f)
        {
            _marker.Bounds = _host.RectangleToClient(f.Marker);
            _marker.Visible = true;
            _marker.BringToFront();
        }
        else
        {
            _marker.Visible = false;
        }
    }

    private int Edge(Point at)
    {
        var area = _area();
        var margin = _host.LogicalToDeviceUnits(24);
        if (_vertical)
        {
            if (at.X < area.Left || at.X >= area.Right) return 0;
            return at.Y < area.Top + margin ? -1 : at.Y >= area.Bottom - margin ? 1 : 0;
        }

        if (at.Y < area.Top || at.Y >= area.Bottom) return 0;
        return at.X < area.Left + margin ? -1 : at.X >= area.Right - margin ? 1 : 0;
    }

    private void End()
    {
        Active = false;
        _source = null;
        _slot = null;
        _marker.Visible = false;
        _timer.Stop();
        if (_filtering)
        {
            System.Windows.Forms.Application.RemoveMessageFilter(this);
            _filtering = false;
        }
    }
}
