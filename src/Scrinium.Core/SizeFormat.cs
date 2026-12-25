namespace Scrinium.Core;

public static class SizeFormat
{
    /// <summary>Sizes as the apps show them: whole KB (at least 1), then MB and GB with one or two decimals.</summary>
    public static string Format(long bytes)
    {
        if (bytes < 1024 * 1024) return Math.Max(1, bytes / 1024) + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / (1024.0 * 1024)).ToString("0.#") + " MB";
        return (bytes / (1024.0 * 1024 * 1024)).ToString("0.##") + " GB";
    }
}
