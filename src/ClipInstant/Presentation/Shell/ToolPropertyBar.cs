using ClipInstant.Application.Commands;
using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Editing;
using ClipInstant.Presentation.Annotations;
using ClipInstant.Presentation.Localization;
using ClipInstant.Presentation.Theming;

namespace ClipInstant.Presentation.Shell;

public enum ActiveTool
{
    None,
    Crop,
    Text,
    Arrow,
    Box,
    Mosaic,
    Resize,
    Rotate,
}

/// <summary>
/// 注釈ツールの設定バー。行の高さを常に確保し、中身だけを切り替える。アプリ設定とは分離する（値の保存はMainFormが設定へ渡す）。
/// 2026-10-17: 矢印は太さ（プリセット＋数値）と色、文字はフォント・サイズ（プリセット＋数値）・色・背景。色は見本メニュー
/// （プリセット・最近使った色・色の選択ダイアログ）。表示する値は入力中の文字、選択中の一時注釈、既定値の順（MainFormが渡す）。
/// ui probe（4ac8c55のPropertyBar）で検証した構成を、製品の翻訳・配色・DPIへ合わせて作り直した。
/// </summary>
public sealed class ToolPropertyBar : Panel, IThemedControl
{
    private static readonly int[] TextSizes = [16, 28, 48];
    private static readonly string[] TextSizeKeys = ["property.size.small", "property.size.medium", "property.size.large"];
    private static readonly int[] ArrowWidths = [2, 4, 6, 8];
    private static readonly int[] MosaicBlocks = [8, 16, 32];
    private static readonly (int Argb, string Key)[] ChipColors =
    [
        (unchecked((int)0xFFFF0000), "property.color.red"),
        (unchecked((int)0xFF000000), "property.color.black"),
        (unchecked((int)0xFFFFFFFF), "property.color.white"),
    ];

    private static readonly (int Argb, string Key)[] Palette =
    [
        .. ChipColors,
        (unchecked((int)0xFF005ADC), "property.color.blue"),
        (unchecked((int)0xFFFFC800), "property.color.yellow"),
        (unchecked((int)0xFF00963C), "property.color.green"),
    ];

    private readonly FlowLayoutPanel _flow = new() { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(6, 2, 6, 0) };
    private readonly List<(StyleChip Chip, Func<bool> Marked)> _marks = [];
    private readonly List<Action> _sync = [];
    private readonly ToolTip _tips = new();
    private ThemePalette _palette = ThemePalette.Light;
    private Localizer? _text;
    private bool _updating;
    private NumericUpDown? _number;
    private FontCombo? _fonts;
    private readonly List<Label> _hint = [];
    private int _hintShown;

    public ToolPropertyBar()
    {
        Controls.Add(_flow);
        UpdateHeight();
    }

    public ActiveTool Tool { get; private set; }

    /// <summary>ツールがないときの案内を一覧用にするか（L1、2026-11-05）。</summary>
    public bool ListMode { get; private set; }

    /// <summary>
    /// 表示モードを渡す。ツールがないときだけ案内を作り直し、ツールの設定中は中身を変えない。
    /// </summary>
    public void SetListMode(bool list, Localizer text)
    {
        if (list == ListMode) return;
        ListMode = list;
        if (Tool == ActiveTool.None) Rebuild(text);
    }

    /// <summary>フォント一覧・入力欄と同じ描画。nullなら注釈は未接続（mock表示）。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IAnnotationPainter? Painter { get; set; }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<ArrowStyle> CurrentArrow { get; set; } = () => ArrowStyle.Default;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<BoxStyle> CurrentBox { get; set; } = () => BoxStyle.Default;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<TextStyle> CurrentText { get; set; } = () => TextStyle.Default;

    /// <summary>表示するモザイクのブロック（調整中なら直前のモザイク、なければ既定値）。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<int> CurrentMosaic { get; set; } = () => ClipInstant.Domain.Editing.Mosaic.DefaultBlock;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<IReadOnlyList<int>> RecentColors { get; set; } = () => [];

    public event EventHandler<ArrowStyle>? ArrowStyleChosen;

    public event EventHandler<BoxStyle>? BoxStyleChosen;

    public event EventHandler<TextStyle>? TextStyleChosen;

    public event EventHandler<int>? MosaicBlockChosen;

    /// <summary>リサイズ中の状態（基準と現在の寸法）。nullならリサイズしていない。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<ResizeSession?> CurrentResize { get; set; } = () => null;

    /// <summary>縦横比の固定。保存せず、リサイズを始めるたびにMainFormがオンへ戻す。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool ResizeLocked { get; set; } = true;

