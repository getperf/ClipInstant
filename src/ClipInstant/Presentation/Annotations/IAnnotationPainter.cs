using ClipInstant.Domain.Annotations;

namespace ClipInstant.Presentation.Annotations;

/// <summary>
/// 画面のプレビュー・当たり判定に使う注釈の描画。焼き込み・コピーと同じ描画処理へBootstrapで接続し、見た目と出力を一致させる。
/// 座標は画像の画素（呼び出し側が倍率・スクロールを変換に入れる）。
/// </summary>
public interface IAnnotationPainter
{
    void Draw(Graphics g, Annotation annotation);

    /// <summary>ドラッグ中の矢印の仮表示。</summary>
    void DrawArrow(Graphics g, PointF from, PointF to, float width, Color color);

    /// <summary>文字と背景の余白を含む範囲（画像の画素）。</summary>
    RectangleF TextBounds(TextAnnotation text);

    /// <summary>入力欄用のフォント。描画と同じ代替規則（ない・通常の字形がないフォントは既定へ）を使う。</summary>
    Font CreateFont(string family, float pixelSize);

    /// <summary>選べるフォント（通常の字形を持つインストール済み、@付きを除く。日本語対応に絞らない）。</summary>
    IReadOnlyList<string> FontFamilies { get; }

    bool IsInstalled(string family);
}
