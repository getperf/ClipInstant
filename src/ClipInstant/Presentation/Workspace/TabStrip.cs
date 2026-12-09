using ClipInstant.Domain.Workspace;
using ClipInstant.Presentation.Localization;
using ClipInstant.Presentation.Theming;

namespace ClipInstant.Presentation.Workspace;

/// <summary>
/// タブ列。「画像 n」タブと＋を左から並べ、一覧（タブの数によらず常に表示、L1）は右端に固定する。
/// 2026-10-20: タブがあふれたら横にスクロールする（選択中のタブを自動で表示、ホイール、あふれたときだけ‹ ›）。
/// タブ幅は固定（閉じても×の位置がずれないよう縮めない）。選択中・マウスを乗せたタブに×を出し、中ボタンでも閉じる。
/// </summary>
public sealed class TabStrip : Panel, IThemedControl, IMessageFilter
{
    private const int WmMouseWheel = 0x020A;
    private readonly Panel _viewport = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly FlowLayoutPanel _flow;
    private readonly TabChip _listChip = new(TabChipKind.List) { Dock = DockStyle.Right };
    private readonly TabChip _scrollLeft = new(TabChipKind.Scroll) { Dock = DockStyle.Right, Visible = false, Text = "‹" };
    private readonly TabChip _scrollRight = new(TabChipKind.Scroll) { Dock = DockStyle.Right, Visible = false, Text = "›" };
    private readonly System.Windows.Forms.Timer _repeat = new();
    private readonly ToolTip _toolTip = new();
    private ThemePalette _palette = ThemePalette.Light;
    private string? _signature;
    private int _offset;
    private int _repeatDirection;
    private bool _filtering;
    private bool _applying;
    private bool _overflow; // ‹ ›を出しているか（Visibleは親が非表示だとfalseになるため別に持つ）
    private readonly ReorderDrag _drag;
    private List<int> _ids = [];

