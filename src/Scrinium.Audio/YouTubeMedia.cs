using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scrinium.Audio;

/// <summary>What yt-dlp says about a video: its language and the subtitles its author uploaded (not YouTube's automatic ones).</summary>
public sealed record VideoInfo(string Title, string Language, double DurationSeconds, IReadOnlyList<string> ManualSubtitles,
    string Channel = "", string Thumbnail = "", string Description = "", DateTimeOffset? Published = null);

/// <summary>
/// The text of a YouTube video, through yt-dlp: the subtitles its author uploaded in the language of the video when there are some, or else its audio, for Whisper. Automatic captions are
/// left alone on purpose: they come without punctuation, and YouTube also offers them machine-translated into every language, which would pass for the video's own words.
/// </summary>
public static class YouTubeMedia
{
    static readonly Regex IdPattern = new(@"^[A-Za-z0-9_-]{11}$", RegexOptions.CultureInvariant);

    /// <summary>The id of the video a link points to (watch, youtu.be, shorts, embed, live), or null. Only the id goes to yt-dlp, never the link as written.</summary>
    public static string VideoId(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return null;
        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host.Substring(4);
        if (host.StartsWith("m.", StringComparison.Ordinal)) host = host.Substring(2);
        string id = null;
        if (host == "youtu.be") id = uri.AbsolutePath.Trim('/');
        else if (host is "youtube.com" or "youtube-nocookie.com" or "music.youtube.com")
        {
            var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 1 && parts[0] == "watch") id = QueryValue(uri.Query, "v");
            else if (parts.Length >= 2 && parts[0] is "shorts" or "embed" or "live" or "v") id = parts[1];
        }
        return id != null && IdPattern.IsMatch(id) ? id : null;
    }

    static string QueryValue(string query, string name)
    {
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = pair.IndexOf('=');
            if (at > 0 && pair.Substring(0, at) == name) return Uri.UnescapeDataString(pair.Substring(at + 1));
        }
        return null;
    }

    public static string WatchUrl(string id) => "https://www.youtube.com/watch?v=" + id;

    /// <summary>Two letters Whisper understands («en», «es»), from what YouTube says («en-US», «es-419»); null when it says nothing.</summary>
    public static string WhisperLanguage(string language)
    {
        if (string.IsNullOrWhiteSpace(language)) return null;
        var main = language.Trim().Split('-', '_')[0].ToLowerInvariant();
        return main.Length is 2 or 3 && main.All(char.IsAsciiLetterLower) ? main : null;
    }

    /// <summary>The track of the author's subtitles in the language of the video, or null. Without a known language, only when there is a single track.</summary>
    public static string ChooseSubtitles(VideoInfo info)
    {
        var tracks = info.ManualSubtitles.Where(t => !t.StartsWith("live_chat", StringComparison.OrdinalIgnoreCase)).ToList();
        var language = WhisperLanguage(info.Language);
        if (language == null) return tracks.Count == 1 ? tracks[0] : null;
        return tracks.FirstOrDefault(t => string.Equals(t, info.Language, StringComparison.OrdinalIgnoreCase))
               ?? tracks.FirstOrDefault(t => string.Equals(t, language, StringComparison.OrdinalIgnoreCase))
               ?? tracks.FirstOrDefault(t => t.StartsWith(language + "-", StringComparison.OrdinalIgnoreCase));
    }

    public static VideoInfo ParseInfo(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var duration = root.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0;
        var subtitles = new List<string>();
        if (root.TryGetProperty("subtitles", out var subs) && subs.ValueKind == JsonValueKind.Object)
            foreach (var track in subs.EnumerateObject())
                if (track.Value.ValueKind == JsonValueKind.Array && track.Value.GetArrayLength() > 0) subtitles.Add(track.Name);
        DateTimeOffset? published = null;
        if (root.TryGetProperty("timestamp", out var t) && t.ValueKind == JsonValueKind.Number) published = DateTimeOffset.FromUnixTimeSeconds(t.GetInt64());
        else if (Text("upload_date") is { Length: 8 } day && DateTime.TryParseExact(day, "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var date))
            published = new DateTimeOffset(date, TimeSpan.Zero);
        var thumbnail = Text("thumbnail");
        if (thumbnail != null && !thumbnail.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) thumbnail = null;
        return new VideoInfo(Text("title") ?? "", Text("language"), duration, subtitles, Text("channel") ?? Text("uploader") ?? "", thumbnail ?? "", Text("description") ?? "", published);
    }

    /// <summary>
    /// The text of subtitles in YouTube's json3 format, in paragraphs: a new one after a pause of more than two seconds, or at the end of a sentence once it is long. Cues that only say
    /// «[Music]» and the like are not speech.
    /// </summary>
    public static string SubtitlesToText(string json3)
    {
        using var doc = JsonDocument.Parse(json3);
        if (!doc.RootElement.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array) return "";
        var paragraphs = new List<string>();
        var current = new StringBuilder();
        long lastEnd = -1;
        foreach (var cue in events.EnumerateArray())
        {
            if (!cue.TryGetProperty("segs", out var segs) || segs.ValueKind != JsonValueKind.Array) continue;
            var text = new StringBuilder();
            foreach (var seg in segs.EnumerateArray())
                if (seg.TryGetProperty("utf8", out var u) && u.ValueKind == JsonValueKind.String) text.Append(u.GetString());
            var line = Regex.Replace(text.ToString(), @"\s+", " ").Trim();
            if (line.Length == 0 || Regex.IsMatch(line, @"^[\[(♪].*[\])♪]$")) continue;
            var start = cue.TryGetProperty("tStartMs", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : lastEnd;
            var length = cue.TryGetProperty("dDurationMs", out var l) && l.ValueKind == JsonValueKind.Number ? l.GetInt64() : 0;
            var pause = lastEnd >= 0 && start - lastEnd > 2000;
            var sentenceEnds = current.Length > 0 && ".?!…".Contains(current[current.Length - 1]);
            if (current.Length > 0 && (pause || (current.Length > 600 && sentenceEnds))) { paragraphs.Add(current.ToString()); current.Clear(); }
            if (current.Length > 0) current.Append(' ');
            current.Append(line);
            lastEnd = Math.Max(lastEnd, start + length);
        }
        if (current.Length > 0) paragraphs.Add(current.ToString());
        return string.Join("\n\n", paragraphs);
    }

    static readonly string[] Quiet = { "--no-warnings", "--no-playlist", "--no-progress", "--ignore-config" };

    public static async Task<VideoInfo> InfoAsync(string ytDlp, string id, Action<string> log, CancellationToken ct)
    {
        var output = new StringBuilder();
        var errors = new List<string>();
        var exit = await RunCapturingAsync(ytDlp, Quiet.Concat(new[] { "-J", "--skip-download", WatchUrl(id) }), output, errors, ct).ConfigureAwait(false);
        foreach (var line in errors) log(line);
        if (exit != 0 || output.Length == 0) throw new IOException(Problem("yt-dlp no pudo leer el vídeo", errors));
        try { return ParseInfo(output.ToString()); }
        catch (JsonException) { throw new IOException("yt-dlp no devolvió la información del vídeo."); }
    }

    /// <summary>Writes the track as json3 in <paramref name="folder"/> and returns its text.</summary>
    public static async Task<string> SubtitlesAsync(string ytDlp, string id, string track, string folder, Action<string> log, CancellationToken ct)
    {
        var exit = await ProcessRunner.RunAsync(ytDlp, Quiet.Concat(new[] { "--skip-download", "--write-subs", "--sub-langs", track, "--sub-format", "json3", "-P", folder, "-o", "sub.%(ext)s", WatchUrl(id) }),
            log, ct).ConfigureAwait(false);
        var file = Directory.EnumerateFiles(folder, "sub*.json3").FirstOrDefault();
        if (exit != 0 || file == null) throw new IOException("yt-dlp no pudo bajar los subtítulos (código " + exit + ").");
        return SubtitlesToText(await File.ReadAllTextAsync(file, ct).ConfigureAwait(false));
    }

    /// <summary>Downloads the best audio as it comes (no conversion: ffmpeg does that afterwards) and returns its path.</summary>
    public static async Task<string> AudioAsync(string ytDlp, string id, string folder, Action<string> log, CancellationToken ct)
    {
        var exit = await ProcessRunner.RunAsync(ytDlp, Quiet.Concat(new[] { "-f", "bestaudio/best", "-P", folder, "-o", "audio.%(ext)s", WatchUrl(id) }), log, ct).ConfigureAwait(false);
        var file = Directory.EnumerateFiles(folder, "audio.*").FirstOrDefault(f => !f.EndsWith(".part", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase));
        if (exit != 0 || file == null) throw new IOException("yt-dlp no pudo bajar el audio del vídeo (código " + exit + ").");
        return file;
    }

    /// <summary>
    /// The audio as a file every browser plays, Safari included: m4a straight from YouTube when it has it, or else converted to AAC by ffmpeg (YouTube's other audio is Opus in WebM, which
    /// an iPhone does not play). Returns the path of the .m4a.
    /// </summary>
    public static async Task<string> ListenableAudioAsync(string ytDlp, string ffmpeg, string id, string folder, Action<string> log, CancellationToken ct)
    {
        var exit = await ProcessRunner.RunAsync(ytDlp, Quiet.Concat(new[] { "-f", "bestaudio[ext=m4a]/bestaudio/best", "-P", folder, "-o", "audio.%(ext)s", WatchUrl(id) }), log, ct).ConfigureAwait(false);
        var file = Directory.EnumerateFiles(folder, "audio.*").FirstOrDefault(f => !f.EndsWith(".part", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase));
        if (exit != 0 || file == null) throw new IOException("yt-dlp no pudo bajar el audio del vídeo (código " + exit + ").");
        if (string.Equals(Path.GetExtension(file), ".m4a", StringComparison.OrdinalIgnoreCase)) return file;
        if (string.IsNullOrEmpty(ffmpeg)) throw new InvalidOperationException("YouTube solo da este audio en un formato que el iPhone no reproduce, y falta ffmpeg para convertirlo.");
        var converted = Path.Combine(folder, "listen.m4a");
        exit = await ProcessRunner.RunAsync(ffmpeg, new[] { "-hide_banner", "-nostats", "-loglevel", "error", "-y", "-i", file, "-vn", "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart", converted }, log, ct).ConfigureAwait(false);
        if (exit != 0 || !File.Exists(converted)) throw new InvalidOperationException("ffmpeg no pudo convertir el audio del vídeo (código " + exit + ").");
        try { File.Delete(file); } catch (IOException) { }
        return converted;
    }

    static string Problem(string what, List<string> errors)
    {
        var last = errors.LastOrDefault(e => e.StartsWith("ERROR", StringComparison.Ordinal)) ?? errors.LastOrDefault();
        if (last == null) return what + ".";
        last = Regex.Replace(last, @"^ERROR:\s*(\[[^\]]+\]\s*)?([A-Za-z0-9_-]{11}:\s*)?", "");
        return what + ": " + (last.Length > 200 ? last.Substring(0, 200) + "…" : last);
    }

    // The information comes as one line of several megabytes on standard output: kept apart from the messages, which go to the log
    static async Task<int> RunCapturingAsync(string exe, IEnumerable<string> arguments, StringBuilder output, List<string> errors, CancellationToken ct)
    {
        var info = new System.Diagnostics.ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = new System.Diagnostics.Process { StartInfo = info };
        if (!process.Start()) throw new InvalidOperationException("No se pudo iniciar yt-dlp.");
        using var kill = ct.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } });
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = Task.Run(async () =>
        {
            string line;
            while ((line = await process.StandardError.ReadLineAsync().ConfigureAwait(false)) != null)
                if (!string.IsNullOrWhiteSpace(line)) lock (errors) errors.Add(line);
        }, CancellationToken.None);
        try { output.Append(await stdout.ConfigureAwait(false)); }
        catch (OperationCanceledException) { }
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        await stderr.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return process.ExitCode;
    }
}
