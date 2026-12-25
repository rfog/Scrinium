using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Scrinium.Ocr.App;

/// <summary>A page to look at: fitted in its place at zoom 1, and moved by dragging it when it is larger.</summary>
internal sealed class PageView : UserControl
{
    const double Gap = 16;
    readonly Image _image = new() { Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Gap) };
    readonly MarkLayer _marks = new() { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Gap) };
    readonly ScrollViewer _scroll;
    double _zoom = 1;
    Point? _from;
    Vector _fromOffset;

    /// <summary>Where the page was put by the program: getting there is not a move of the person, and following it back would never end.</summary>
    Vector? _put;

    public PageView()
    {
        RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.HighQuality);
        _scroll = new ScrollViewer { Content = new Panel { Children = { _image, _marks } }, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Content = _scroll;
        SizeChanged += (_, _) => Fit();
        _scroll.ScrollChanged += (_, _) => { if (_zoom > 1 && _scroll.Offset != _put) Moved?.Invoke(this); };
        AddHandler(PointerWheelChangedEvent, OnWheel, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(PointerTouchPadGestureMagnifyEvent, (_, e) => { AskZoom(e.Delta.X, 0.15); e.Handled = true; });
        _image.PointerPressed += (_, e) => { _from = e.GetPosition(this); _fromOffset = _scroll.Offset; e.Pointer.Capture(_image); };
        _image.PointerMoved += (_, e) => { if (_from is { } from) _scroll.Offset = _fromOffset - (e.GetPosition(this) - from); };
        _image.PointerReleased += (_, e) =>
        {
            var moved = _from is { } from ? e.GetPosition(this) - from : default;
            var pressed = _from != null && Math.Abs(moved.X) + Math.Abs(moved.Y) < 5;
            _from = null;
            e.Pointer.Capture(null);
            if (!pressed) return;
            var at = e.GetPosition(_image);
            Pressed?.Invoke(new Point(at.X / _image.Width, at.Y / _image.Height));
        };
        _image.PointerCaptureLost += (_, _) => _from = null;
    }

    /// <summary>The person moved the page.</summary>
    public event Action<PageView> Moved;

    /// <summary>Clicked, not dragged: where, from 0 to 1 of the page.</summary>
    public event Action<Point> Pressed;

    /// <summary>The wheel with Ctrl (Cmd), or two fingers on the trackpad of a Mac: in or out.</summary>
    public event Action<int> ZoomAsked;

    public double Zoom
    {
        get => _zoom;
        set { var at = Place; _zoom = value; Fit(); UpdateLayout(); Place = at; }
    }

    public void Show(Bitmap bitmap)
    {
        var old = _image.Source as Bitmap;
        _image.Source = bitmap;
        Fit();
        if (!ReferenceEquals(old, bitmap)) old?.Dispose();
    }

    /// <summary>What is outlined, from 0 to 1 of the page, and whether it is the one being looked at; null = nothing.</summary>
    public IReadOnlyList<(Rect Where, bool Main)> Marks { set => _marks.Show(value); }

    /// <summary>Brings that part to the middle when the page does not fit.</summary>
    public void Reveal(Rect part) { UpdateLayout(); if (_zoom > 1) Place = new Vector(part.Center.X, part.Center.Y); }

    /// <summary>Which point of the page is in the middle, from 0 to 1.</summary>
    public Vector Place
    {
        get => new(Part(_scroll.Offset.X, _scroll.Extent.Width, _scroll.Viewport.Width), Part(_scroll.Offset.Y, _scroll.Extent.Height, _scroll.Viewport.Height));
        set
        {
            _scroll.Offset = new Vector(Math.Max(0, value.X * _scroll.Extent.Width - _scroll.Viewport.Width / 2), Math.Max(0, value.Y * _scroll.Extent.Height - _scroll.Viewport.Height / 2));
            _put = _scroll.Offset; // as it was left, within the limits
        }
    }

    static double Part(double offset, double extent, double viewport) => extent <= 0 ? 0.5 : (offset + viewport / 2) / extent;

    void Fit()
    {
        if (_image.Source is not Bitmap bitmap || Bounds.Width < 50 || Bounds.Height < 50) return;
        var scale = Math.Min((Bounds.Width - 2 * Gap) / bitmap.PixelSize.Width, (Bounds.Height - 2 * Gap) / bitmap.PixelSize.Height) * _zoom;
        _image.Width = Math.Max(1, bitmap.PixelSize.Width * scale);
        _image.Height = Math.Max(1, bitmap.PixelSize.Height * scale);
        (_marks.Width, _marks.Height) = (_image.Width, _image.Height);
        _image.Cursor = _zoom > 1 ? new Cursor(StandardCursorType.SizeAll) : Cursor.Default;
    }

    void OnWheel(object sender, PointerWheelEventArgs e)
    {
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0) return;
        AskZoom(e.Delta.Y, 0.3);
        e.Handled = true;
    }

    double _asked;

    /// <summary>A mouse gives one whole turn at a time and a trackpad many small ones: a step for each would jump to the end.</summary>
    void AskZoom(double turn, double step)
    {
        if (Math.Sign(turn) != Math.Sign(_asked)) _asked = 0;
        _asked += turn;
        if (Math.Abs(_asked) < step) return;
        ZoomAsked?.Invoke(Math.Sign(_asked));
        _asked = 0;
    }

    /// <summary>The outlines over the page. They are not themed: the paper is light always.</summary>
    sealed class MarkLayer : Control
    {
        static readonly Pen Other = new(new SolidColorBrush(Color.Parse("#D9822B")), 1.5), Main = new(new SolidColorBrush(Color.Parse("#C2281D")), 2.5);
        static readonly IBrush Inside = new SolidColorBrush(Color.Parse("#30D9822B")), MainInside = new SolidColorBrush(Color.Parse("#38C2281D"));
        IReadOnlyList<(Rect Where, bool Main)> _marks;

        public void Show(IReadOnlyList<(Rect Where, bool Main)> marks) { _marks = marks; InvalidateVisual(); }

        public override void Render(DrawingContext context)
        {
            foreach (var (where, main) in _marks ?? Array.Empty<(Rect, bool)>())
                context.DrawRectangle(main ? MainInside : Inside, main ? Main : Other, new Rect(where.X * Bounds.Width, where.Y * Bounds.Height, where.Width * Bounds.Width, where.Height * Bounds.Height).Inflate(2), 2, 2);
        }
    }
}