    public TabStrip()
    {
        Padding = new Padding(6, 4, 6, 0);
        _flow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = Padding.Empty,
            Location = Point.Empty,
        };
        _listChip.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ListClicked?.Invoke(this, EventArgs.Empty);
            }
        };
        // ‹ ›は押した時点で1タブ分動かし、押し続けると繰り返す。
        foreach (var (button, direction) in new[] { (_scrollLeft, -1), (_scrollRight, +1) })
        {
            button.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left || !button.Enabled) return;
                _repeatDirection = direction;
                ScrollBy(direction);
                _repeat.Interval = 400;
                _repeat.Start();
            };
            button.MouseUp += (_, _) => _repeat.Stop();
            button.MouseLeave += (_, _) => _repeat.Stop();
        }

        _repeat.Tick += (_, _) =>
        {
            _repeat.Interval = 120;
            if (!ScrollBy(_repeatDirection)) _repeat.Stop();
        };
        _viewport.Controls.Add(_flow);
        // ドラッグでの並べ替え（L1）。線は並びの外（表示域）に置く。
        _drag = new ReorderDrag(_viewport, vertical: false, () => _viewport.RectangleToScreen(_viewport.ClientRectangle), SlotAt, ScrollBy);
        _drag.Dropped += (_, e) => TabMoveRequested?.Invoke(this, (_ids[e.From], e.To));
        _viewport.Resize += (_, _) => ApplyOffset();
        _flow.SizeChanged += (_, _) => ApplyOffset();
        // ドッキングは後から追加したものが外側（右端が一覧）。
        Controls.Add(_viewport);
        Controls.Add(_scrollLeft);
        Controls.Add(_scrollRight);
        Controls.Add(_listChip);
        UpdateHeight();
    }

    public event EventHandler<int>? TabClicked;

    public event EventHandler<(int Id, Point ScreenPoint)>? TabRightClicked;

    /// <summary>タブの×・中ボタンクリック（2026-10-20）。</summary>
    public event EventHandler<int>? TabCloseRequested;

    public event EventHandler? AddClicked;

    public event EventHandler? ListClicked;

    /// <summary>ドラッグでの並べ替えの途中か。</summary>
    internal bool Reordering => _drag.Active;

    /// <summary>ドラッグでの並べ替え。タブと移した後の位置。</summary>
    public event EventHandler<(int Id, int Index)>? TabMoveRequested;

    /// <summary>ファイルを結び付けたタブの表示名とツールチップ（完全パス、2026-10-20）。nullなら「画像 n」。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<TabDocument, (string Title, string ToolTip)?>? TabTitle { get; set; }

    /// <summary>表示の左端からのスクロール量（内部確認用）。</summary>
    internal int ScrollOffset => _offset;

    internal bool CanScrollLeft => _overflow && _scrollLeft.Enabled;

    internal bool CanScrollRight => _overflow && _scrollRight.Enabled;

    private (int Id, long At) _lastClick = (0, long.MinValue);

    /// <summary>同じタブのダブルクリックの2回目。再クリックで一覧へ戻る規則で、画像表示と一覧を往復させない（L1）。</summary>
    internal bool IsSecondClick(int id)
    {
        var now = Environment.TickCount64;
        var second = _lastClick.Id == id && now - _lastClick.At <= SystemInformation.DoubleClickTime;
        _lastClick = second ? (0, long.MinValue) : (id, now);
        return second;
    }

    private string Label(TabDocument tab, int index, Localizer text) => TabTitle?.Invoke(tab)?.Title ?? text.T("tab.label", [index + 1]);

    /// <summary>タブ構成が同じなら表示文字列と選択だけを更新し、クリック中のコントロールを作り直さない。選択中のタブが見える位置へスクロールする。</summary>
    public void Render(WorkspaceModel model, Localizer text)
    {
        _listChip.Text = text.T("tab.list");
        _listChip.Selected = model.IsListMode;
        _toolTip.SetToolTip(_scrollLeft, text.T("tab.scrollLeft"));
        _toolTip.SetToolTip(_scrollRight, text.T("tab.scrollRight"));
        var signature = string.Join(",", model.Tabs.Select(t => t.Id));
        if (signature == _signature)
        {
            var chips = _flow.Controls.Cast<TabChip>().ToList();
            for (var i = 0; i < model.Tabs.Count; i++)
            {
                chips[i].Text = Label(model.Tabs[i], i, text);
                chips[i].Selected = model.Tabs[i].Id == model.SelectedId;
                _toolTip.SetToolTip(chips[i], TabTitle?.Invoke(model.Tabs[i])?.ToolTip);
            }

            _toolTip.SetToolTip(chips[^1], text.T("tab.add.tooltip"));
        }
        else
        {
            _signature = signature;
            Rebuild(model, text);
        }

        EnsureVisible(model.IndexOf(model.SelectedId));
    }

    /// <summary>
    /// 並べ替えの挿入位置（画面座標）。タブの中央より左なら前、右なら後ろ。線はタブの境目に置く。
    /// </summary>
    internal (int Slot, Rectangle Marker)? SlotAt(Point screen)
    {
        var chips = _flow.Controls.Cast<TabChip>().Take(_ids.Count).ToList();
        if (chips.Count == 0) return null;
        var at = _flow.PointToClient(screen);
        var slot = chips.Count(c => c.Left + c.Width / 2 < at.X);
        var x = slot < chips.Count ? chips[slot].Left : chips[^1].Right;
        var width = LogicalToDeviceUnits(2);
        return (slot, _flow.RectangleToScreen(new Rectangle(x - width / 2, chips[0].Top, width, chips[0].Height)));
    }

    /// <summary>1タブ分スクロールする（正で右へ）。動かなければfalse。</summary>
    internal bool ScrollBy(int direction)
    {
        var chips = _flow.Controls.Cast<Control>().ToList();
        var before = _offset;
        if (direction > 0)
        {
            // 右端で欠けている最初のタブが見えるまで。
            var next = chips.FirstOrDefault(c => c.Right > _offset + _viewport.Width);
            if (next is not null) _offset = next.Right - _viewport.Width;
        }
        else
        {
            var previous = chips.LastOrDefault(c => c.Left < _offset);
            if (previous is not null) _offset = previous.Left;
        }

        ApplyOffset();
        return _offset != before;
    }

    private void EnsureVisible(int index)
    {
        _flow.PerformLayout();
        var chips = _flow.Controls.Cast<Control>().ToList();
        if (index < 0 || index >= chips.Count) return;
        var chip = chips[index];
        if (chip.Left < _offset) _offset = chip.Left;
        else if (chip.Right > _offset + _viewport.Width) _offset = chip.Right - _viewport.Width;
        ApplyOffset();
    }

    /// <summary>スクロール量を範囲に収め、‹ ›の表示（あふれたときだけ）と押せる状態を合わせる。</summary>
    private void ApplyOffset()
    {
        if (_applying) return;
        _applying = true;
        try
        {
            // ‹ ›を除いた幅で、あふれるかを判定する（‹ ›の表示で表示幅が変わるため）。
            var buttons = _overflow ? _scrollLeft.Width + _scrollRight.Width : 0;
            var overflow = _flow.Width > _viewport.Width + buttons;
            if (_overflow != overflow)
            {
                _overflow = overflow;
                _scrollLeft.Visible = _scrollRight.Visible = overflow;
                PerformLayout();
            }

            var max = Math.Max(0, _flow.Width - _viewport.Width);
            _offset = Math.Clamp(_offset, 0, max);
            _flow.Location = new Point(-_offset, 0);
            _scrollLeft.Enabled = _offset > 0;
            _scrollRight.Enabled = _offset < max;
        }
        finally
        {
            _applying = false;
        }
    }

    private void Rebuild(WorkspaceModel model, Localizer text)
    {
        _flow.SuspendLayout();
        foreach (Control old in _flow.Controls.Cast<Control>().ToList())
        {
            old.Dispose();
        }

        _ids = model.Tabs.Select(t => t.Id).ToList();

        for (var i = 0; i < model.Tabs.Count; i++)
        {
            var tab = model.Tabs[i];
            var chip = new TabChip(TabChipKind.Tab)
            {
                Text = Label(tab, i, text),
                Selected = tab.Id == model.SelectedId,
                Margin = new Padding(0, 0, 2, 0),
            };
            _drag.Attach(chip, i);
            chip.MouseUp += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    if (_drag.Consumed) return;
                    if (chip.LastUpWasClose) TabCloseRequested?.Invoke(this, tab.Id);
                    else if (!IsSecondClick(tab.Id)) TabClicked?.Invoke(this, tab.Id);
                }
                else if (e.Button == MouseButtons.Middle)
                {
                    TabCloseRequested?.Invoke(this, tab.Id);
                }
                else if (e.Button == MouseButtons.Right)
                {
                    TabRightClicked?.Invoke(this, (tab.Id, chip.PointToScreen(e.Location)));
                }
            };
            _toolTip.SetToolTip(chip, TabTitle?.Invoke(tab)?.ToolTip);
            _flow.Controls.Add(chip);
        }

        var add = new TabChip(TabChipKind.Add) { Text = "+", Margin = new Padding(0, 0, 2, 0) };
        add.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                AddClicked?.Invoke(this, EventArgs.Empty);
            }
        };
        _toolTip.SetToolTip(add, text.T("tab.add.tooltip"));
        _flow.Controls.Add(add);

        foreach (Control c in _flow.Controls)
        {
            ((TabChip)c).ApplyTheme(_palette);
        }

        _flow.ResumeLayout();
    }

    public void ApplyTheme(ThemePalette palette)
    {
        _palette = palette;
        BackColor = palette.Chrome;
        _viewport.BackColor = palette.Chrome;
        _flow.BackColor = palette.Chrome;
        _listChip.ApplyTheme(palette);
        _drag.MarkerColor = palette.Accent;
        _scrollLeft.ApplyTheme(palette);
        _scrollRight.ApplyTheme(palette);
        foreach (Control c in _flow.Controls)
        {
            ((TabChip)c).ApplyTheme(palette);
        }
    }

    /// <summary>
    /// タブ列の上のホイールで左右にスクロールする。ホイールはフォーカスのあるコントロールへ届くため、メッセージの段階で受け取る。
    /// </summary>
    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != WmMouseWheel || !Visible || !IsHandleCreated) return false;
        if (!RectangleToScreen(ClientRectangle).Contains(Cursor.Position)) return false;
        if ((ModifierKeys & Keys.Control) != 0) return false;
        var delta = (short)((long)m.WParam >> 16 & 0xFFFF);
        ScrollBy(delta > 0 ? -1 : +1);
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

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        UpdateHeight();
    }

    /// <summary>タブの高さは文字高から決める。タブ数が増えても行の高さを変えない。</summary>
    private void UpdateHeight() => Height = Font.Height + Font.Height * 3 / 4 + Padding.Vertical + 1;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(_palette.Border);
        e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_filtering)
            {
                System.Windows.Forms.Application.RemoveMessageFilter(this);
                _filtering = false;
            }

            _repeat.Dispose();
            _toolTip.Dispose();
        }

        base.Dispose(disposing);
    }
}

