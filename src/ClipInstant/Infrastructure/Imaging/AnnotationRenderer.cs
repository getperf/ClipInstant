using System.Drawing.Drawing2D;
using System.Drawing.Text;
using ClipInstant.Domain.Annotations;

namespace ClipInstant.Infrastructure.Imaging;

/// <summary>
/// 注釈のGDI+描画。焼き込み・合成コピー・画面のプレビューで同じ処理を使い、見た目と出力を一致させる。
/// 描画式（矢じりの比率・文字背景の余白）はui probe（clip_image-ui-probe 4ac8c55のImageRenderer）由来。
/// </summary>
public static class AnnotationRenderer
{
    public const int TextPadding = 3;
    private static HashSet<string>? _families;
    private static List<string>? _familyList;

    /// <summary>通常の字形を持つインストール済みフォント（縦書き用の@付きを除く）。初回の列挙は時間がかかるため結果を再利用する。</summary>
    public static IReadOnlyList<string> FontFamilies
    {
        get
        {
            if (_familyList is null)
            {
                _familyList = FontFamily.Families.Where(f => !f.Name.StartsWith('@') && f.IsStyleAvailable(FontStyle.Regular)).Select(f => f.Name).ToList();
                _families = new HashSet<string>(_familyList, StringComparer.OrdinalIgnoreCase);
            }

            return _familyList;
        }
    }

    public static bool IsInstalled(string family)
    {
        _ = FontFamilies;
        return _families!.Contains(family);
    }

    /// <summary>
    /// 書式のフォントを作る。ない・通常の字形がない場合は既定フォントへ代替する（GDI+は未知の名前を別フォントへ黙って置き換えるため、先に判定する）。
    /// </summary>
    public static Font CreateFont(string family, float pixelSize)
    {
        var name = IsInstalled(family) ? family : TextStyle.DefaultFontFamily;
        try
        {
            return new Font(name, pixelSize, FontStyle.Regular, GraphicsUnit.Pixel);
        }
        catch (ArgumentException)
        {
            return new Font(TextStyle.DefaultFontFamily, pixelSize, FontStyle.Regular, GraphicsUnit.Pixel);
        }
    }

    public static void Draw(Graphics g, Annotation annotation)
    {
        switch (annotation)
        {
            case ArrowAnnotation a:
                DrawArrow(g, new PointF(a.From.X, a.From.Y), new PointF(a.To.X, a.To.Y), a.Style.Width, Color.FromArgb(a.Style.Argb));
                break;
            case TextAnnotation t:
                DrawText(g, t.Text, new PointF(t.Position.X, t.Position.Y), t.Style);
                break;
            case BoxAnnotation b:
                DrawBox(g, b);
                break;
        }
    }

    /// <summary>
    /// 四角は囲んだ範囲の内側に、画素にそろえてぼかさずに描く（画像の端を囲んでも欠けず、範囲の外へ出ない）。
    /// 線が範囲の半分より太ければ塗りつぶしになる。
    /// </summary>
    public static void DrawBox(Graphics g, BoxAnnotation box)
    {
        int w = Math.Min(box.Style.Width, Math.Min(box.Width, box.Height));
        var mode = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.None;
        using var brush = new SolidBrush(Color.FromArgb(box.Style.Argb));
        int l = box.Left, t = box.Top, r = box.Right + 1, b = box.Bottom + 1;
        g.FillRectangle(brush, l, t, box.Width, w);
        g.FillRectangle(brush, l, b - w, box.Width, w);
        g.FillRectangle(brush, l, t + w, w, box.Height - w * 2);
        g.FillRectangle(brush, r - w, t + w, w, box.Height - w * 2);
        g.SmoothingMode = mode;
    }

    /// <summary>矢じりは終点側。太さに比例し、短い矢印では長さの6割まで縮める。</summary>
    public static void DrawArrow(Graphics g, PointF from, PointF to, float width, Color color)
    {
        float dx = to.X - from.X, dy = to.Y - from.Y, length = MathF.Sqrt(dx * dx + dy * dy);
        if (length < 0.5f)
        {
            return;
        }

        float ux = dx / length, uy = dy / length;
        float head = Math.Min(width * 4.5f, length * 0.6f), half = head * 0.55f;
        var neck = new PointF(to.X - ux * head, to.Y - uy * head);
        var mode = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(color, width) { StartCap = LineCap.Round };
        using var brush = new SolidBrush(color);
        // 軸は矢じりの内側で止め、四角い端が三角の外に出ないようにする。
        g.DrawLine(pen, from, new PointF(neck.X + ux * head * 0.3f, neck.Y + uy * head * 0.3f));
        g.FillPolygon(brush, [to, new PointF(neck.X - uy * half, neck.Y + ux * half), new PointF(neck.X + uy * half, neck.Y - ux * half)]);
        g.SmoothingMode = mode;
    }

    public static void DrawText(Graphics g, string text, PointF position, TextStyle style)
    {
        var hint = g.TextRenderingHint;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = CreateFont(style.FontFamily, style.PixelSize);
        using var brush = new SolidBrush(Color.FromArgb(style.Argb));
        if (style.Background is int fill)
        {
            var size = Measure(g, text, font);
            using var backdrop = new SolidBrush(Color.FromArgb(fill));
            g.FillRectangle(backdrop, position.X - TextPadding, position.Y - TextPadding, MathF.Ceiling(size.Width) + TextPadding * 2, MathF.Ceiling(size.Height) + TextPadding * 2);
        }

        g.DrawString(text, font, brush, position, StringFormat.GenericTypographic);
        g.TextRenderingHint = hint;
    }

    /// <summary>文字と背景の余白を含む範囲（画像の画素）。当たり判定と選択枠に使う。</summary>
    public static RectangleF TextBounds(TextAnnotation text)
    {
        using var bitmap = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bitmap);
        using var font = CreateFont(text.Style.FontFamily, text.Style.PixelSize);
        var size = Measure(g, text.Text, font);
        return new RectangleF(text.Position.X - TextPadding, text.Position.Y - TextPadding, MathF.Ceiling(size.Width) + TextPadding * 2, MathF.Ceiling(size.Height) + TextPadding * 2);
    }

    private static SizeF Measure(Graphics g, string text, Font font)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return new SizeF(lines.Max(line => g.MeasureString(line.Length == 0 ? " " : line, font, PointF.Empty, StringFormat.GenericTypographic).Width), font.GetHeight(g) * lines.Length);
    }
}
