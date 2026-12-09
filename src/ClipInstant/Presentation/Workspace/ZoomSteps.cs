namespace ClipInstant.Presentation.Workspace;

/// <summary>表示倍率の計算。表示だけの状態で、画像・履歴・コピー寸法には影響しない。</summary>
public static class ZoomSteps
{
    /// <summary>試作の段階（10%〜800%）。model probeの段階を参考にした試作値。</summary>
    public static readonly float[] Steps = [0.1f, 0.25f, 0.5f, 0.75f, 1f, 1.5f, 2f, 3f, 4f, 6f, 8f];
    public static float Min => Steps[0];
    public static float Max => Steps[^1];

    /// <summary>現在値の次の段階。全体表示で段階外の値になっていても、その次の段階へ進む。</summary>
    public static float Next(float zoom, int direction)
    {
        if (direction > 0)
        {
            foreach (var step in Steps)
            {
                if (step > zoom + 0.001f) return step;
            }
            return Max;
        }

        for (var i = Steps.Length - 1; i >= 0; i--)
        {
            if (Steps[i] < zoom - 0.001f) return Steps[i];
        }
        return Min;
    }

    /// <summary>画像全体が表示域に収まる最大の倍率。100%を超えて拡大しない。</summary>
    public static float Fit(Size image, Size viewport)
    {
        if (image.Width <= 0 || image.Height <= 0 || viewport.Width <= 0 || viewport.Height <= 0) return 1f;
        var zoom = Math.Min((float)viewport.Width / image.Width, (float)viewport.Height / image.Height);
        return Math.Clamp(zoom, Min, 1f);
    }

    /// <summary>表示寸法。全体表示の倍率で表示域をわずかに超えないよう、浮動小数の誤差を切り捨てる。</summary>
    public static Size Scaled(Size image, float zoom) =>
        new((int)Math.Ceiling(image.Width * (double)zoom - 0.001), (int)Math.Ceiling(image.Height * (double)zoom - 0.001));

    public static int Percent(float zoom) => (int)Math.Round(zoom * 100);
}
