namespace Scrinium.Search.Indexing;

/// <summary>
/// A project: a folder with <see cref="FileName"/> in it. What the program writes there about the project, its file and its reports, stays out of
/// the indexes: a model would end up citing itself.
/// </summary>
public static class ProjectFolder
{
    public const string FileName = "scrinium-proyecto.json";
    public const string ReportsName = "Informes";

    public static bool IsProject(string folder)
    {
        try { return File.Exists(Path.Combine(folder, FileName)); }
        catch (ArgumentException) { return false; }
    }

    /// <summary>The project file, or the copy of it a sync client leaves after a conflict («scrinium-proyecto (conflict …).json»).</summary>
    public static bool IsProjectFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.StartsWith("scrinium-proyecto", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The reports of a project, or anything in them.</summary>
    public static bool IsInReports(string path)
    {
        for (var folder = path.TrimEnd('\\', '/'); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            if (string.Equals(Path.GetFileName(folder), ReportsName, StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(folder) is { } parent && IsProject(parent)) return true;
        return false;
    }
}
