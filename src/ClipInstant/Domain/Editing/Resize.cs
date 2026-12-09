namespace ClipInstant.Domain.Editing;

/// <summary>画像の画素寸法（幅・高さpx）。</summary>
public readonly record struct PixelSize(int Width, int Height);

/// <summary>
/// リサイズ（2026-10-19）。倍率・寸法はリサイズを始めたときの画像（基準）に対して指定する。範囲・段階は試作値で製品値ではない。
/// 上限は幅・高さとも基準の200%（px指定も同じ）、下限は倍率10%・寸法1px。
/// </summary>
public static class Resize
{
    public const int MinPercent = 10;
    public const int MaxPercent = 200;
    public static readonly int[] Presets = [25, 50, 75, 100, 150, 200];

    /// <summary>[−][＋]で移動する段階。</summary>
    public static readonly int[] Steps = [10, 25, 33, 50, 67, 75, 100, 125, 150, 200];

    public static int MaxWidth(PixelSize basis) => basis.Width * MaxPercent / 100;

    public static int MaxHeight(PixelSize basis) => basis.Height * MaxPercent / 100;

    /// <summary>基準に倍率をかけた寸法（四捨五入、1px以上）。</summary>
    public static PixelSize ByPercent(PixelSize basis, int percent)
    {
        var p = Math.Clamp(percent, MinPercent, MaxPercent);
        return new(Math.Max(1, (int)Math.Round(basis.Width * p / 100.0, MidpointRounding.AwayFromZero)),
            Math.Max(1, (int)Math.Round(basis.Height * p / 100.0, MidpointRounding.AwayFromZero)));
    }

    /// <summary>幅を指定した寸法。縦横比を固定するなら高さを比率から求める（四捨五入）。上限・下限へ制限する。</summary>
    public static PixelSize ByWidth(PixelSize basis, PixelSize current, int width, bool locked)
    {
        var w = Math.Clamp(width, 1, MaxWidth(basis));
        var h = locked ? (int)Math.Round(basis.Height * (double)w / basis.Width, MidpointRounding.AwayFromZero) : current.Height;
        return new(w, Math.Clamp(h, 1, MaxHeight(basis)));
    }

    /// <summary>高さを指定した寸法。ByWidthの縦横を入れ替えたもの。</summary>
    public static PixelSize ByHeight(PixelSize basis, PixelSize current, int height, bool locked)
    {
        var h = Math.Clamp(height, 1, MaxHeight(basis));
        var w = locked ? (int)Math.Round(basis.Width * (double)h / basis.Height, MidpointRounding.AwayFromZero) : current.Width;
        return new(Math.Clamp(w, 1, MaxWidth(basis)), h);
    }

    /// <summary>表示する倍率（幅の比率を整数%へ丸めたもの）。</summary>
    public static int PercentOf(PixelSize basis, PixelSize size) =>
        (int)Math.Round(size.Width * 100.0 / basis.Width, MidpointRounding.AwayFromZero);

    /// <summary>倍率で表せる寸法か（縦横比を保っているか）。px指定で縦横比を変えたときはfalse。</summary>
    public static bool IsUniform(PixelSize basis, PixelSize size) =>
        ByWidth(basis, size, size.Width, locked: true) == size || ByHeight(basis, size, size.Height, locked: true) == size;

    /// <summary>倍率の段階を1つ進める・戻す。端ではそのまま。</summary>
    public static int Step(int percent, int direction) => direction > 0
        ? Steps.FirstOrDefault(s => s > percent, MaxPercent)
        : Steps.LastOrDefault(s => s < percent, MinPercent);
}

/// <summary>
/// リサイズ中の状態。基準画像と、最新の結果画像（基準と同じ寸法ならnull＝履歴に段がない）。
/// 結果は基準から作り直し、履歴の最上段を置き換える（モザイクのC2と同じ）。
/// </summary>
public sealed record ResizeSession(Guid Basis, PixelSize BasisSize, Guid? Result, PixelSize Size);
