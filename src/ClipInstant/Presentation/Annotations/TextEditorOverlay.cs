using System.Runtime.InteropServices;
using ClipInstant.Domain.Annotations;
using ClipInstant.Presentation.Theming;

namespace ClipInstant.Presentation.Annotations;

/// <summary>
/// 画像上の文字入力欄。明示改行のみ（自動折り返しなし）。入力欄は配置位置から始まり、下に移動つまみと操作案内を置く。
/// 書式は設定バーで変える。右端・下端ではキャンバス内へ押し戻し、配置位置（TextAnchor）から毎回計算し直す。
/// IMEの変換中の文字列も幅に入れる（ui probe 4ac8c55で1文字ごとに折り返した不具合の対策）。
/// </summary>
internal sealed class TextEditorOverlay : Panel
{
    private readonly IAnnotationPainter _painter;
    private readonly float _zoom;
    private readonly AnnotationTextBox _box = new() { BorderStyle = BorderStyle.None, Multiline = true, WordWrap = false, AcceptsReturn = true };
    private readonly Label _grip = new() { Text = "✥", TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.SizeAll };
    private readonly Label _hint = new() { AutoSize = true };
    private TextStyle _style;
    private Font? _ownFont;
    private Point _dragFrom;
    private Point _dragOrigin;

    public TextEditorOverlay(TextStyle style, float zoom, IAnnotationPainter painter, string hint, ThemePalette palette)
    {
        _style = style;
        _zoom = zoom;
        _painter = painter;
        _hint.Text = hint;
        BackColor = palette.Surface;
        _hint.ForeColor = palette.MutedText;
        _grip.BackColor = palette.Hover;
        _grip.ForeColor = palette.Text;
        _grip.MouseDown += (_, _) => { _dragFrom = Cursor.Position; _dragOrigin = Location; _grip.Capture = true; };
        _grip.MouseMove += (_, _) => { if (_grip.Capture) MoveBy(Cursor.Position); };
        _grip.MouseUp += (_, _) => { _grip.Capture = false; FocusBox(); };
        _box.TextChanged += (_, _) => Fit();
        _box.CompositionChanged += (_, _) => Fit();
        _box.CommitRequested += (_, _) => Committed?.Invoke(this, EventArgs.Empty);
        _box.CancelRequested += (_, _) => Cancelled?.Invoke(this, EventArgs.Empty);
        // 画像の表示部はIMEを使わない（Space+ドラッグ）。入力欄はその設定を受け継がず、従来どおりIMEを制御しない。
        ImeMode = ImeMode.NoControl;
        Controls.Add(_grip);
        Controls.Add(_box);
        Controls.Add(_hint);
        ApplyStyle();
    }

    public event EventHandler? Committed;

    public event EventHandler? Cancelled;

    /// <summary>文字の開始位置（キャンバスのクライアント座標）。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Point TextAnchor { get; set; }

    public string InputText => _box.Text;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public TextStyle Style
    {
        get => _style;
        set
        {
            _style = value;
            ApplyStyle();
        }
    }

    internal AnnotationTextBox Box => _box;

    public void SetText(string text) => _box.Text = text;

    public void FocusBox()
    {
        if (!IsHandleCreated)
        {
            _box.Focus();
            return;
        }

        BeginInvoke(() =>
        {
            if (!_box.IsDisposed)
            {
                _box.Focus();
            }
        });
    }

    /// <summary>入力欄の実際の位置から決めた文字の開始位置（クライアント座標）。押し戻しで見えている位置と一致させる。</summary>
    public Point TextOrigin => new(Left + _box.Left, Top + _box.Top);

    protected override void OnParentChanged(EventArgs e)
    {
        base.OnParentChanged(e);
        if (Parent is not null)
        {
            Fit();
            FocusBox();
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _ownFont?.Dispose();
            _ownFont = null;
        }
    }

    private void ApplyStyle()
    {
        // 画面上の大きさは倍率に合わせる。縮小しすぎても入力できるよう最小9px（出力の大きさは変わらない）。
        var next = _painter.CreateFont(_style.FontFamily, Math.Max(9f, _style.PixelSize * _zoom));
        if (_box.Font.Equals(next))
        {
            next.Dispose();
        }
        else
        {
            _box.Font = next;
            _ownFont?.Dispose();
            _ownFont = next;
        }

        _box.ForeColor = Color.FromArgb(_style.Argb);
        // 背景なしでも入力中は読めるよう、文字色に合わせた白／黒の面で編集する（確定後は背景なしで描く）。
        _box.BackColor = Color.FromArgb(_style.Background ?? TextStyle.Contrast(_style.Argb));
        Fit();
    }

