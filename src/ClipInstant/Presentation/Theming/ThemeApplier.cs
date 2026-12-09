using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace ClipInstant.Presentation.Theming;

/// <summary>独自描画するコントロールが配色を受け取るための窓口。</summary>
public interface IThemedControl
{
    void ApplyTheme(ThemePalette palette);
}

/// <summary>コントロール木へ配色を当てる。WinForms標準のダークモードAPIは実験的なため使わない。</summary>
public static class ThemeApplier
{
    public static void Apply(Control root, ThemePalette palette)
    {
        ApplyOne(root, palette);
        foreach (Control child in root.Controls)
        {
            Apply(child, palette);
        }

        if (root is Form form)
        {
            DwmTitleBar.SetDark(form, palette.IsDark);
        }
    }

    public static void ApplyToolStrip(ToolStrip strip, ThemePalette palette)
    {
        strip.Renderer = new ThemedRenderer(palette);
        strip.BackColor = palette.Chrome;
        strip.ForeColor = palette.Text;
        if (strip.CanOverflow)
        {
            // 幅が足りない項目を受けるあふれ先は別のドロップダウンなので、個別に配色する。
            var overflow = strip.OverflowButton.DropDown;
            overflow.Renderer = new ThemedRenderer(palette);
            overflow.BackColor = palette.Surface;
            overflow.ForeColor = palette.Text;
        }

        ApplyItems(strip.Items, palette);
    }

    private static void ApplyOne(Control control, ThemePalette palette)
    {
        switch (control)
        {
            case IThemedControl themed:
                themed.ApplyTheme(palette);
                break;
            case ToolStrip strip:
                ApplyToolStrip(strip, palette);
                break;
            case Button button:
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = palette.Border;
                button.FlatAppearance.MouseOverBackColor = palette.Hover;
                button.BackColor = palette.Surface;
                button.ForeColor = palette.Text;
                break;
            case ComboBox combo:
                combo.FlatStyle = FlatStyle.Flat;
                combo.BackColor = palette.Surface;
                combo.ForeColor = palette.Text;
                break;
            case Label label:
                label.ForeColor = label.Tag is ThemeRole.Muted ? palette.MutedText : palette.Text;
                break;
            case Form form:
                form.BackColor = palette.Window;
                form.ForeColor = palette.Text;
                break;
            default:
                if (control.Tag is ThemeRole role)
                {
                    control.BackColor = BackFor(role, palette);
                    control.ForeColor = palette.Text;
                }

                break;
        }
    }

    private static Color BackFor(ThemeRole role, ThemePalette palette) => role switch
    {
        ThemeRole.Chrome => palette.Chrome,
        ThemeRole.Surface => palette.Surface,
        ThemeRole.Canvas => palette.Canvas,
        ThemeRole.Nav => palette.Nav,
        _ => palette.Window,
    };

    private static void ApplyItems(ToolStripItemCollection items, ThemePalette palette)
    {
        foreach (ToolStripItem item in items)
        {
            item.ForeColor = item.Tag is ThemeRole.Muted ? palette.MutedText : palette.Text;
            if (item is ToolStripDropDownItem dropDown)
            {
                dropDown.DropDown.BackColor = palette.Surface;
                dropDown.DropDown.Renderer = new ThemedRenderer(palette);
                ApplyItems(dropDown.DropDownItems, palette);
            }
        }
    }
}

public sealed class ThemedRenderer : ToolStripProfessionalRenderer
{
    private readonly ThemePalette _palette;

    public ThemedRenderer(ThemePalette palette)
        : base(new PaletteColorTable(palette))
    {
        _palette = palette;
        RoundedEdges = false;
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        if (e.Item.Tag is not ThemeRole.Muted)
        {
            e.TextColor = e.Item.Enabled ? _palette.Text : _palette.MutedText;
        }

        base.OnRenderItemText(e);
    }

    /// <summary>背景色を指定したステータス項目（mock表示など）だけ塗る。</summary>
    protected override void OnRenderToolStripStatusLabelBackground(ToolStripItemRenderEventArgs e)
    {
        if (e.ToolStrip is { } strip && e.Item.BackColor != strip.BackColor)
        {
            using var brush = new SolidBrush(e.Item.BackColor);
            e.Graphics.FillRectangle(brush, new Rectangle(Point.Empty, e.Item.Size));
            return;
        }

        base.OnRenderToolStripStatusLabelBackground(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = _palette.Text;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        if (e.ToolStrip is ToolStripDropDown)
        {
            using var pen = new Pen(_palette.Border);
            var r = e.AffectedBounds;
            e.Graphics.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
            return;
        }

        using var line = new Pen(_palette.Border);
        e.Graphics.DrawLine(line, 0, e.ToolStrip.Height - 1, e.ToolStrip.Width, e.ToolStrip.Height - 1);
    }
}

internal sealed class PaletteColorTable : ProfessionalColorTable
{
    private readonly ThemePalette _p;

