using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr.App;

/// <summary>A page to be straightened and cut by hand: it is turned under a frame whose sides and corners are dragged.</summary>
internal sealed class FrameEditor : Control
{
    const double Gap = 24, Grip = 14, Least = 0.05;
    Bitmap _page;
    double _angle;
    PageBox _box = PageBox.Whole;

    // What is being dragged: -1, 0 or 1 for each side; both 0 = the whole frame
    (int X, int Y)? _drag;
    Point _from;
    PageBox _fromBox;

    public FrameEditor()
    {
        Focusable = true;
        ClipToBounds = true;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        AutomationProperties.SetName(this, "Recorte de la página");
    }

    protected override Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Avalonia.Automation.Peers.ControlAutomationPeer(this);

    public PageBox Box { get => _box; set { _box = value; InvalidateVisual(); } }

    /// <summary>Degrees clockwise.</summary>
    public double Angle { get => _angle; set { _angle = value; InvalidateVisual(); } }

    /// <summary>Instead of the frame, a line from top to bottom, as a fraction of the width; null = the frame.</summary>
    public double? Cut { get => _cut; set { _cut = value is { } at ? Math.Clamp(at, Least, 1 - Least) : null; InvalidateVisual(); } }
    double? _cut;

    public void Show(Bitmap page)
    {
        var old = _page;
        _page = page;
        InvalidateVisual();
        old?.Dispose();
    }

    /// <summary>Where the page is, before being turned.</summary>
    Rect PageRect()
    {
        double w = _page.PixelSize.Width, h = _page.PixelSize.Height, scale = Math.Max(0.01, Math.Min((Bounds.Width - 2 * Gap) / w, (Bounds.Height - 2 * Gap) / h));
        return new Rect((Bounds.Width - w * scale) / 2, (Bounds.Height - h * scale) / 2, w * scale, h * scale);
    }

