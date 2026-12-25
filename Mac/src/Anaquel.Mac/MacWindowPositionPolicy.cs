using Avalonia;

namespace Anaquel.Mac;

internal static class MacWindowPositionPolicy
{
    internal static PixelPoint? Restore(int? savedX, int? savedY, double width, double height, double scaling,
        IReadOnlyList<PixelRect> workingAreas, PixelRect? primaryWorkingArea)
    {
        if (savedX is null || savedY is null || workingAreas.Count == 0) return null;

        var safeScaling = double.IsFinite(scaling) && scaling > 0 ? scaling : 1;
        var pixelWidth = ToPixels(width, safeScaling);
        var pixelHeight = ToPixels(height, safeScaling);
        var savedBounds = new PixelRect(savedX.Value, savedY.Value, pixelWidth, pixelHeight);
        var bestIntersection = workingAreas
            .Select(area => (Area: area, Intersection: savedBounds.Intersect(area)))
            .OrderByDescending(candidate => (long)candidate.Intersection.Width * candidate.Intersection.Height)
            .First();

        var minimumVisibleWidth = Math.Min(pixelWidth, ToPixels(160, safeScaling));
        var minimumVisibleHeight = Math.Min(pixelHeight, ToPixels(80, safeScaling));
        if (bestIntersection.Intersection.Width >= minimumVisibleWidth &&
            bestIntersection.Intersection.Height >= minimumVisibleHeight)
            return new PixelPoint(savedX.Value, savedY.Value);

        var target = primaryWorkingArea is { Width: > 0, Height: > 0 } primary
            ? primary
            : workingAreas[0];
        var x = pixelWidth <= target.Width
            ? Math.Clamp(savedX.Value, target.X, target.Right - pixelWidth)
            : target.X;
        var y = pixelHeight <= target.Height
            ? Math.Clamp(savedY.Value, target.Y, target.Bottom - pixelHeight)
            : target.Y;
        return new PixelPoint(x, y);
    }

    private static int ToPixels(double logicalSize, double scaling)
    {
        if (!double.IsFinite(logicalSize) || logicalSize <= 0) return 1;
        return (int)Math.Clamp(Math.Ceiling(logicalSize * scaling), 1, int.MaxValue);
    }
}
