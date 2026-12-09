namespace ClipInstant.Domain.Editing;

/// <summary>モザイクのブロック（一辺の出力画像px）。範囲・既定値は試作値（2026-10-19）で製品値ではない。</summary>
public static class Mosaic
{
    public const int MinBlock = 2;
    public const int MaxBlock = 100;
    public const int DefaultBlock = 16;

    public static int Clamp(int block) => Math.Clamp(block, MinBlock, MaxBlock);
}

/// <summary>
/// 大きさを調整できる直前のモザイク（2026-10-19利用者決定のC2）。Resultはこのモザイクで作った現在画像のID。
/// 履歴の最上段がこのモザイクである間だけ有効で、再適用は1つ前の画像から作り直してその段を置き換える。
/// </summary>
public sealed record MosaicEdit(PixelRect Area, int Block, Guid Result);