    public PaletteColorTable(ThemePalette palette)
    {
        _p = palette;
        UseSystemColors = false;
    }

    public override Color MenuStripGradientBegin => _p.Chrome;
    public override Color MenuStripGradientEnd => _p.Chrome;
    public override Color ToolStripGradientBegin => _p.Chrome;
    public override Color ToolStripGradientMiddle => _p.Chrome;
    public override Color ToolStripGradientEnd => _p.Chrome;
    public override Color ToolStripBorder => _p.Border;
    public override Color ToolStripDropDownBackground => _p.Surface;
    public override Color ImageMarginGradientBegin => _p.Surface;
    public override Color ImageMarginGradientMiddle => _p.Surface;
    public override Color ImageMarginGradientEnd => _p.Surface;
    public override Color MenuBorder => _p.Border;
    public override Color MenuItemBorder => _p.Hover;
    public override Color MenuItemSelected => _p.Hover;
    public override Color MenuItemSelectedGradientBegin => _p.Hover;
    public override Color MenuItemSelectedGradientEnd => _p.Hover;
    public override Color MenuItemPressedGradientBegin => _p.Surface;
    public override Color MenuItemPressedGradientMiddle => _p.Surface;
    public override Color MenuItemPressedGradientEnd => _p.Surface;
    public override Color SeparatorDark => _p.Border;
    public override Color SeparatorLight => _p.Border;
    public override Color ButtonSelectedHighlight => _p.Hover;
    public override Color ButtonSelectedGradientBegin => _p.Hover;
    public override Color ButtonSelectedGradientMiddle => _p.Hover;
    public override Color ButtonSelectedGradientEnd => _p.Hover;
    public override Color ButtonSelectedBorder => _p.Border;
    public override Color ButtonPressedGradientBegin => _p.Selected;
    public override Color ButtonPressedGradientMiddle => _p.Selected;
    public override Color ButtonPressedGradientEnd => _p.Selected;
    public override Color ButtonPressedBorder => _p.Accent;
    public override Color ButtonCheckedGradientBegin => _p.Selected;
    public override Color ButtonCheckedGradientMiddle => _p.Selected;
    public override Color ButtonCheckedGradientEnd => _p.Selected;
    public override Color ButtonCheckedHighlight => _p.Selected;
    public override Color CheckBackground => _p.Selected;
    public override Color CheckSelectedBackground => _p.Selected;
    public override Color CheckPressedBackground => _p.Selected;
    public override Color StatusStripGradientBegin => _p.Chrome;
    public override Color StatusStripGradientEnd => _p.Chrome;
    public override Color OverflowButtonGradientBegin => _p.Chrome;
    public override Color OverflowButtonGradientMiddle => _p.Chrome;
    public override Color OverflowButtonGradientEnd => _p.Chrome;
    public override Color GripDark => _p.Border;
    public override Color GripLight => _p.Chrome;
}

/// <summary>Segoeのアイコンフォントからリボン用の小さなアイコンを生成する。フォントがなければ文字だけで表示する。</summary>
public static class GlyphIcons
{
    public const char Paste = '';
    public const char Copy = '';
    public const char Undo = '';
    public const char Redo = '';
    public const char CopyAll = '';
    public const char Crop = '';
    public const char ZoomOut = '';
    public const char ZoomIn = '';
    public const char Fit = '';
    public const char Text = '';
    public const char Arrow = '';
    public const char Box = '\uE739';
    public const char Mosaic = '\uE80A';
    public const char Resize = '\uE740';
    /// <summary>切れ目のある円に矢じりの付いた回転のアイコン（Segoe Fluent Icons・MDL2 AssetsのE72C）。</summary>
    public const char Rotate = '\uE72C';
    public const char Settings = '';

    private static readonly string? FontName = FindFont();

    public static Bitmap? Render(char glyph, Color color, int sizePx)
    {
        if (FontName is null)
        {
            return null;
        }

        var bitmap = new Bitmap(sizePx, sizePx);
        using var g = Graphics.FromImage(bitmap);
        using var font = new Font(FontName, sizePx * 0.8f, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.DrawString(glyph.ToString(), font, brush, new RectangleF(0, 0, sizePx, sizePx), format);
        return bitmap;
    }

    private static string? FindFont()
    {
        using var fonts = new InstalledFontCollection();
        var names = fonts.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" }.FirstOrDefault(names.Contains);
    }
}
