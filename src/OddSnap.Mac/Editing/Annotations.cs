using Avalonia;
using Avalonia.Media;

namespace OddSnap.Mac.Editing;

public enum EditorTool
{
    Pen,
    Highlighter,
    Arrow,
    Rectangle,
    Redact
}

/// <summary>One mark on a screenshot, in image pixel coordinates so it exports at full resolution.</summary>
public abstract record Annotation(Color Color, double Thickness);

public sealed record StrokeAnnotation(IReadOnlyList<Point> Points, Color Color, double Thickness, bool Highlighter)
    : Annotation(Color, Thickness);

public sealed record ArrowAnnotation(Point Start, Point End, Color Color, double Thickness)
    : Annotation(Color, Thickness);

public sealed record RectangleAnnotation(Rect Bounds, Color Color, double Thickness)
    : Annotation(Color, Thickness);

/// <summary>A solid box that hides what is under it (passwords, names), the safe way to redact.</summary>
public sealed record RedactAnnotation(Rect Bounds)
    : Annotation(Colors.Black, 0);

/// <summary>Geometry shared by the editor's drawing and its tests.</summary>
public static class AnnotationGeometry
{
    /// <summary>The two back corners of an arrow head at <paramref name="end"/>.</summary>
    public static (Point Left, Point Right) ArrowHead(Point start, Point end, double thickness)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 0.0001)
            return (end, end);

        var headLength = Math.Min(Math.Max(12, thickness * 4.5), length * 0.6);
        const double Spread = 28 * Math.PI / 180;
        var angle = Math.Atan2(dy, dx);
        var left = new Point(end.X - headLength * Math.Cos(angle - Spread), end.Y - headLength * Math.Sin(angle - Spread));
        var right = new Point(end.X - headLength * Math.Cos(angle + Spread), end.Y - headLength * Math.Sin(angle + Spread));
        return (left, right);
    }

    /// <summary>The rectangle spanned by two corners, whichever way the drag went.</summary>
    public static Rect Normalize(Point a, Point b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));

    /// <summary>
    /// Where an image of <paramref name="imageSize"/> sits when fitted inside <paramref name="bounds"/>
    /// without distortion, never enlarged past its own size.
    /// </summary>
    public static Rect FitRect(Size imageSize, Size bounds, double maxScale = 1.0)
    {
        if (imageSize.Width <= 0 || imageSize.Height <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
            return default;
        var scale = Math.Min(maxScale, Math.Min(bounds.Width / imageSize.Width, bounds.Height / imageSize.Height));
        var width = imageSize.Width * scale;
        var height = imageSize.Height * scale;
        return new Rect((bounds.Width - width) / 2, (bounds.Height - height) / 2, width, height);
    }

    /// <summary>Whether a finished drag is big enough to keep (a click by mistake is not).</summary>
    public static bool IsMeaningful(Annotation annotation) => annotation switch
    {
        StrokeAnnotation stroke => stroke.Points.Count >= 2,
        ArrowAnnotation arrow => Distance(arrow.Start, arrow.End) >= 4,
        RectangleAnnotation rect => rect.Bounds.Width >= 3 && rect.Bounds.Height >= 3,
        RedactAnnotation redact => redact.Bounds.Width >= 3 && redact.Bounds.Height >= 3,
        _ => false,
    };

    private static double Distance(Point a, Point b) => Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2));
}

/// <summary>Draws annotations with any drawing context: the live canvas and the export use the same code.</summary>
public static class AnnotationRenderer
{
    public static void Draw(DrawingContext context, IEnumerable<Annotation> annotations)
    {
        foreach (var annotation in annotations)
            Draw(context, annotation);
    }

    public static void Draw(DrawingContext context, Annotation annotation)
    {
        switch (annotation)
        {
            case StrokeAnnotation stroke:
                DrawStroke(context, stroke);
                break;
            case ArrowAnnotation arrow:
                DrawArrow(context, arrow);
                break;
            case RectangleAnnotation rect:
                context.DrawRectangle(null, Pen(rect.Color, rect.Thickness, PenLineJoin.Miter), rect.Bounds);
                break;
            case RedactAnnotation redact:
                context.FillRectangle(Brushes.Black, redact.Bounds);
                break;
        }
    }

    private static void DrawStroke(DrawingContext context, StrokeAnnotation stroke)
    {
        if (stroke.Points.Count < 2)
            return;
        var color = stroke.Highlighter ? Color.FromArgb(96, stroke.Color.R, stroke.Color.G, stroke.Color.B) : stroke.Color;
        var thickness = stroke.Highlighter ? stroke.Thickness * 4 : stroke.Thickness;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(stroke.Points[0], isFilled: false);
            for (var i = 1; i < stroke.Points.Count; i++)
                g.LineTo(stroke.Points[i]);
            g.EndFigure(isClosed: false);
        }

        var pen = new Pen(new SolidColorBrush(color), thickness, lineCap: stroke.Highlighter ? PenLineCap.Square : PenLineCap.Round, lineJoin: PenLineJoin.Round);
        context.DrawGeometry(null, pen, geometry);
    }

    private static void DrawArrow(DrawingContext context, ArrowAnnotation arrow)
    {
        var (left, right) = AnnotationGeometry.ArrowHead(arrow.Start, arrow.End, arrow.Thickness);
        var pen = Pen(arrow.Color, arrow.Thickness, PenLineJoin.Round);
        // Stop the shaft inside the head so its round cap does not poke through the tip.
        var shaftEnd = new Point((left.X + right.X) / 2, (left.Y + right.Y) / 2);
        context.DrawLine(pen, arrow.Start, shaftEnd);
        var head = new StreamGeometry();
        using (var g = head.Open())
        {
            g.BeginFigure(arrow.End, isFilled: true);
            g.LineTo(left);
            g.LineTo(right);
            g.EndFigure(isClosed: true);
        }

        context.DrawGeometry(new SolidColorBrush(arrow.Color), new Pen(new SolidColorBrush(arrow.Color), 1, lineJoin: PenLineJoin.Round), head);
    }

    private static Pen Pen(Color color, double thickness, PenLineJoin join) =>
        new(new SolidColorBrush(color), thickness, lineCap: PenLineCap.Round, lineJoin: join);
}
