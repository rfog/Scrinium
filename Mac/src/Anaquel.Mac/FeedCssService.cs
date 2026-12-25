namespace Anaquel.Mac;

/// <summary>Feed style sheets: the logic is <see cref="FeedCss"/> in the core; this only supplies the built-in files shipped with the app.</summary>
internal static class FeedCssService
{
    public const string None = FeedCss.None;

    static FeedCss For(string dataDirectory, string? sharedFolder) => new(dataDirectory, () => sharedFolder, BuiltIns);

    static IEnumerable<BuiltInCss> BuiltIns() =>
        new[] { "default.css", "reader.css" }.Select(name =>
            new BuiltInCss(name, () => File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Assets", "FeedCss", name))));

    public static string CustomFolder(string dataDirectory, string? sharedFolder) => For(dataDirectory, sharedFolder).CustomFolder;

    public static IReadOnlyList<string> List(string dataDirectory, string? sharedFolder) =>
        new[] { None }.Concat(For(dataDirectory, sharedFolder).Files()).ToArray();

    public static string Load(string? name, string dataDirectory, string? sharedFolder) => For(dataDirectory, sharedFolder).Load(name);

    public static string CreateFolder(string dataDirectory, string? sharedFolder) => For(dataDirectory, sharedFolder).CreateCustomFolder();

    public static void EnsureCustomFolder(string folder) => FeedCss.EnsureCustomFolder(folder);

    public static string? ValidateName(string? name) => new FeedCss("", () => null, BuiltIns).ValidateName(name);

    public static bool IsSafeSelection(string? name) => FeedCss.IsSafeSelection(name);
}