    Rect FrameRect() { var page = PageRect(); return new Rect(new Point(page.X + _box.Left * page.Width, page.Y + _box.Top * page.Height), new Point(page.X + _box.Right * page.Width, page.Y + _box.Bottom * page.Height)); }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // so it is touched everywhere
        if (_page == null || Bounds.Width < 60 || Bounds.Height < 60) return;
        Rect page = PageRect(), frame = FrameRect();
        using (context.PushClip(page))
        using (context.PushTransform(Matrix.CreateTranslation(-page.Center.X, -page.Center.Y) * Matrix.CreateRotation(_angle * Math.PI / 180) * Matrix.CreateTranslation(page.Center.X, page.Center.Y)))
            context.DrawImage(_page, page);
        if (_cut is { } cut)
        {
            var at = page.Left + cut * page.Width;
            var colour = new SolidColorBrush(Color.Parse("#EF8354"));
            context.DrawLine(new Pen(Brushes.White, 4), new Point(at, page.Top - 8), new Point(at, page.Bottom + 8));
            context.DrawLine(new Pen(colour, 2), new Point(at, page.Top - 8), new Point(at, page.Bottom + 8));
            context.DrawEllipse(colour, new Pen(Brushes.White, 1.5), new Point(at, page.Center.Y), 8, 8);
            return;
        }
        var outside = new SolidColorBrush(Colors.Black, 0.5);
        context.FillRectangle(outside, new Rect(page.TopLeft, new Point(page.Right, frame.Top)));
        context.FillRectangle(outside, new Rect(new Point(page.Left, frame.Bottom), page.BottomRight));
        context.FillRectangle(outside, new Rect(new Point(page.Left, frame.Top), new Point(frame.Left, frame.Bottom)));
        context.FillRectangle(outside, new Rect(new Point(frame.Right, frame.Top), new Point(page.Right, frame.Bottom)));
        // Level lines, to compare those of the text with
        var level = new Pen(new SolidColorBrush(Color.Parse("#2F80C4"), 0.35));
        for (var i = 1; i < 12; i++) { var y = frame.Top + frame.Height * i / 12; context.DrawLine(level, new Point(frame.Left, y), new Point(frame.Right, y)); }
        var line = new SolidColorBrush(Color.Parse("#EF8354"));
        context.DrawRectangle(new Pen(line, 2), frame);
        foreach (var x in new[] { frame.Left, frame.Center.X, frame.Right })
            foreach (var y in new[] { frame.Top, frame.Center.Y, frame.Bottom })
                if (x != frame.Center.X || y != frame.Center.Y) context.DrawRectangle(line, new Pen(Brushes.White), new Rect(x - 5, y - 5, 10, 10), 2, 2);
    }

    (int X, int Y)? At(Point point)
    {
        if (_page == null) return null;
        var frame = FrameRect();
        if (!frame.Inflate(Grip).Contains(point)) return null;
        int Side(double at, double low, double high) => Math.Abs(at - low) <= Grip && at - low <= high - at ? -1 : Math.Abs(at - high) <= Grip ? 1 : 0;
        return (Side(point.X, frame.Left, frame.Right), Side(point.Y, frame.Top, frame.Bottom));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (_cut != null && _page != null)
        {
            // Wherever it is touched the line goes there
            _drag = (1, 0);
            e.Pointer.Capture(this);
            CutAt(e.GetPosition(this));
            return;
        }
        (_drag, _from, _fromBox) = (At(e.GetPosition(this)), e.GetPosition(this), _box);
        if (_drag != null) e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);
        if (_cut != null) { if (_drag != null) CutAt(point); else Cursor = new Cursor(StandardCursorType.SizeWestEast); return; }
        if (_drag is not { } drag)
        {
            Cursor = new Cursor(At(point) switch
            {
                null => StandardCursorType.Arrow, (0, 0) => StandardCursorType.SizeAll, (0, _) => StandardCursorType.SizeNorthSouth, (_, 0) => StandardCursorType.SizeWestEast,
                var (x, y) => x == y ? StandardCursorType.TopLeftCorner : StandardCursorType.TopRightCorner,
            });
            return;
        }
        var page = PageRect();
        Move(drag, _fromBox, (point.X - _from.X) / page.Width, (point.Y - _from.Y) / page.Height);
    }

    void CutAt(Point point) { var page = PageRect(); Cut = (point.X - page.X) / page.Width; }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); _drag = null; e.Pointer.Capture(null); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); _drag = null; }

    /// <summary>The arrows move the frame; with Shift, its right and lower sides.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        const double Step = 0.002;
        var (x, y) = e.Key switch { Key.Left => (-Step, 0.0), Key.Right => (Step, 0.0), Key.Up => (0.0, -Step), Key.Down => (0.0, Step), _ => (0.0, 0.0) };
        if (_page == null || x == 0 && y == 0) return;
        if (_cut != null) { Cut += x; e.Handled = true; return; }
        Move(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? (Math.Sign(Math.Abs(x)), Math.Sign(Math.Abs(y))) : (0, 0), _box, x, y);
        e.Handled = true;
    }

    void Move((int X, int Y) side, PageBox from, double dx, double dy)
    {
        var (left, top, right, bottom) = (from.Left, from.Top, from.Right, from.Bottom);
        if (side == (0, 0))
        {
            dx = Math.Clamp(dx, -left, 1 - right); dy = Math.Clamp(dy, -top, 1 - bottom);
            Box = new(left + dx, top + dy, right + dx, bottom + dy);
        }
        else
        {
            if (side.X < 0) left = Math.Clamp(left + dx, 0, right - Least); else if (side.X > 0) right = Math.Clamp(right + dx, left + Least, 1);
            if (side.Y < 0) top = Math.Clamp(top + dy, 0, bottom - Least); else if (side.Y > 0) bottom = Math.Clamp(bottom + dy, top + Least, 1);
            Box = new(left, top, right, bottom);
        }
    }

    /// <summary>«0,3° a la derecha»</summary>
    public static string Say(double angle) => Math.Abs(angle) < 0.005 ? "sin inclinar" : Math.Abs(angle).ToString("0.##", CultureInfo.GetCultureInfo("es-ES")) + "° a la " + (angle > 0 ? "derecha" : "izquierda");
}
