using Avalonia.Media;
using Avalonia.Media.Immutable;
using Scrinium.Core;

namespace Anaquel.Mac;

/// <summary>The icon and colour of each kind of file, from the table shared with Anaquel for Windows (<see cref="FileKinds"/>); each made once.</summary>
internal static class MacFileKinds
{
    private static readonly Dictionary<string, Geometry> Geometries = new(StringComparer.Ordinal);
    private static readonly Dictionary<int, IBrush> Brushes = new();

    public static FileKinds.Kind Of(bool isDirectory, string extension) => FileKinds.Of(isDirectory, extension);

    public static Geometry GeometryOf(FileKinds.Kind kind)
    {
        if (!Geometries.TryGetValue(kind.Icon, out var geometry)) Geometries[kind.Icon] = geometry = Geometry.Parse(kind.Path);
        return geometry;
    }

    public static IBrush BrushOf(FileKinds.Kind kind)
    {
        if (!Brushes.TryGetValue(kind.Rgb, out var brush))
            Brushes[kind.Rgb] = brush = new ImmutableSolidColorBrush(Color.FromRgb((byte)(kind.Rgb >> 16), (byte)(kind.Rgb >> 8), (byte)kind.Rgb));
        return brush;
    }
}