    public event EventHandler<PixelSize>? ResizeChosen;

    /// <summary>回転の向きを選んだ（trueで右・時計回り）。</summary>
    public event EventHandler<bool>? RotateChosen;

    /// <summary>見本メニューの「最近使った色」・色の選択ダイアログで選んだ色。</summary>
    public event EventHandler<int>? ColorPicked;

    /// <summary>値を選び終えた。入力中の文字かキャンバスへフォーカスを戻す。</summary>
    public event EventHandler? FocusReturnRequested;

    /// <summary>数値欄・フォント欄が入力中。MainFormはEnter・Delete・Backspaceをここへ渡す。</summary>
    public bool TypingInField => _flow.Controls.OfType<NumericUpDown>().Any(n => n.ContainsFocus) || (_fonts?.ContainsFocus ?? false);

    /// <summary>
    /// 数値欄の確定していない入力を表示中の値へ戻す（2026-10-22）。画像を押してフォーカスが移ると欄は入力を確定するため、
    /// 入力途中の値でリサイズ・モザイクが実行されないよう先に戻す。値の確定はEnter・矢印・上下ボタン。
    /// </summary>
    public void RevertTyping()
    {
        // Valueを読むと入力中の文字が確定してしまうので、ValueChangedで控えた確定値へ戻す。
        foreach (var number in _flow.Controls.OfType<NumericUpDown>())
        {
            var confirmed = number.Tag is int value ? value : (int)number.Minimum;
            var shown = confirmed.ToString(System.Globalization.CultureInfo.CurrentCulture);
            if (number.Text != shown) number.Text = shown;
        }
    }

    public void SetTool(ActiveTool tool, Localizer text)
    {
        if (tool == Tool && _text == text && _flow.Controls.Count > 0)
        {
            RefreshValues();
            return;
        }

        Tool = tool;
        Rebuild(text);
    }

    /// <summary>言語切替時にも呼ぶ。値は外部（既定値・一時注釈）から読み直す。</summary>
    public void Rebuild(Localizer text)
    {
        _text = text;
        _flow.SuspendLayout();
        foreach (Control old in _flow.Controls.Cast<Control>().ToList())
        {
            old.Dispose();
        }

        _marks.Clear();
        _sync.Clear();
        _number = null;
        _fonts = null;
        _hint.Clear();
        _hintShown = 0;
        switch (Tool)
        {
            case ActiveTool.None:
                BuildHint(text);
                break;
            case ActiveTool.Crop:
                AddLabel(text.T("status.crop.waiting"), muted: false);
                break;
            case ActiveTool.Arrow when Painter is not null:
                BuildStroke(text, "command.tool.arrow", () => CurrentArrow().Width, () => CurrentArrow().Argb,
                    w => SetArrow(s => s with { Width = w }), c => SetArrow(s => s with { Argb = c }));
                break;
            case ActiveTool.Box when Painter is not null:
                BuildStroke(text, "command.tool.box", () => CurrentBox().Width, () => CurrentBox().Argb,
                    w => SetBox(s => s with { Width = w }), c => SetBox(s => s with { Argb = c }));
                break;
            case ActiveTool.Text when Painter is not null:
                BuildText(text);
                break;
            case ActiveTool.Mosaic:
                BuildMosaic(text);
                break;
            case ActiveTool.Resize:
                BuildResize(text);
                break;
            case ActiveTool.Rotate:
                BuildRotate(text);
                break;
            default:
                AddMockBadge(text.T("property.mockTag"));
                AddLabel(text.Plain(Tool == ActiveTool.Text ? "command.tool.text" : "command.tool.arrow"), muted: false);
                break;
        }

        ApplyTheme(_palette);
        RefreshValues();
        _flow.ResumeLayout();
    }

    /// <summary>表示中の値を読み直す（一時注釈の選択・入力の開始など）。</summary>
    public void RefreshValues()
    {
        _updating = true;
        try
        {
            foreach (var sync in _sync)
            {
                sync();
            }

            foreach (var (chip, marked) in _marks)
            {
                chip.Marked = marked();
            }
        }
        finally
        {
            _updating = false;
        }
    }

    public void ApplyTheme(ThemePalette palette)
    {
        _palette = palette;
        BackColor = palette.Window;
        _flow.BackColor = palette.Window;
        foreach (Control c in _flow.Controls)
        {
            ThemeApplier.Apply(c, palette);
            if (c is NumericUpDown number)
            {
                number.BackColor = palette.Surface;
                number.ForeColor = palette.Text;
            }
        }

        ApplyBadgeColors();
        Invalidate();
    }

