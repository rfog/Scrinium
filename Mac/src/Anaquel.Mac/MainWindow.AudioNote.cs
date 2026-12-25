using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Net;
using System.Net.Http;
using System.Diagnostics;
using System.Collections;
using System.Collections.ObjectModel;
using System.Security;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Scrinium.Ai;
using Scrinium.Search;
using Scrinium.Feeds;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Scrinium.Search.Searching;
using Scrinium.Audio;

namespace Anaquel.Mac;

internal sealed partial class MainWindow
{
    private AudioNoteWindow? _audioNoteWindow;

    /// <summary>
    /// «Nota de audio» (port of Anaquel 1.9.6 and 1.11.0): records while its small window is open; the WAV goes to the Inbox as
    /// «NotaAudio - fecha.wav» and, when it is switched on in the audio settings, Whisper writes «NotaAudio - fecha.md» next to it (with an AI summary
    /// before the text if that is on too), related to the audio as its «transcripción».
    /// </summary>
    private async Task RecordAudioNoteAsync()
    {
        if (_audioNoteWindow is not null) { _audioNoteWindow.Activate(); return; }
        var temporary = Path.Combine(_dataDirectory, "Temp", "nota-" + Guid.NewGuid().ToString("N") + ".wav");
        _audioNoteWindow = new AudioNoteWindow(temporary);
        AudioNoteRecording? recording;
        try { recording = await _audioNoteWindow.ShowDialog<AudioNoteRecording?>(this); }
        finally { _audioNoteWindow = null; }
        if (recording is null)
        {
            TryDeleteFile(temporary);
            _status.Text = "Nota de audio descartada.";
            return;
        }
        if (recording.Length < TimeSpan.FromSeconds(1))
        {
            TryDeleteFile(temporary);
            _status.Text = "La nota de audio duraba menos de un segundo y no se guardó.";
            return;
        }

        var stamp = DateTime.Now;
        var name = "NotaAudio - " + stamp.ToString("yyyy-MM-dd HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture);
        string audio;
        try
        {
            Directory.CreateDirectory(_inboxDirectory);
            audio = GetAvailableInboxPath(name + ".wav", isDirectory: false);
            File.Move(temporary, audio);
        }
        catch (Exception ex)
        {
            _status.Text = "No se pudo guardar la nota de audio: " + ex.Message;
            return;
        }
        MirrorGeneratedFile(audio);
        RefreshTree();
        if (_currentFolderPath is { } current && IsWithinRoot(current, _inboxDirectory)) ShowCurrentFolder();
        _status.Text = $"Nota de audio guardada en el Inbox: {Path.GetFileName(audio)} ({recording.Length:mm\\:ss}).";
        if (_config.Audio.TranscribeNotes) await TranscribeAudioNoteAsync(audio, stamp, recording.Length);
    }

    /// <summary>Audios being transcribed now: a note that transcribes itself and a rule that also sees it arrive must not do it twice.</summary>
    private readonly HashSet<string> _transcribing = new(StringComparer.Ordinal);

    private async Task TranscribeAudioNoteAsync(string audio, DateTime stamp, TimeSpan length)
    {
        var settings = _config.Audio;
        var tools = AudioTools.Locate(_dataDirectory, settings.ToolsFolder, settings.WhisperModelFile);
        if (!tools.ModelExists)
        {
            _status.Text = $"Nota de audio guardada; no se transcribió porque falta el modelo de Whisper ({Path.GetFileName(tools.ModelPath)}). Descárgalo en Configurar audio…";
            return;
        }
        if (!_transcribing.Add(audio)) return;
        try
        {
            var date = stamp.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            var note = await WriteTranscriptionAsync(audio, audio, length.TotalSeconds, Path.GetDirectoryName(audio)!, "Nota de audio — " + date,
                "nota de audio", settings.SummarizeNotes, stamp);
            if (note is null) { _status.Text = "Nota de audio guardada; Whisper no reconoció texto."; return; }
            _arrivals?.MarkHandled(new[] { note });
            MirrorGeneratedFile(note);
            Relate(note, audio, "transcripción");
            if (_currentFolderPath is { } current && IsWithinRoot(current, _inboxDirectory)) ShowCurrentFolder();
            _status.Text = $"Nota de audio transcrita: {Path.GetFileName(note)}.";
        }
        catch (Exception ex) { _status.Text = "Nota de audio guardada, pero no se pudo transcribir: " + ex.Message; }
        finally { _transcribing.Remove(audio); }
    }

    /// <summary>
    /// Whisper's text of <paramref name="audio"/> as «nombre.md» in <paramref name="folder"/>, with the AI's summary before it when
    /// <paramref name="summarize"/> (if the model fails, the text goes alone). <paramref name="wav16"/> is the audio as Whisper reads it: the note itself
    /// or a converted copy. Returns the new file, or null when nothing was said. Shared by the audio note and the «Transcribir» rule (Anaquel 1.24.6);
    /// the caller relates, caches and indexes it.
    /// </summary>
    private async Task<string?> WriteTranscriptionAsync(string audio, string wav16, double seconds, string folder, string heading, string origin,
        bool summarize, DateTime? stamp = null)
    {
        var settings = _config.Audio;
        var tools = AudioTools.Locate(_dataDirectory, settings.ToolsFolder, settings.WhisperModelFile);
        if (!tools.ModelExists) throw new InvalidOperationException("falta el modelo de Whisper (Configurar audio…)");
        var name = Path.GetFileName(audio);
        _status.Text = $"Transcribiendo «{name}»…";
        var transcript = await WhisperTranscriber.TranscribeAsync(tools.ModelPath, wav16, settings.Language, seconds,
            progress => Dispatcher.UIThread.Post(() => _status.Text = $"Transcribiendo «{name}»… {progress * 100:0} %"),
            line => MacAppLog.Info($"Transcripción de «{name}»: " + line), CancellationToken.None, settings.UseWhisperGpu);
        if (string.IsNullOrWhiteSpace(transcript)) return null;

        string? summary = null;
        if (summarize)
        {
            try
            {
                _status.Text = $"Resumiendo «{name}»…";
                var ai = await CreateAiClientAsync("summary");
                summary = await SummaryService.SummarizeAsync(ai.Client, ai.Model, ai.Temperature, transcript, settings.Language, settings.SummaryPrompt,
                    line => MacAppLog.Info($"Transcripción de «{name}»: " + line), CancellationToken.None);
            }
            catch (Exception ex) { MacAppLog.Warn($"Transcripción de «{name}»: no se pudo resumir: " + ex.Message); }
        }

        var markdown = TranscriptionDocument.Build(name, origin, stamp ?? File.GetCreationTime(audio), seconds, Path.GetFileName(tools.ModelPath), heading, transcript, summary);

        Directory.CreateDirectory(folder);
        var stem = FileNames.Sanitize(Path.GetFileNameWithoutExtension(audio));
        var note = Path.Combine(folder, stem + ".md");
        for (var copy = 2; File.Exists(note); copy++) note = Path.Combine(folder, $"{stem} ({copy}).md");
        var staging = Path.Combine(folder, "~" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllTextAsync(staging, markdown, new System.Text.UTF8Encoding(false));
            File.Move(staging, note);
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
        MacAppLog.Info($"Transcrito «{name}» → {note}" + (summary is not null ? " (con resumen)" : ""));
        return note;
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
