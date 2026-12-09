using ClipInstant.Domain.Editing;

namespace ClipInstant.Domain.Annotations;

/// <summary>画像の画素座標（小数を許す）。注釈の位置に使う。</summary>
public readonly record struct ImagePoint(float X, float Y);

/// <summary>矢印の書式。色はARGB。太さは出力画像のpx。</summary>
public sealed record ArrowStyle(int Argb, int Width)
{
    public const int MinWidth = 1;
    public const int MaxWidth = 32;
    public static ArrowStyle Default { get; } = new(unchecked((int)0xFFFF0000), 4);

    public ArrowStyle Normalized() => this with { Width = Math.Clamp(Width, MinWidth, MaxWidth), Argb = Argb | unchecked((int)0xFF000000) };
}

/// <summary>四角い枠の書式（2026-10-22）。色はARGB。太さは出力画像のpx。既定値は矢印と別に保存する。</summary>
public sealed record BoxStyle(int Argb, int Width)
{
    public const int MinWidth = 1;
    public const int MaxWidth = 32;
    public static BoxStyle Default { get; } = new(unchecked((int)0xFFFF0000), 4);

    public BoxStyle Normalized() => this with { Width = Math.Clamp(Width, MinWidth, MaxWidth), Argb = Argb | unchecked((int)0xFF000000) };
}

/// <summary>
/// 文字の書式。サイズは出力画像のpx。背景はBackgroundOnのとき、BackgroundArgbがnullなら文字色に合わせた白／黒（自動）。
/// フォント名は利用者の選択をそのまま保持し、描画できない場合の代替は描画側で行う。
/// </summary>
public sealed record TextStyle(string FontFamily, int PixelSize, int Argb, bool BackgroundOn, int? BackgroundArgb)
{
    public const int MinSize = 8;
    public const int MaxSize = 200;
    public const string DefaultFontFamily = "Yu Gothic UI";
    public static TextStyle Default { get; } = new(DefaultFontFamily, 28, unchecked((int)0xFFFF0000), true, null);

    /// <summary>実際に塗る背景色（ARGB）。背景なしはnull。</summary>
    public int? Background => BackgroundOn ? BackgroundArgb ?? Contrast(Argb) : null;

    /// <summary>明るい文字（白・黄）には黒、暗い文字（赤・黒・青）には白を返す。</summary>
    public static int Contrast(int argb)
    {
        int r = (argb >> 16) & 0xFF, g = (argb >> 8) & 0xFF, b = argb & 0xFF;
        return r * 0.299 + g * 0.587 + b * 0.114 > 150 ? unchecked((int)0xFF000000) : unchecked((int)0xFFFFFFFF);
    }

    public TextStyle Normalized() => this with
    {
        FontFamily = string.IsNullOrWhiteSpace(FontFamily) ? DefaultFontFamily : FontFamily,
        PixelSize = Math.Clamp(PixelSize, MinSize, MaxSize),
        Argb = Argb | unchecked((int)0xFF000000),
        BackgroundArgb = BackgroundArgb is int bg ? bg | unchecked((int)0xFF000000) : null,
    };
}

/// <summary>
/// 焼き込み前の注釈（一時注釈）。座標は画像の画素、書式は注釈自身が持つ（次に置く既定値とは別）。
/// 不変の値で、移動・端点変更・書式変更は新しい値を返す。
/// </summary>
public abstract record Annotation
{
    /// <summary>全体をdx, dyだけ動かす。基準点は画像内（0〜width-1, 0〜height-1）へ制限する。</summary>
    public abstract Annotation MoveBy(float dx, float dy, int width, int height);

    protected static ImagePoint Clamp(ImagePoint p, int width, int height) =>
        new(Math.Clamp(p.X, 0, Math.Max(0, width - 1)), Math.Clamp(p.Y, 0, Math.Max(0, height - 1)));
}

public sealed record ArrowAnnotation(ImagePoint From, ImagePoint To, ArrowStyle Style) : Annotation
{
    /// <summary>ゼロ長に近い矢印は描かない（1画素未満）。</summary>
    public bool IsDrawable => Math.Abs(To.X - From.X) >= 1 || Math.Abs(To.Y - From.Y) >= 1;

    public override Annotation MoveBy(float dx, float dy, int width, int height) =>
        this with { From = Clamp(new(From.X + dx, From.Y + dy), width, height), To = Clamp(new(To.X + dx, To.Y + dy), width, height) };

