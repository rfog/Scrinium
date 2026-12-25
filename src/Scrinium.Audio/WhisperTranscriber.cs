using System.Text;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace Scrinium.Audio;

public static class WhisperTranscriber
{
    // A pause longer than this starts a new paragraph
    static readonly TimeSpan ParagraphGap = TimeSpan.FromSeconds(2);

    /// <param name="wavPath">16 kHz mono 16-bit PCM WAV: the only input whisper.cpp accepts.</param>
    public static async Task<string> TranscribeAsync(
        string modelPath, string wavPath, string language, double durationSeconds,
        Action<double> onProgress, Action<string> log, CancellationToken ct, bool useGpu = true)
    {
        return await WithCpuFallbackAsync(useGpu,
            accelerated => TranscribeOnceAsync(modelPath, wavPath, language, durationSeconds, onProgress, log, ct, accelerated),
            () => onProgress(0), log, ct).ConfigureAwait(false);
    }

    private static async Task<string> TranscribeOnceAsync(
        string modelPath, string wavPath, string language, double durationSeconds,
        Action<double> onProgress, Action<string> log, CancellationToken ct, bool useGpu)
    {
        using (var factory = WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions { UseGpu = useGpu }))
        {
            // The native runtime can select Metal, CUDA, Vulkan or CPU; saying which one won explains a slow run.
            log("Motor de Whisper: " + (RuntimeOptions.LoadedLibrary?.ToString() ?? "desconocido"));

            await using (var processor = factory.CreateBuilder()
                .WithLanguage(language)
                .WithThreads(Math.Max(1, Environment.ProcessorCount / 2))
                .Build())
            {
                var builder = new StringBuilder();
                var paragraph = new List<string>();
                TimeSpan? previousEnd = null;
                string last = null, beforeLast = null;

                using (var stream = File.OpenRead(wavPath))
                {
                    await foreach (var segment in processor.ProcessAsync(stream, ct))
                    {
                        if (durationSeconds > 0) onProgress(Math.Min(1.0, segment.End.TotalSeconds / durationSeconds));

                        var text = segment.Text.Trim();
                        // Silence and music make whisper emit tags like [BLANK_AUDIO] or loop the same line; neither is speech
                        if (!IsUsable(text) || (text == last && text == beforeLast)) continue;

                        beforeLast = last;
                        last = text;

                        if (previousEnd != null && segment.Start - previousEnd.Value > ParagraphGap && paragraph.Count > 0)
                        {
                            builder.AppendLine(string.Join(" ", paragraph)).AppendLine();
                            paragraph.Clear();
                        }
                        paragraph.Add(text);
                        previousEnd = segment.End;
                    }
                }

                if (paragraph.Count > 0) builder.AppendLine(string.Join(" ", paragraph));
                return builder.ToString().Trim();
            }
        }
    }

    private static async Task<T> WithCpuFallbackAsync<T>(
        bool useGpu, Func<bool, Task<T>> transcribe, Action resetProgress, Action<string> log, CancellationToken ct)
    {
        if (!useGpu) return await transcribe(false).ConfigureAwait(false);
        try { return await transcribe(true).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (Exception acceleratedError)
        {
            ct.ThrowIfCancellationRequested();
            resetProgress();
            log("Falló la transcripción acelerada; reintentando en CPU: " + acceleratedError.Message);
            try { return await transcribe(false).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (Exception cpuError)
            {
                throw new InvalidOperationException("La transcripción falló con aceleración y también en CPU.",
                    new AggregateException(acceleratedError, cpuError));
            }
        }
    }

    static bool IsUsable(string text) =>
        text.Length > 0
        && !(text.StartsWith("[") && text.EndsWith("]"))
        && !(text.StartsWith("(") && text.EndsWith(")"));
}