public enum TabChipKind
{
    Tab,
    Add,
    List,
    /// <summary>あふれたときの‹ ›。</summary>
    Scroll,
}

/// <summary>
/// タブ列の1要素。文字幅から大きさを決め、DPI・言語の違いに追従する。
/// タブは右端に×の幅を常に確保し（マウスを乗せても幅が変わらない）、選択中・マウスを乗せたときだけ×を描く。
/// ×は押して離すまで×の上にあったときだけ閉じる。
/// </summary>
public sealed class TabChip : Control, IThemedControl
{
    private ThemePalette _palette = ThemePalette.Light;
    private bool _hover;
    private bool _hoverClose;
    private bool _pressedClose;
    private bool _selected;

    public TabChip(TabChipKind kind)
    {
        Kind = kind;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Cursor = Cursors.Hand;
        AccessibleRole = kind == TabChipKind.Scroll ? AccessibleRole.PushButton : AccessibleRole.PageTab;
    }

    public TabChipKind Kind { get; }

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

    /// <summary>直前の左ボタンの離しが×の上で完結したか（MouseUpの処理中に読む）。</summary>
    internal bool LastUpWasClose { get; private set; }

    private bool HasClose => Kind == TabChipKind.Tab;

    private int CloseSize => Font.Height;

    /// <summary>×の当たり判定（アイコンの範囲だけ）。</summary>
    internal Rectangle CloseBounds
    {
        get
        {
            var size = CloseSize;
            var right = Font.Height / 2;
            return new Rectangle(Width - right - size, (Height - size) / 2, size, size);
        }
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPrefix);
        var h = Font.Height;
        var horizontal = Kind is TabChipKind.Add or TabChipKind.Scroll ? h / 2 : h;
        var close = HasClose ? CloseSize : 0;
        return new Size(text.Width + horizontal * 2 + close, h + h * 3 / 4);
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Size = GetPreferredSize(Size.Empty);
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        Size = GetPreferredSize(Size.Empty);
    }

    protected override void OnParentChanged(EventArgs e)
    {
        base.OnParentChanged(e);
        Size = GetPreferredSize(Size.Empty);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    public void ApplyTheme(ThemePalette palette)
    {
        _palette = palette;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        _hoverClose = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var over = HasClose && CloseBounds.Contains(e.Location);
        if (over != _hoverClose)
        {
            _hoverClose = over;
            Invalidate();
        }

        base.OnMouseMove(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _pressedClose = e.Button == MouseButtons.Left && HasClose && CloseBounds.Contains(e.Location);
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        LastUpWasClose = e.Button == MouseButtons.Left && _pressedClose && CloseBounds.Contains(e.Location);
        _pressedClose = false;
        base.OnMouseUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var active = Enabled && _hover;
        var back = Selected ? (Kind == TabChipKind.Tab ? _palette.Window : _palette.Selected) : active ? _palette.Hover : _palette.Chrome;
        e.Graphics.Clear(back);
        if (Kind == TabChipKind.Tab && Selected)
        {
            using var accent = new SolidBrush(_palette.Accent);
            e.Graphics.FillRectangle(accent, 0, Height - LogicalToDeviceUnits(2), Width, LogicalToDeviceUnits(2));
        }

        var color = !Enabled ? _palette.Border : Selected || active ? _palette.Text : _palette.MutedText;
        // タブの文字は×を除いた範囲の中央に置く。
        var textBounds = HasClose ? Rectangle.FromLTRB(Font.Height / 2, 0, CloseBounds.Left, Height) : ClientRectangle;
        TextRenderer.DrawText(e.Graphics, Text, Font, textBounds, color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        if (HasClose && (Selected || _hover)) DrawClose(e.Graphics);
    }

    private void DrawClose(Graphics g)
    {
        var box = CloseBounds;
        if (_hoverClose)
        {
            using var hover = new SolidBrush(_palette.Hover);
            g.FillRectangle(hover, box);
        }

        var inset = box.Width * 3 / 10;
        using var pen = new Pen(_hoverClose ? _palette.Text : _palette.MutedText, Math.Max(1, LogicalToDeviceUnits(1)));
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.DrawLine(pen, box.Left + inset, box.Top + inset, box.Right - inset - 1, box.Bottom - inset - 1);
        g.DrawLine(pen, box.Right - inset - 1, box.Top + inset, box.Left + inset, box.Bottom - inset - 1);
    }
}
