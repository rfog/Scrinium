using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Scrinium.Audio;

/// <summary>
/// The external pieces the audio pipeline needs (ffmpeg, DeepFilterNet and the Whisper model) on Windows, macOS and Linux. The tools folder
/// given in the settings comes first, then the default one under the data folder, then the places the system keeps them (Homebrew and
/// MacPorts on macOS; none on Windows) and finally PATH.
/// </summary>
public sealed class AudioTools
{
    public string ToolsFolder { get; }
    public string Ffmpeg { get; }
    public string DeepFilter { get; }
    public string ModelPath { get; }

    /// <summary>yt-dlp, for the audio and subtitles of a video; null when it is not installed.</summary>
    public string YtDlp { get; }

    AudioTools(string folder, string ffmpeg, string deepFilter, string model, string ytDlp)
    {
        ToolsFolder = folder; Ffmpeg = ffmpeg; DeepFilter = deepFilter; ModelPath = model; YtDlp = ytDlp;
    }

    public bool ModelExists => File.Exists(ModelPath);

    public static string DefaultToolsFolder(string dataDir) => Path.Combine(dataDir, "tools");

    /// <summary>False makes <see cref="Locate"/> ignore the places the system keeps the tools (Homebrew on macOS): the tests turn it off so what they expect does not depend on what the computer has installed.</summary>
    public static bool UseSystemFolders { get; set; } = true;

    // Windows has none: the tools live in the profile's tools folder (Install-AudioTools.ps1 puts them there, copying DeskPanel's if it has them), never in another app's folder,
    // which a service account would not see anyway. macOS also looks where Homebrew (Apple silicon, then Intel) and MacPorts install them: an app opened from
    // the Finder does not get the PATH of the terminal, so a tool that runs there may still be missing from PATH here.
    static IEnumerable<string> SystemFolders()
    {
        if (OperatingSystem.IsMacOS())
        {
            yield return "/opt/homebrew/bin";
            yield return "/usr/local/bin";
            yield return "/opt/local/bin";
        }
    }

    public static AudioTools Locate(string dataDir, string toolsFolder, string whisperModelFile)
    {
        var folders = new List<string>();
        if (!string.IsNullOrWhiteSpace(toolsFolder)) folders.Add(Path.GetFullPath(toolsFolder));
        folders.Add(DefaultToolsFolder(dataDir));
        if (UseSystemFolders) folders.AddRange(SystemFolders());
        folders = folders.Distinct(StringComparer.Ordinal).ToList();

        var suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        string Find(params string[] names)
        {
            var files = names.Select(name => name + suffix).ToList();
            return folders.SelectMany(folder => files.Select(file => Path.Combine(folder, file))).FirstOrDefault(File.Exists)
                   ?? files.Select(FindOnPath).FirstOrDefault(path => path != null);
        }

        var modelName = string.IsNullOrWhiteSpace(whisperModelFile) ? "ggml-large-v3-turbo.bin" : whisperModelFile.Trim();
        var model = Path.IsPathRooted(modelName)
            ? modelName
            : folders.SelectMany(folder => new[] { Path.Combine(folder, "models", modelName), Path.Combine(folder, modelName) })
                  .FirstOrDefault(File.Exists) ?? Path.Combine(folders[0], "models", modelName);
        return new AudioTools(folders[0], Find("ffmpeg"), Find("deep-filter", "deep_filter"), model, Find("yt-dlp", "yt-dlp_x86", "yt-dlp_macos", "yt-dlp_linux"));
    }

    static string FindOnPath(string fileName) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
        .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        .Select(d => { try { return Path.Combine(d.Trim('"'), fileName); } catch (ArgumentException) { return null; } })
        .FirstOrDefault(p => p != null && File.Exists(p));
}

/// <summary>Runs a child process, streaming its output line by line; cancelling kills the whole process tree.</summary>
public static class ProcessRunner
{
    public static async Task<int> RunAsync(string exe, IEnumerable<string> arguments, Action<string> onLine, CancellationToken ct)
    {
        var info = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);

        using (var process = new Process { StartInfo = info, EnableRaisingEvents = true })
        {
            var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            process.OutputDataReceived += (_, e) => Emit(e.Data);
            process.ErrorDataReceived += (_, e) => Emit(e.Data);
            process.Exited += (_, __) => exited.TrySetResult(0);
            if (!process.Start()) throw new InvalidOperationException("No se pudo iniciar " + Path.GetFileName(exe) + ".");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using (ct.Register(() => KillTree(process)))
            {
                await exited.Task.ConfigureAwait(false);
                process.WaitForExit(); // flushes the asynchronous output readers
            }
            ct.ThrowIfCancellationRequested();
            return process.ExitCode;
        }

        void Emit(string line)
        {
            if (!string.IsNullOrWhiteSpace(line)) onLine?.Invoke(line);
        }
    }

    static void KillTree(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    /// <summary>Duration in seconds as reported by ffmpeg (it prints it while failing to open a missing output).</summary>
    public static async Task<double> ProbeDurationAsync(string ffmpeg, string input, CancellationToken ct)
    {
        double seconds = 0;
        await RunAsync(ffmpeg, new[] { "-hide_banner", "-i", input }, line =>
        {
            var match = Regex.Match(line, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
            if (match.Success)
                seconds = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * 3600 + int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) * 60
                          + double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        }, ct).ConfigureAwait(false);
        return seconds;
    }
}
