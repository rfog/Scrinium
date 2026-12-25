using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Anaquel.Mac;

/// <summary>What the audio note window leaves: the recorded WAV and its length, or null when it was discarded or nothing could be recorded.</summary>
internal sealed record AudioNoteRecording(string Path, TimeSpan Length);

/// <summary>
/// «Nota de audio» (port of Anaquel 1.9.6): a small always-on-top window that records the microphone while it is open, with a blinking dot, the time and
/// a level meter. Closing it (or «Terminar y guardar») keeps the recording; «Descartar» throws it away. The recording itself is done by the
/// AnaquelMacAudioRecorder helper (AVFoundation), as a 16 kHz mono 16-bit WAV, the format Whisper reads.
/// </summary>
internal sealed class AudioNoteWindow : Window
{
    private readonly string _temporaryPath;
    private readonly TextBlock _dot = new() { Text = "●", Foreground = Avalonia.Media.Brushes.IndianRed, FontSize = 22, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _time = new() { Text = "00:00", FontSize = 22, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressBar _level = new() { Minimum = 0, Maximum = 1, Height = 8, Width = 260 };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Text = "Preparando el micrófono…" };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Stopwatch _elapsed = new();
    private Process? _recorder;
    private readonly Button _pause = new() { Content = "Pausar", IsEnabled = false };
    private bool _paused;
    private bool _heard;
    private bool _finished;
    private bool _discard;
    private bool _failed;

    public AudioNoteWindow(string temporaryPath)
    {
        _temporaryPath = temporaryPath;
        Title = "Nota de audio";
        Width = 340;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var save = new Button { Content = "Terminar y guardar" };
        var discard = new Button { Content = "Descartar" };
        save.Click += (_, _) => Close();
        _pause.Click += async (_, _) => await TogglePauseAsync();
        discard.Click += (_, _) => { _discard = true; Close(); };
        KeyDown += (_, e) => { if (e.Key is Key.Escape || e.Key is Key.Enter && !_pause.IsFocused) { e.Handled = true; Close(); } };

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        header.Children.Add(_dot);
        header.Children.Add(_time);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(discard);
        buttons.Children.Add(_pause);
        buttons.Children.Add(save);
        var panel = new StackPanel { Spacing = 10, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(header);
        panel.Children.Add(_level);
        panel.Children.Add(_status);
        panel.Children.Add(buttons);
        Content = panel;

        _clock.Tick += (_, _) =>
        {
            _time.Text = _elapsed.Elapsed.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
            _dot.Opacity = _paused || _dot.Opacity > 0.5 ? 0.2 : 1; // blinking: still recording
            if (!_paused && !_heard && _elapsed.Elapsed > TimeSpan.FromSeconds(3))
                _status.Text = "No llega sonido. Comprueba el micrófono y que Scrinium tenga permiso en Ajustes del Sistema › Privacidad y seguridad › Micrófono.";
        };
        Opened += (_, _) => Start();
        Closing += async (_, e) =>
        {
            if (_finished) return;
            e.Cancel = true; // the recorder must finish writing the WAV first
            await StopAsync();
            _finished = true;
            Close(Result());
        };
    }

    private AudioNoteRecording? Result() =>
        _discard || _failed || !File.Exists(_temporaryPath) ? null : new AudioNoteRecording(_temporaryPath, _elapsed.Elapsed);

    private void Start()
    {
        var helper = Path.Combine(AppContext.BaseDirectory, "AnaquelMacAudioRecorder");
        if (!File.Exists(helper)) { Fail("No se encuentra el auxiliar de grabación."); return; }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_temporaryPath)!);
            var start = new ProcessStartInfo(helper)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add(_temporaryPath);
            _recorder = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar la grabación.");
            _ = Task.Run(ReadOutputAsync);
        }
        catch (Exception ex) { Fail("No se pudo iniciar la grabación: " + ex.Message); }
    }

    private async Task ReadOutputAsync()
    {
        var recorder = _recorder!;
        while (await recorder.StandardOutput.ReadLineAsync() is { } line)
        {
            if (line == "ready")
                Dispatcher.UIThread.Post(() => { _elapsed.Start(); _clock.Start(); _pause.IsEnabled = true; _status.Text = "Grabando. Cierra la ventana o pulsa «Terminar y guardar» para guardarla en el Inbox."; });
            else if (line.StartsWith("level ", StringComparison.Ordinal) &&
                     double.TryParse(line[6..], NumberStyles.Float, CultureInfo.InvariantCulture, out var level))
                Dispatcher.UIThread.Post(() =>
                {
                    if (_paused) { _level.Value = 0; return; }
                    // A logarithmic scale: speech sits between 0.01 and 0.3 of full scale
                    _level.Value = Math.Clamp(1 + Math.Log10(Math.Max(level, 1e-4)) / 3, 0, 1);
                    if (level > 0.01 && !_heard) { _heard = true; _status.Text = "Grabando. Cierra la ventana o pulsa «Terminar y guardar» para guardarla en el Inbox."; }
                });
            else if (line.StartsWith("error ", StringComparison.Ordinal))
                Dispatcher.UIThread.Post(() => Fail(line == "error denied"
                    ? "Scrinium no tiene permiso para usar el micrófono. Actívalo en Ajustes del Sistema › Privacidad y seguridad › Micrófono."
                    : "No se pudo grabar: " + line[6..]));
        }
    }

    private void Fail(string message)
    {
        _failed = true;
        _pause.IsEnabled = false;
        _clock.Stop();
        _elapsed.Stop();
        _dot.Opacity = 0.2;
        _status.Text = message;
        MacAppLog.Warn("Nota de audio: " + message);
    }

    /// <summary>The helper keeps the file open while paused and goes on in it; the time does not count the pauses.</summary>
    private async Task TogglePauseAsync()
    {
        if (_failed || _recorder is not { HasExited: false } recorder) return;
        _pause.IsEnabled = false; // one command at a time
        try
        {
            await recorder.StandardInput.WriteLineAsync(_paused ? "resume" : "pause");
            await recorder.StandardInput.FlushAsync();
            _paused = !_paused;
            if (_paused) _elapsed.Stop(); else _elapsed.Start();
            _pause.Content = _paused ? "Reanudar" : "Pausar";
            _status.Text = _paused ? "En pausa." : "Grabando. Cierra la ventana o pulsa «Terminar y guardar» para guardarla en el Inbox.";
        }
        catch (IOException ex) { MacAppLog.Warn("Nota de audio: no se pudo pausar: " + ex.Message); }
        finally { _pause.IsEnabled = !_failed; }
    }

    private async Task StopAsync()
    {
        _pause.IsEnabled = false;
        _clock.Stop();
        _elapsed.Stop();
        if (_recorder is not { HasExited: false } recorder) return;
        try
        {
            await recorder.StandardInput.WriteLineAsync(_discard ? "discard" : "stop");
            await recorder.StandardInput.FlushAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await recorder.WaitForExitAsync(timeout.Token);
        }
        catch (Exception ex)
        {
            MacAppLog.Warn("Nota de audio: la grabación no terminó bien: " + ex.Message);
            try { recorder.Kill(); } catch (InvalidOperationException) { }
        }
    }
}
