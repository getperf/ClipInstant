namespace ClipInstant.Domain.Editing;

/// <summary>画像座標の整数矩形。右端・下端を含めない。</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsValid => Width > 0 && Height > 0;
    public bool Contains(PixelRect other) =>
        other.IsValid && other.X >= X && other.Y >= Y && other.Right <= Right && other.Bottom <= Bottom;

    /// <summary>始点・終点の画素を両方含む矩形。端点は寸法内へ制限する（編集契約の座標規則）。</summary>
    public static PixelRect FromPoints(int x1, int y1, int x2, int y2, int width, int height)
    {
        int left = Math.Clamp(Math.Min(x1, x2), 0, width - 1), right = Math.Clamp(Math.Max(x1, x2), 0, width - 1);
        int top = Math.Clamp(Math.Min(y1, y2), 0, height - 1), bottom = Math.Clamp(Math.Max(y1, y2), 0, height - 1);
        return new(left, top, right - left + 1, bottom - top + 1);
    }
}
