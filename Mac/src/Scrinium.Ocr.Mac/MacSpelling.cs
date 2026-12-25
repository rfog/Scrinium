using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Anaquel.Mac;

/// <summary>
/// The dictionaries of macOS, through a helper that keeps running while there is work. If it cannot be compiled or it stops answering there is no dictionary,
/// and only the words with an odd shape are found.
/// </summary>
internal sealed class MacSpelling(Func<string> helper) : ISpelling, IDisposable
{
    private sealed record Request(string language, IReadOnlyCollection<string>? words, string? suggest);
    private sealed record Answer(bool known, List<string> words);

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);
    private readonly object _one = new();
    private Process? _process;
    private bool _useless;

    public IReadOnlyCollection<string> Unknown(string language, IReadOnlyCollection<string> words) => Ask(new(language, words, null)) is { known: true } answer ? answer.words : null!;

    public IReadOnlyList<string> Suggest(string language, string word) => Ask(new(language, null, word)) is { known: true } answer ? answer.words : new List<string>();

    private Answer? Ask(Request request)
    {
        lock (_one)
        {
            if (_useless) return null;
            // It may have been closed since the last time: once more with a new one
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if (_process is null or { HasExited: true })
                    {
                        Stop();
                        var start = new ProcessStartInfo(helper())
                        {
                            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true,
                            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false),
                        };
                        _process = Process.Start(start) ?? throw new InvalidOperationException("no se pudo iniciar");
                    }
                    _process.StandardInput.WriteLine(JsonSerializer.Serialize(request));
                    _process.StandardInput.Flush();
                    var line = _process.StandardOutput.ReadLineAsync();
                    if (!line.Wait(Patience)) throw new TimeoutException("no contesta");
                    if (line.Result is { } text) return JsonSerializer.Deserialize<Answer>(text);
                    Stop();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Stop();
                    if (attempt == 0 && ex is IOException) continue;
                    OcrLog.Warn("No se puede usar el diccionario de macOS: " + ex.GetBaseException().Message);
                    break;
                }
            }
            _useless = true;
            return null;
        }
    }

    private void Stop()
    {
        try { if (_process is { HasExited: false }) _process.Kill(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        _process?.Dispose();
        _process = null;
    }

    public void Dispose() { lock (_one) Stop(); }
}