    internal bool ClickForCheck(string text)
    {
        var chip = _flow.Controls.OfType<StyleChip>().FirstOrDefault(c => c is not SwatchChip && c.Text == text);
        chip?.PerformClick();
        return chip is not null;
    }

    internal NumericUpDown? NumberForCheck => _number;

    internal FontCombo? FontsForCheck => _fonts;

    internal void ChooseFontForCheck(string family) => SetText(s => s with { FontFamily = family });

    internal void PickColorForCheck(bool background, int? argb)
    {
        if (argb is int picked)
        {
            ColorPicked?.Invoke(this, picked);
        }

        if (Tool == ActiveTool.Arrow)
        {
            SetArrow(s => s with { Argb = argb!.Value });
        }
        else if (Tool == ActiveTool.Box)
        {
            SetBox(s => s with { Argb = argb!.Value });
        }
        else if (background)
        {
            SetText(s => s with { BackgroundOn = true, BackgroundArgb = argb });
        }
        else
        {
            SetText(s => s with { Argb = argb!.Value });
        }
    }

    internal int MarkedCountForCheck(Func<string, bool> text) => _marks.Count(m => m.Chip.Marked && text(m.Chip.Text));

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        UpdateHeight();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        FitHint();
    }

    /// <summary>表示中の案内の項目（幅で隠した項目を除く）。</summary>
    internal IReadOnlyList<string> HintForCheck => _hint.Take(_hintShown).Select(l => l.Text).ToList();

    /// <summary>
    /// ツールがないときのキーの案内（案A、2026-11-05）。よく知られたキー（Ctrl+C・Ctrl+Vなど）は出さず、
    /// このアプリ固有のキーと戻す・やり直しを重要な順に並べ、空きがあればその後ろにコピー・貼り付けなどを続ける（2026-11-05）。キー表記はメニューと同じ割当表から取る。
    /// </summary>
    private void BuildHint(Localizer text)
    {
        static string Key(string id) => CommandCatalog.All[id].ShortcutText!;
        var undoRedo = Key(CommandIds.Undo) + "/" + Key(CommandIds.Redo)[^1..];
        var copyPaste = Key(CommandIds.Copy) + "/" + Key(CommandIds.Paste)[^1..];
        (string Key, string Label)[] items = ListMode
            ?
            [
                ("Enter", "hint.list.open"),
                ("Delete", "hint.list.close"),
                (undoRedo, "hint.undoRedo"),
                (text.T("hint.key.ctrlWheel"), "hint.list.size"),
                (copyPaste, "hint.copyPaste"),
                (text.T("hint.key.drag"), "hint.list.reorder"),
            ]
            :
            [
                ("Esc", "hint.image.list"),
                ("←→", "hint.image.tabs"),
                (undoRedo, "hint.undoRedo"),
                (Key(CommandIds.CopyAll), "hint.image.copyAll"),
                (text.T("hint.key.rightDrag"), "hint.image.scroll"),
                (copyPaste, "hint.copyPaste"),
                (Key(CommandIds.SelectAll), "hint.image.selectAll"),
                (text.T("hint.key.ctrlWheel"), "hint.image.zoom"),
            ];
        for (var i = 0; i < items.Length; i++)
        {
            var label = (i == 0 ? "" : "· ") + items[i].Key + " " + text.T(items[i].Label);
            var hint = new Label
            {
                Text = label,
                AutoSize = true,
                Tag = ThemeRole.Muted,
                Margin = new Padding(0, 6, 4, 0),
                UseMnemonic = false,
            };
            _hint.Add(hint);
            _flow.Controls.Add(hint);
        }

        FitHint();
    }

    /// <summary>幅に収まらない項目を末尾から隠す（項目の途中で切らない）。</summary>
    private void FitHint()
    {
        if (_hint.Count == 0) return;
        var room = _flow.ClientSize.Width - _flow.Padding.Horizontal;
        var used = 0;
        var shown = 0;
        foreach (var label in _hint)
        {
            used += label.PreferredWidth + label.Margin.Horizontal;
            if (used > room) break;
            shown++;
        }

        // 1件目は常に出す（狭すぎてもEsc・Enterの案内は残す）。
        _hintShown = Math.Max(shown, 1);
        for (var i = 0; i < _hint.Count; i++)
        {
            _hint[i].Visible = i < _hintShown;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(_palette.Border);
        e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
    }

    /// <summary>ツールの有無で高さを変えず、画像位置の移動を避ける。</summary>
    private void UpdateHeight() => Height = Font.Height * 2;

    /// <summary>矢印と四角（2026-10-22）の設定バー。見出し・太さ（候補と数値、px）・色（候補と色見本）の同じ構成。</summary>
    private void BuildStroke(Localizer text, string titleKey, Func<int> width, Func<int> argb, Action<int> setWidth, Action<int> setColor)
    {
        AddLabel(text.Plain(titleKey), muted: false);
        AddLabel(text.T("property.arrow.width"), muted: true);
        foreach (var candidate in ArrowWidths)
        {
            AddChip(candidate.ToString(), () => width() == candidate, () => setWidth(candidate));
        }

        AddNumber(ArrowStyle.MinWidth, ArrowStyle.MaxWidth, width, setWidth);
        AddLabel(text.T("property.unit.px"), muted: true);
        AddLabel(text.T("property.arrow.color"), muted: true);
        AddColorChips(text, argb, setColor);
        AddSwatch(text, background: false, argb, auto: () => false, dimmed: () => false, c => setColor(c!.Value));
    }

    private void BuildText(Localizer text)
    {
        AddLabel(text.Plain("command.tool.text"), muted: false);
        AddLabel(text.T("property.text.font"), muted: true);
        var fonts = new FontCombo(Painter!) { Width = LogicalToDeviceUnits(170), Margin = new Padding(0, 3, 10, 0), TabStop = false };
        fonts.SelectionChangeCommitted += (_, _) =>
        {
            if (fonts.SelectedItem is string family)
            {
                SetText(s => s with { FontFamily = family });
            }
        };
        _sync.Add(() => fonts.ShowFamily(CurrentText().FontFamily));
        _flow.Controls.Add(fonts);
        _fonts = fonts;
        AddLabel(text.T("property.text.size"), muted: true);
        for (var i = 0; i < TextSizes.Length; i++)
        {
            var size = TextSizes[i];
            AddChip(text.T(TextSizeKeys[i]), () => CurrentText().PixelSize == size, () => SetText(s => s with { PixelSize = size }));
        }

        AddNumber(TextStyle.MinSize, TextStyle.MaxSize, () => CurrentText().PixelSize, v => SetText(s => s with { PixelSize = v }));
        AddLabel(text.T("property.unit.px"), muted: true);
        AddLabel(text.T("property.text.color"), muted: true);
        AddColorChips(text, () => CurrentText().Argb, c => SetText(s => s with { Argb = c }));
        AddSwatch(text, background: false, () => CurrentText().Argb, auto: () => false, dimmed: () => false, c => SetText(s => s with { Argb = c!.Value }));
        AddChip(text.T("property.text.background"), () => CurrentText().BackgroundOn, () => SetText(s => s with { BackgroundOn = !s.BackgroundOn }), wide: true);
        AddSwatch(text, background: true,
            () => CurrentText().BackgroundArgb ?? TextStyle.Contrast(CurrentText().Argb),
            auto: () => CurrentText().BackgroundArgb is null,
            dimmed: () => !CurrentText().BackgroundOn,
            c => SetText(s => s with { BackgroundOn = true, BackgroundArgb = c }));
    }

    /// <summary>モザイク（2026-10-19）: 大きさのプリセット（小・中・大）と数値。変更は既定値と直前のモザイクへ反映する（MainFormが行う）。</summary>
    private void BuildMosaic(Localizer text)
    {
        AddLabel(text.Plain("command.edit.mosaic"), muted: false);
        AddLabel(text.T("property.mosaic.block"), muted: true);
        for (var i = 0; i < MosaicBlocks.Length; i++)
        {
            var block = MosaicBlocks[i];
            AddChip(text.T(TextSizeKeys[i]), () => CurrentMosaic() == block, () => SetMosaic(block));
        }

        AddNumber(ClipInstant.Domain.Editing.Mosaic.MinBlock, ClipInstant.Domain.Editing.Mosaic.MaxBlock, CurrentMosaic, SetMosaic);
        AddLabel(text.T("property.unit.px"), muted: true);
        AddLabel(text.T("property.mosaic.hint"), muted: true);
    }

    private void SetMosaic(int block)
    {
        if (_updating)
        {
            return;
        }

        MosaicBlockChosen?.Invoke(this, ClipInstant.Domain.Editing.Mosaic.Clamp(block));
        RefreshValues();
        FocusReturnRequested?.Invoke(this, EventArgs.Empty);
    }

    internal NumericUpDown? ResizeWidthForCheck => _flow.Controls.OfType<NumericUpDown>().FirstOrDefault(n => n.Name == "resizeWidth");

    internal NumericUpDown? ResizeHeightForCheck => _flow.Controls.OfType<NumericUpDown>().FirstOrDefault(n => n.Name == "resizeHeight");

    internal NumericUpDown? ResizePercentForCheck => _flow.Controls.OfType<NumericUpDown>().FirstOrDefault(n => n.Name == "resizePercent");

    /// <summary>
    /// リサイズ（2026-10-19）: 倍率のプリセット・数値・[−][＋]と、基準の寸法→結果の幅・高さ（px入力）・縦横比の固定。
    /// 倍率と寸法は同じ値を別の入口で示す。縦横比が変わる寸法では案内を出す。値はリサイズを始めたときの画像に対する指定。
    /// </summary>
    private void BuildResize(Localizer text)
    {
        AddLabel(text.Plain("command.tool.resize"), muted: false);
        AddLabel(text.T("property.resize.percent"), muted: true);
        PixelSize Basis() => CurrentResize()?.BasisSize ?? new(1, 1);
        PixelSize Size() => CurrentResize()?.Size ?? Basis();
        int Percent() => ClipInstant.Domain.Editing.Resize.PercentOf(Basis(), Size());
        foreach (var preset in ClipInstant.Domain.Editing.Resize.Presets)
        {
            var p = preset;
            AddChip($"{p}%", () => ClipInstant.Domain.Editing.Resize.ByPercent(Basis(), p) == Size(), () => SetResize(ClipInstant.Domain.Editing.Resize.ByPercent(Basis(), p)));
        }

        AddResizeNumber("resizePercent", ClipInstant.Domain.Editing.Resize.MinPercent, () => ClipInstant.Domain.Editing.Resize.MaxPercent, Percent,
            v => SetResize(ClipInstant.Domain.Editing.Resize.ByPercent(Basis(), v)));
        AddLabel("%", muted: true);
        AddChip("−", () => false, () => SetResize(ClipInstant.Domain.Editing.Resize.ByPercent(Basis(), ClipInstant.Domain.Editing.Resize.Step(Percent(), -1))));
        AddChip("＋", () => false, () => SetResize(ClipInstant.Domain.Editing.Resize.ByPercent(Basis(), ClipInstant.Domain.Editing.Resize.Step(Percent(), +1))));
        var from = AddDynamicLabel(muted: true);
        _sync.Add(() => from.Text = text.T("property.resize.from", [Basis().Width, Basis().Height]));
        AddResizeNumber("resizeWidth", 1, () => ClipInstant.Domain.Editing.Resize.MaxWidth(Basis()), () => Size().Width,
            v => SetResize(ClipInstant.Domain.Editing.Resize.ByWidth(Basis(), Size(), v, ResizeLocked)));
        AddLabel("×", muted: true);
        AddResizeNumber("resizeHeight", 1, () => ClipInstant.Domain.Editing.Resize.MaxHeight(Basis()), () => Size().Height,
            v => SetResize(ClipInstant.Domain.Editing.Resize.ByHeight(Basis(), Size(), v, ResizeLocked)));
        AddLabel(text.T("property.unit.px"), muted: true);
        AddChip(text.T("property.resize.lock"), () => ResizeLocked, () =>
        {
            ResizeLocked = !ResizeLocked;
            RefreshValues();
            FocusReturnRequested?.Invoke(this, EventArgs.Empty);
        }, wide: true);
        var hint = AddDynamicLabel(muted: true);
        _sync.Add(() => hint.Text = text.T(ClipInstant.Domain.Editing.Resize.IsUniform(Basis(), Size()) ? "property.resize.hint" : "property.resize.distorted"));
    }

    /// <summary>回転（2026-11-10）: 左・右の90°のボタン。押すたびに回し、待機は続ける。</summary>
    private void BuildRotate(Localizer text)
    {
        AddLabel(text.Plain("command.tool.rotate"), muted: false);
        foreach (var (key, clockwise) in new[] { ("property.rotate.left", false), ("property.rotate.right", true) })
        {
            var right = clockwise;
            AddChip(text.T(key), () => false, () =>
            {
                RotateChosen?.Invoke(this, right);
                FocusReturnRequested?.Invoke(this, EventArgs.Empty);
            }, wide: true);
        }

        AddLabel(text.T("property.rotate.hint"), muted: true);
    }

    private Label AddDynamicLabel(bool muted)
    {
        AddLabel(string.Empty, muted);
        return (Label)_flow.Controls[_flow.Controls.Count - 1];
    }

    /// <summary>リサイズの数値欄。値の確定（Enter・フォーカス喪失・上下ボタン）で反映し、上限は基準の寸法に合わせて読み直す。</summary>
    private void AddResizeNumber(string name, int min, Func<int> max, Func<int> current, Action<int> changed)
    {
        var number = new NumericUpDown
        {
            Name = name,
            Minimum = min,
            Maximum = Math.Max(min, max()),
            Width = LogicalToDeviceUnits(name == "resizePercent" ? 52 : 64),
            Margin = new Padding(LogicalToDeviceUnits(3), 3, 4, 0),
            TextAlign = HorizontalAlignment.Right,
            TabStop = false,
        };
        number.ValueChanged += (_, _) =>
        {
            number.Tag = (int)number.Value; // 確定した値（RevertTypingが戻す先）
            changed((int)number.Value);
        };
        number.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                FocusReturnRequested?.Invoke(this, EventArgs.Empty);
            }
        };
        _sync.Add(() =>
        {
            number.Maximum = Math.Max(min, max());
            var value = Math.Clamp(current(), min, (int)number.Maximum);
            number.Value = value;
            number.Tag = value;
        });
        _flow.Controls.Add(number);
    }

    private void SetResize(PixelSize size)
    {
        if (_updating)
        {
            return;
        }

        ResizeChosen?.Invoke(this, size);
        RefreshValues();
        FocusReturnRequested?.Invoke(this, EventArgs.Empty);
    }

    private void SetArrow(Func<ArrowStyle, ArrowStyle> change)
    {
        if (_updating)
        {
            return;
        }

        ArrowStyleChosen?.Invoke(this, change(CurrentArrow()).Normalized());
        RefreshValues();
        FocusReturnRequested?.Invoke(this, EventArgs.Empty);
    }

    private void SetBox(Func<BoxStyle, BoxStyle> change)
    {
        if (_updating)
        {
            return;
        }

        BoxStyleChosen?.Invoke(this, change(CurrentBox()).Normalized());
        RefreshValues();
        FocusReturnRequested?.Invoke(this, EventArgs.Empty);
    }

    private void SetText(Func<TextStyle, TextStyle> change)
    {
        if (_updating)
        {
            return;
        }

        TextStyleChosen?.Invoke(this, change(CurrentText()).Normalized());
        RefreshValues();
        FocusReturnRequested?.Invoke(this, EventArgs.Empty);
    }

    private void AddLabel(string text, bool muted)
    {
        _flow.Controls.Add(new Label
        {
            Text = text,
            AutoSize = true,
            Tag = muted ? ThemeRole.Muted : null,
            Margin = new Padding(0, 6, muted ? 4 : 10, 0),
            UseMnemonic = false,
        });
    }

    private void AddMockBadge(string text)
    {
        _flow.Controls.Add(new Label
        {
            Text = text,
            AutoSize = true,
            Name = "mockBadge",
            Padding = new Padding(4, 1, 4, 1),
            Margin = new Padding(0, 5, 8, 0),
            UseMnemonic = false,
        });
    }

    private void ApplyBadgeColors()
    {
        if (_flow.Controls["mockBadge"] is Label badge)
        {
            badge.BackColor = _palette.MockBack;
            badge.ForeColor = _palette.MockText;
        }
    }

    private StyleChip AddChip(string text, Func<bool> marked, Action click, bool wide = false, int? swatch = null)
    {
        // 英語など長いラベルでも切れないよう、ラベルの幅に合わせて広げる。色のボタンは色の四角だけを描き、名前はツールチップに出す。
        var height = Font.Height + LogicalToDeviceUnits(8);
        var chip = new StyleChip
        {
            Text = text,
            AccessibleName = text,
            Width = swatch is null ? Math.Max(LogicalToDeviceUnits(wide ? 44 : 28), TextRenderer.MeasureText(text, Font).Width + LogicalToDeviceUnits(10)) : height,
            Height = height,
            Margin = new Padding(0, 2, LogicalToDeviceUnits(3), 0),
            TextSwatch = swatch,
        };
        if (swatch is not null)
        {
            _tips.SetToolTip(chip, text);
        }
        chip.Click += (_, _) => click();
        _marks.Add((chip, marked));
        _flow.Controls.Add(chip);
        return chip;
    }

    private void AddColorChips(Localizer text, Func<int> current, Action<int> choose)
    {
        foreach (var (argb, key) in ChipColors)
        {
            AddChip(text.T(key), () => current() == argb, () => choose(argb), swatch: argb);
        }
    }

    private void AddNumber(int min, int max, Func<int> current, Action<int> changed)
    {
        var number = new NumericUpDown
        {
            Minimum = min,
            Maximum = max,
            Width = LogicalToDeviceUnits(56),
            Margin = new Padding(LogicalToDeviceUnits(3), 3, 4, 0),
            TextAlign = HorizontalAlignment.Right,
            TabStop = false,
        };
        number.ValueChanged += (_, _) =>
        {
            number.Tag = (int)number.Value; // 確定した値（RevertTypingが戻す先）
            changed((int)number.Value);
        };
        // Enterは値の確定だけ（入力中の文字を確定しない）。値が同じでもフォーカスを戻す。
        number.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                FocusReturnRequested?.Invoke(this, EventArgs.Empty);
            }
        };
        _sync.Add(() =>
        {
            var value = Math.Clamp(current(), min, max);
            number.Value = value;
            number.Tag = value;
        });
        _number = number;
        _flow.Controls.Add(number);
    }

    private void AddSwatch(Localizer text, bool background, Func<int> color, Func<bool> auto, Func<bool> dimmed, Action<int?> choose)
    {
        var swatch = new SwatchChip
        {
            Width = LogicalToDeviceUnits(38),
            Height = Font.Height + LogicalToDeviceUnits(8),
            Margin = new Padding(0, 2, LogicalToDeviceUnits(8), 0),
        };
        swatch.Click += (_, _) => ShowColorMenu(swatch, text, background, color(), choose);
        _sync.Add(() =>
        {
            swatch.Swatch = Color.FromArgb(color());
            swatch.Auto = auto();
            swatch.Dimmed = dimmed();
        });
        _flow.Controls.Add(swatch);
    }

    /// <summary>見本メニュー。モーダルの色の選択ダイアログを開いても、入力・一時注釈・待機は変えない。</summary>
    private void ShowColorMenu(Control anchor, Localizer text, bool background, int current, Action<int?> choose)
    {
        var menu = new ContextMenuStrip();
        void Add(string label, int? swatch, Action act)
        {
            var item = new ToolStripMenuItem(label, swatch is int c ? SwatchImage(c) : null);
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }

        void Pick(int argb)
        {
            ColorPicked?.Invoke(this, argb);
            choose(argb);
        }

        if (background)
        {
            Add(text.T("property.background.auto"), null, () => choose(null));
            menu.Items.Add(new ToolStripSeparator());
        }

        foreach (var (argb, key) in Palette)
        {
            Add(text.T(key), argb, () => choose(argb));
        }

        var recent = RecentColors();
        if (recent.Count > 0)
        {
            menu.Items.Add(new ToolStripSeparator());
            foreach (var argb in recent)
            {
                Add($"#{argb & 0xFFFFFF:X6}", argb, () => Pick(argb));
            }
        }

        menu.Items.Add(new ToolStripSeparator());
        Add(text.T("property.color.more"), null, () =>
        {
            using var dialog = new ColorDialog
            {
                FullOpen = true,
                AnyColor = true,
                Color = Color.FromArgb(current),
                CustomColors = recent.Select(c => ((c >> 16) & 0xFF) | (c & 0xFF00) | ((c & 0xFF) << 16)).ToArray(),
            };
            if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
            {
                Pick(Color.FromArgb(255, dialog.Color).ToArgb());
            }
            else
            {
                FocusReturnRequested?.Invoke(this, EventArgs.Empty);
            }
        });
        ThemeApplier.ApplyToolStrip(menu, _palette);
        menu.Closed += (_, _) => BeginInvoke(() =>
        {
            foreach (ToolStripItem item in menu.Items)
            {
                item.Image?.Dispose();
            }

            menu.Dispose();
        });
        menu.Show(anchor, new Point(0, anchor.Height));
    }

    private Bitmap SwatchImage(int argb)
    {
        var size = LogicalToDeviceUnits(16);
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        using var brush = new SolidBrush(Color.FromArgb(argb));
        g.FillRectangle(brush, 1, 1, size - 2, size - 2);
        g.DrawRectangle(Pens.Gray, 1, 1, size - 3, size - 3);
        return bitmap;
    }
}