    public ArrowAnnotation MoveFrom(float dx, float dy, int width, int height) => this with { From = Clamp(new(From.X + dx, From.Y + dy), width, height) };

    public ArrowAnnotation MoveTo(float dx, float dy, int width, int height) => this with { To = Clamp(new(To.X + dx, To.Y + dy), width, height) };
}

/// <summary>
/// 四角い枠（2026-10-22）。LeftからRight、TopからBottomまでの画素（端を含む）を囲み、線はその内側に引く。
/// 座標は画素の整数で、常に左上・右下の順に正規化して持つ。
/// </summary>
public sealed record BoxAnnotation(int Left, int Top, int Right, int Bottom, BoxStyle Style) : Annotation
{
    /// <summary>2点（端を含む画素）から作る。どちら向きのドラッグでも左上・右下へそろえる。</summary>
    public static BoxAnnotation Between(int x1, int y1, int x2, int y2, BoxStyle style) =>
        new(Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2), style);

    /// <summary>縦横とも2画素以上あるときだけ描く。</summary>
    public bool IsDrawable => Right > Left && Bottom > Top;

    public int Width => Right - Left + 1;

    public int Height => Bottom - Top + 1;

    /// <summary>大きさを保ったまま動かし、画像の外へは出さない。</summary>
    public override Annotation MoveBy(float dx, float dy, int width, int height)
    {
        var x = Math.Clamp((int)MathF.Round(dx), -Left, Math.Max(-Left, width - 1 - Right));
        var y = Math.Clamp((int)MathF.Round(dy), -Top, Math.Max(-Top, height - 1 - Bottom));
        return this with { Left = Left + x, Top = Top + y, Right = Right + x, Bottom = Bottom + y };
    }

    /// <summary>角（0=左上、1=右上、2=右下、3=左下）を動かす。向かいの角は動かさず、越えたら入れ替える。</summary>
    public BoxAnnotation MoveCorner(int corner, float dx, float dy, int width, int height)
    {
        var right = corner is 1 or 2;
        var bottom = corner is 2 or 3;
        var x = Math.Clamp((int)MathF.Round((right ? Right : Left) + dx), 0, Math.Max(0, width - 1));
        var y = Math.Clamp((int)MathF.Round((bottom ? Bottom : Top) + dy), 0, Math.Max(0, height - 1));
        return Between(right ? Left : Right, bottom ? Top : Bottom, x, y, Style);
    }
}

public sealed record TextAnnotation(string Text, ImagePoint Position, TextStyle Style) : Annotation
{
    public override Annotation MoveBy(float dx, float dy, int width, int height)
    {
        var p = Clamp(new(Position.X + dx, Position.Y + dy), width, height);
        return this with { Position = new(MathF.Round(p.X), MathF.Round(p.Y)) };
    }
}

/// <summary>次に置く注釈の既定値と、最近使った色（新しい順、最大RecentLimit）。settings.jsonへ保存する。</summary>
public sealed record AnnotationDefaults(ArrowStyle Arrow, TextStyle Text, IReadOnlyList<int> RecentColors)
{
    public const int RecentLimit = 8;
    public static AnnotationDefaults Default { get; } = new(ArrowStyle.Default, TextStyle.Default, []);

    /// <summary>次にかけるモザイクのブロック（px、2026-10-19）。注釈と同じく最後の値を保存する。</summary>
    public int MosaicBlock { get; init; } = Mosaic.DefaultBlock;

    /// <summary>次に描く四角の書式（2026-10-22）。矢印とは別に保存する。</summary>
    public BoxStyle Box { get; init; } = BoxStyle.Default;

    /// <summary>色を最近使った色の先頭へ入れる。重複は除き、上限を超えた古いものを捨てる。</summary>
    public AnnotationDefaults Remember(int argb)
    {
        var color = argb | unchecked((int)0xFF000000);
        var list = RecentColors.Where(c => c != color).Prepend(color).Take(RecentLimit).ToList();
        return this with { RecentColors = list };
    }

    public bool Equals(AnnotationDefaults? other) =>
        other is not null && Arrow == other.Arrow && Text == other.Text && Box == other.Box && MosaicBlock == other.MosaicBlock && RecentColors.SequenceEqual(other.RecentColors);

    public override int GetHashCode() => HashCode.Combine(Arrow, Text, Box, MosaicBlock, RecentColors.Count);
}
