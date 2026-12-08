using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace OddSnap.Mac.Editing;

/// <summary>
/// Shows a screenshot fitted to the window and lets the person draw on it. Marks are stored in
/// image pixels and drawn through the same renderer the export uses, so what is on screen is
/// exactly what gets saved.
/// </summary>
public sealed class AnnotationCanvas : Control
{
    private readonly List<Annotation> _annotations = [];
    private readonly Stack<Annotation> _redo = new();
    private Annotation? _inProgress;
    private Point _dragStart;
    private List<Point>? _strokePoints;

    public AnnotationCanvas(Bitmap image, int pixelWidth, int pixelHeight)
    {
        Image = image;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        ClipToBounds = true;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    public Bitmap Image { get; }
    public int PixelWidth { get; }
    public int PixelHeight { get; }
    public EditorTool Tool { get; set; } = EditorTool.Arrow;
    public Color Color { get; set; } = Color.FromRgb(0xE5, 0x39, 0x35);

    /// <summary>Line thickness in image pixels.</summary>
    public double Thickness { get; set; } = 6;

    public IReadOnlyList<Annotation> Annotations => _annotations;
    public bool HasChanges => _annotations.Count > 0;
    public bool CanUndo => _annotations.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public event Action? Changed;

    public void Undo()
    {
        if (_annotations.Count == 0)
            return;
        _redo.Push(_annotations[^1]);
        _annotations.RemoveAt(_annotations.Count - 1);
        OnChanged();
    }

    public void Redo()
    {
        if (_redo.Count == 0)
            return;
        _annotations.Add(_redo.Pop());
        OnChanged();
    }

    /// <summary>
    /// Where the image sits in the control. Its natural size is its pixels divided by the
    /// display's scale, so a Retina capture shows at the size it had on screen, never larger.
    /// </summary>
    private Rect ImageRect
    {
        get
        {
            var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            return AnnotationGeometry.FitRect(new Size(PixelWidth / scaling, PixelHeight / scaling), Bounds.Size);
        }
    }

    private double ViewScale => PixelWidth > 0 ? ImageRect.Width / PixelWidth : 1;

    private Point ToImage(Point view)
    {
        var rect = ImageRect;
        var scale = ViewScale;
        if (scale <= 0)
            return default;
        var x = Math.Clamp((view.X - rect.X) / scale, 0, PixelWidth);
        var y = Math.Clamp((view.Y - rect.Y) / scale, 0, PixelHeight);
        return new Point(x, y);
    }

    public override void Render(DrawingContext context)
    {
        var rect = ImageRect;
        if (rect.Width <= 0)
            return;

        context.DrawImage(Image, rect);
        var scale = ViewScale;
        using (context.PushClip(rect))
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(rect.X, rect.Y)))
        {
            AnnotationRenderer.Draw(context, _annotations);
            if (_inProgress is not null)
                AnnotationRenderer.Draw(context, _inProgress);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        Focus();
        e.Pointer.Capture(this);
        _dragStart = ToImage(e.GetPosition(this));
        _strokePoints = Tool is EditorTool.Pen or EditorTool.Highlighter ? [_dragStart] : null;
        _inProgress = Build(_dragStart);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_inProgress is null)
            return;
        var point = ToImage(e.GetPosition(this));
        _strokePoints?.Add(point);
        _inProgress = Build(point);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_inProgress is null)
            return;
        var finished = Build(ToImage(e.GetPosition(this)));
        _inProgress = null;
        _strokePoints = null;
        e.Pointer.Capture(null);
        if (AnnotationGeometry.IsMeaningful(finished))
        {
            _annotations.Add(finished);
            _redo.Clear();
            OnChanged();
        }
        else
        {
            InvalidateVisual();
        }
    }

    private Annotation Build(Point current) => Tool switch
    {
        EditorTool.Pen => new StrokeAnnotation((_strokePoints ?? [current]).ToList(), Color, Thickness, Highlighter: false),
        EditorTool.Highlighter => new StrokeAnnotation((_strokePoints ?? [current]).ToList(), Color, Thickness, Highlighter: true),
        EditorTool.Arrow => new ArrowAnnotation(_dragStart, current, Color, Thickness),
        EditorTool.Rectangle => new RectangleAnnotation(AnnotationGeometry.Normalize(_dragStart, current), Color, Thickness),
        _ => new RedactAnnotation(AnnotationGeometry.Normalize(_dragStart, current)),
    };

    private void OnChanged()
    {
        InvalidateVisual();
        Changed?.Invoke();
    }

    /// <summary>The screenshot with every mark, at full resolution, as PNG bytes.</summary>
    public byte[] ExportPng()
    {
        using var target = new RenderTargetBitmap(new PixelSize(PixelWidth, PixelHeight), new Vector(96, 96));
        using (var context = target.CreateDrawingContext())
        {
            context.DrawImage(Image, new Rect(0, 0, PixelWidth, PixelHeight));
            AnnotationRenderer.Draw(context, _annotations);
        }

        using var stream = new MemoryStream();
        target.Save(stream);
        return stream.ToArray();
    }
}