    private void Fit()
    {
        var shown = _box.Composition.Length == 0 ? _box.Text : _box.Text.Insert(Math.Min(_box.SelectionStart, _box.Text.Length), _box.Composition);
        var lines = shown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var minimum = LogicalToDeviceUnits(48);
        _box.Left = 1;
        _box.Top = 0;
        _box.Width = Math.Max(minimum, lines.Max(line => TextRenderer.MeasureText(line + "  ", _box.Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width) + 8);
        _box.Height = (int)Math.Ceiling(_box.Font.GetHeight()) * lines.Length + 4;
        var grip = LogicalToDeviceUnits(20);
        _grip.SetBounds(0, _box.Bottom + 1, LogicalToDeviceUnits(22), grip);
        _hint.Left = _grip.Right + 2;
        _hint.Top = _grip.Top + (grip - _hint.PreferredHeight) / 2;
        Width = Math.Max(_hint.Right + 2, _box.Width + 2);
        Height = _grip.Bottom + 1;
        KeepInside();
    }

    /// <summary>キャンバス内へ押し戻す。文字は配置位置に置き、右端を超える場合だけ左へずらす。</summary>
    private void KeepInside()
    {
        if (Parent is null)
        {
            return;
        }

        var client = Parent.ClientSize;
        var left = Math.Clamp(TextAnchor.X - 1, 0, Math.Max(0, client.Width - Width));
        Location = new Point(left, Math.Max(0, Math.Min(TextAnchor.Y, client.Height - Height)));
        _box.Left = Math.Clamp(TextAnchor.X - left, 1, Math.Max(1, Width - _box.Width));
    }

    private void MoveBy(Point now)
    {
        if (Parent is null)
        {
            return;
        }

        var x = Math.Clamp(_dragOrigin.X + now.X - _dragFrom.X, 0, Math.Max(0, Parent.ClientSize.Width - Width));
        var y = Math.Clamp(_dragOrigin.Y + now.Y - _dragFrom.Y, 0, Math.Max(0, Parent.ClientSize.Height - Height));
        Location = new Point(x, y);
        TextAnchor = new Point(x + _box.Left, y);
    }
}

/// <summary>Enterで入力終了、Shift+Enterで改行、Escで取消。IMEの変換中は独自のキー処理をしない。</summary>
internal sealed class AnnotationTextBox : TextBox
{
    private const int WmImeStartComposition = 0x010D;
    private const int WmImeEndComposition = 0x010E;
    private const int WmImeComposition = 0x010F;
    private const int GcsCompStr = 0x0008;
    private const int CfsPoint = 0x0002;
    private bool _composing;

    public event EventHandler? CommitRequested;

    public event EventHandler? CancelRequested;

    public event EventHandler? CompositionChanged;

    /// <summary>IMEで変換中の文字列（まだTextに入っていない）。</summary>
    public string Composition { get; private set; } = string.Empty;

    internal void SetComposition(string text)
    {
        if (Composition == text)
        {
            return;
        }

        Composition = text;
        CompositionChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmImeStartComposition)
        {
            _composing = true;
        }

        base.WndProc(ref m);
        if (m.Msg is WmImeStartComposition or WmImeComposition)
        {
            SetComposition(ReadComposition());
            PlaceCompositionWindow();
        }

        if (m.Msg == WmImeEndComposition)
        {
            _composing = false;
            SetComposition(string.Empty);
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_composing)
        {
            return base.ProcessCmdKey(ref msg, keyData);
        }

        switch (keyData)
        {
            case Keys.Shift | Keys.Enter:
                SelectedText = Environment.NewLine;
                return true;
            case Keys.Enter:
                CommitRequested?.Invoke(this, EventArgs.Empty);
                return true;
            case Keys.Escape:
                CancelRequested?.Invoke(this, EventArgs.Empty);
                return true;
            default:
                return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    private string ReadComposition()
    {
        var context = ImmGetContext(Handle);
        if (context == IntPtr.Zero)
        {
            return string.Empty;
        }

        try
        {
            var bytes = ImmGetCompositionStringW(context, GcsCompStr, null, 0);
            if (bytes <= 0)
            {
                return string.Empty;
            }

            var buffer = new char[bytes / 2];
            ImmGetCompositionStringW(context, GcsCompStr, buffer, bytes);
            return new string(buffer);
        }
        finally
        {
            ImmReleaseContext(Handle, context);
        }
    }

    /// <summary>変換窓をキャレット位置を起点に置く（入力欄の矩形に収めて折り返させない）。</summary>
    private void PlaceCompositionWindow()
    {
        var context = ImmGetContext(Handle);
        if (context == IntPtr.Zero)
        {
            return;
        }

        try
        {
            if (GetCaretPos(out var caret))
            {
                var form = new CompositionForm { Style = CfsPoint, X = caret.X, Y = caret.Y };
                ImmSetCompositionWindow(context, ref form);
            }
        }
        finally
        {
            ImmReleaseContext(Handle, context);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompositionForm
    {
        public int Style;
        public int X;
        public int Y;
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmGetContext(IntPtr hWnd);

    [DllImport("imm32.dll")]
    private static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr context);

    [DllImport("imm32.dll", CharSet = CharSet.Unicode)]
    private static extern int ImmGetCompositionStringW(IntPtr context, int index, char[]? buffer, int bytes);

    [DllImport("imm32.dll")]
    private static extern bool ImmSetCompositionWindow(IntPtr context, ref CompositionForm form);

    [DllImport("user32.dll")]
    private static extern bool GetCaretPos(out NativePoint point);
}