/// <summary>小さな切替ボタン。選択中は強調色と太い枠。色のボタンはその色で文字を描く（白は黒地）。</summary>
internal class StyleChip : Control, IThemedControl
{
    private ThemePalette _palette = ThemePalette.Light;

    public StyleChip()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Marked
    {
        get;
        set
        {
            field = value;
            Invalidate();
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int? TextSwatch { get; set; }

    protected ThemePalette PaletteColors => _palette;

    public void PerformClick() => OnClick(EventArgs.Empty);

    public void ApplyTheme(ThemePalette palette)
    {
        _palette = palette;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // 暗色でも目立ちすぎないよう、枠は1pxにし、選択中は控えめな塗りと強調色の枠で示す。
        var g = e.Graphics;
        g.Clear(Marked ? _palette.Selected : _palette.Surface);
        using (var pen = new Pen(Marked ? _palette.Accent : _palette.Border))
        {
            g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        if (TextSwatch is int c)
        {
            var pad = LogicalToDeviceUnits(5);
            var box = new Rectangle(pad, pad, Width - pad * 2 - 1, Height - pad * 2 - 1);
            using var brush = new SolidBrush(Color.FromArgb(c));
            using var edge = new Pen(_palette.MutedText);
            g.FillRectangle(brush, box);
            g.DrawRectangle(edge, box);
            return;
        }

        TextRenderer.DrawText(g, Text, Font, ClientRectangle, _palette.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }
}

/// <summary>現在の色と▾。「A」は自動の背景、薄い表示は背景なし。</summary>
internal sealed class SwatchChip : StyleChip
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color Swatch
    {
        get;
        set
        {
            field = value;
            Invalidate();
        }
    } = Color.Red;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Auto { get; set; }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Dimmed { get; set; }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var palette = PaletteColors;
        g.Clear(palette.Surface);
        using (var border = new Pen(palette.Border))
        {
            g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        }

        var arrow = LogicalToDeviceUnits(12);
        var pad = LogicalToDeviceUnits(4);
        var box = new Rectangle(pad, pad, Width - arrow - pad * 2, Height - pad * 2);
        using (var brush = new SolidBrush(Dimmed ? Color.FromArgb(70, Swatch) : Swatch))
        {
            g.FillRectangle(brush, box);
        }

        using (var edge = new Pen(palette.MutedText))
        {
            g.DrawRectangle(edge, box);
        }

        if (Auto)
        {
            var contrast = Color.FromArgb(TextStyle.Contrast(Swatch.ToArgb()));
            TextRenderer.DrawText(g, "A", Font, box, contrast, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        TextRenderer.DrawText(g, "▾", Font, new Rectangle(Width - arrow - 2, 0, arrow, Height), palette.MutedText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

/// <summary>
/// フォント一覧。通常の字形を持つインストール済みの全フォント（@付きを除き、日本語対応に絞らない、2026-10-17利用者決定）。
/// 最初に開いたときに読み込む。各行は名前と、出力と同じGDI+で描いた見本（字形がない場合の代替も出力どおりに見える）。
/// </summary>
internal sealed class FontCombo : ComboBox
{
    private const string Sample = "Aaあ漢";
    private readonly IAnnotationPainter _painter;
    private readonly Dictionary<string, Font> _previews = [];
    private bool _loaded;

    public FontCombo(IAnnotationPainter painter)
    {
        _painter = painter;
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        MaxDropDownItems = 20;
    }

    public void ShowFamily(string family)
    {
        if (!Items.Contains(family))
        {
            Items.Add(family);
        }

        if (!Equals(SelectedItem, family))
        {
            SelectedItem = family;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ItemHeight = Font.Height + LogicalToDeviceUnits(6);
        DropDownWidth = LogicalToDeviceUnits(320);
    }

    protected override void OnDropDown(EventArgs e)
    {
        if (!_loaded)
        {
            _loaded = true;
            var current = SelectedItem as string;
            BeginUpdate();
            Items.Clear();
            Items.AddRange(_painter.FontFamilies.Cast<object>().ToArray());
            if (current is not null && !Items.Contains(current))
            {
                Items.Insert(0, current);
            }

            SelectedItem = current;
            EndUpdate();
        }

        base.OnDropDown(e);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        e.DrawBackground();
        if (e.Index < 0)
        {
            return;
        }

        var name = (string)Items[e.Index]!;
        var fore = (e.State & DrawItemState.Selected) != 0 ? SystemColors.HighlightText : ForeColor;
        var edit = (e.State & DrawItemState.ComboBoxEdit) != 0;
        var nameWidth = edit ? e.Bounds.Width : LogicalToDeviceUnits(170);
        TextRenderer.DrawText(e.Graphics, name, Font, new Rectangle(e.Bounds.X + 2, e.Bounds.Y, nameWidth - 2, e.Bounds.Height), fore,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        if (edit)
        {
            return;
        }

        if (!_previews.TryGetValue(name, out var font))
        {
            _previews[name] = font = _painter.CreateFont(name, Font.Height);
        }

        using var brush = new SolidBrush(fore);
        e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        e.Graphics.DrawString(Sample, font, brush, new PointF(e.Bounds.X + nameWidth + 6, e.Bounds.Y + 2), StringFormat.GenericTypographic);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var font in _previews.Values)
            {
                font.Dispose();
            }

            _previews.Clear();
        }

        base.Dispose(disposing);
    }
}
