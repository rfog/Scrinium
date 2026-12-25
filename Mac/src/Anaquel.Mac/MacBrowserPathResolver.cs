namespace Anaquel.Mac;

internal static class MacBrowserPathResolver
{
    internal static IReadOnlyList<string> GetCandidates(string systemApplications, string userApplications)
    {
        var locations = new[] { systemApplications, userApplications };
        var browsers = new[]
        {
            (Bundle: "Google Chrome.app", Executable: "Google Chrome"),
            (Bundle: "Chromium.app", Executable: "Chromium"),
            (Bundle: "Microsoft Edge.app", Executable: "Microsoft Edge"),
            (Bundle: "Brave Browser.app", Executable: "Brave Browser"),
        };
        return locations.SelectMany(location => browsers.Select(browser =>
            Path.Combine(location, browser.Bundle, "Contents", "MacOS", browser.Executable))).ToArray();
    }

    internal static string? FindInstalled(string systemApplications, string userApplications, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        return GetCandidates(systemApplications, userApplications).FirstOrDefault(exists);
    }
}
