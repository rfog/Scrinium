using Avalonia.Threading;
using Scrinium.Ocr;

namespace Scrinium.Ocr.App;

/// <summary>What is done with a document is kept without asking, and it is there when the document is opened again.</summary>
internal sealed partial class MainWindow
{
    const int DaysKept = 365;

    static string WorkFolder => Path.Combine(AppInfo.DataFolder, "work");

    /// <summary>Something was read or chosen since the work was kept.</summary>
    bool _unsaved;

    /// <summary>Where that of this document is kept.</summary>
    string _keptAt;
    bool _saidItFails;

    /// <summary>It is being kept, which waits for the step in course.</summary>
    Task<bool> _keeping;

    void InitializeKept()
    {
        StartOverButton.Click += async (_, _) => await StartOverAsync();
        // Now and then, so that a crash or a power cut loses little
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        timer.Tick += async (_, _) => { if (_unsaved && _keeping == null && !_closing) await TryKeepAsync(); };
        timer.Start();
        _ = Task.Run(RemoveOldWork);
    }

    /// <summary>Null when it cannot be known, and then nothing is kept.</summary>
    static string WorkPath(IReadOnlyList<string> files)
    {
        try { return Path.Combine(WorkFolder, SavedWork.KeyOf(files) + ".trabajo"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { OcrLog.Warn("El trabajo de este documento no se guardará", ex); return null; }
    }

    /// <summary>Puts back what was done with the document that has just been opened.</summary>
    /// <param name="again">Opens it anew, for when it is left halfway.</param>
    static async Task<(OcrProcess Process, SavedWork Work)> RecoverAsync(OcrProcess opened, string path, Func<Task<OcrProcess>> again, CancellationToken ct)
    {
        if (path == null) return (opened, null);
        try
        {
            var work = await Task.Run(() => SavedWork.Load(path), ct);
            if (work == null || !await Task.Run(() => opened.RestoreAsync(work, ct), ct)) return (opened, null);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow); // it is of use: it is not to be removed for being old
            return (opened, work);
        }
        catch (OperationCanceledException) { await CloseWhenIdleAsync(opened, null); throw; }
        catch (Exception ex)
        {
            OcrLog.Warn("No se pudo recuperar el trabajo guardado de este documento; se empieza de nuevo", ex);
            await CloseWhenIdleAsync(opened, null);
            return (await Task.Run(again, ct), null);
        }
    }

    /// <summary>Before leaving the document.</summary>
    /// <param name="leave">The button to go on although it cannot be kept; null = without asking.</param>
    /// <returns>False = stay in it.</returns>
    async Task<bool> KeepAsync(string leave)
    {
        if (_process == null) return true;
        StopView();
        if (_keeping is { } keeping) await keeping;
        if (!_unsaved) return true;
        if (await TryKeepAsync() || leave == null) return true;
        if (await MessageWindow.AskAsync(this, "No se ha podido guardar tu trabajo con este documento, así que se perderá. El motivo está en el registro.", leave, "Seguir con este") == 0) return true;
        RefreshView();
        return false;
    }

    async Task<bool> TryKeepAsync()
    {
        if (_process is not { } process || _keptAt is not { } path) return false;
        try { return await (_keeping = KeepNowAsync(process, path)); }
        finally { _keeping = null; }
    }

    async Task<bool> KeepNowAsync(OcrProcess process, string path)
    {
        _unsaved = false; // what changes from here on is for the next time
        try
        {
            var page = _current;
            await Task.Run(() => process.SaveWorkAsync(path, page, CancellationToken.None));
            _saidItFails = false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            if (!ReferenceEquals(process, _process)) return true;
            _unsaved = true;
            if (!_saidItFails) OcrLog.Warn("No se pudo guardar el trabajo de este documento", ex);
            _saidItFails = true;
            return false;
        }
    }

    async Task StartOverAsync()
    {
        if (_process == null || _work != null) return;
        if (await MessageWindow.AskAsync(this, "Se olvidará todo lo hecho con este documento: lo leído, los giros, los ajustes, las páginas unidas o partidas y el índice. El original y los PDF que hayas guardado no se tocan.", "Empezar de cero", "Seguir como está") != 0) return;
        _unsaved = false;
        try { if (_keptAt != null) File.Delete(_keptAt); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await MessageWindow.AskAsync(this, "No se pudo borrar lo guardado: " + ex.Message); return; }
        await OpenAsync(_archivePath != null ? new[] { _archivePath } : _files);
    }

    static void RemoveOldWork()
    {
        try
        {
            if (!Directory.Exists(WorkFolder)) return;
            foreach (var file in Directory.GetFiles(WorkFolder).Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-DaysKept))) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { OcrLog.Warn("No se pudo borrar el trabajo antiguo", ex); }
    }
}
