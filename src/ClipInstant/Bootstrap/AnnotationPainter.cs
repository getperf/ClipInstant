using ClipInstant.Domain.Annotations;
using ClipInstant.Infrastructure.Imaging;
using ClipInstant.Presentation.Annotations;

namespace ClipInstant.Bootstrap;

/// <summary>Presentationの描画境界をInfrastructureの注釈描画へ接続する。</summary>
internal sealed class AnnotationPainter : IAnnotationPainter
{
    public void Draw(Graphics g, Annotation annotation) => AnnotationRenderer.Draw(g, annotation);

    public void DrawArrow(Graphics g, PointF from, PointF to, float width, Color color) => AnnotationRenderer.DrawArrow(g, from, to, width, color);

    public RectangleF TextBounds(TextAnnotation text) => AnnotationRenderer.TextBounds(text);

    public Font CreateFont(string family, float pixelSize) => AnnotationRenderer.CreateFont(family, pixelSize);

    public IReadOnlyList<string> FontFamilies => AnnotationRenderer.FontFamilies;

    public bool IsInstalled(string family) => AnnotationRenderer.IsInstalled(family);
}
