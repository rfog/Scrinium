using System.Text;

namespace Scrinium.Feeds;

/// <summary>
/// The small files the computers share. A sync client (Synology Drive, seen on 20/12/2026) holds them for a moment while it uploads or downloads them, and
/// replacing one just then fails: it is tried again for a couple of seconds, which is what a person closing the app can wait.
/// It lives here because this is the lowest of the libraries that have such a file.
/// </summary>
public static class SyncedFile
{
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    /// <summary>Runs the action again while another program holds the file. The last failure is the caller's.</summary>
    public static T WhenFree<T>(Func<T> action)
    {
        var until = DateTime.UtcNow + Patience;
        for (var delay = 25; ; delay = Math.Min(delay * 2, 300))
        {
            try { return action(); }
            catch (Exception ex) when ((ex is IOException and not FileNotFoundException and not DirectoryNotFoundException || ex is UnauthorizedAccessException) && DateTime.UtcNow < until)
            {
                Thread.Sleep(delay);
            }
        }
    }

    /// <summary>The text, or null when there is no such file. Throws when it is there and cannot be read: that is not an empty file.</summary>
    public static string ReadAllText(string path)
    {
        try { return WhenFree(() => File.Exists(path) ? File.ReadAllText(path) : null); }
        catch (FileNotFoundException) { return null; } // gone between one thing and the other
    }

    /// <summary>In one step, so nobody sees it half written; what is left over when it cannot be done is cleaned up.</summary>
    public static void WriteAllText(string path, string text)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path));
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, "~" + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp"); // unique: two computers must not fight over one
        try
        {
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            WhenFree(() => { File.Move(temp, path, true); return true; });
        }
        finally
        {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }
    }
}
