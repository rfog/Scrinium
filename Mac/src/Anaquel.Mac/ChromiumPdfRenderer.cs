using System.Globalization;
using PuppeteerSharp;
using PuppeteerSharp.Media;
using Scrinium.Feeds;

namespace Anaquel.Mac;

internal sealed class ChromiumPdfRenderer : IAsyncDisposable
{
    private readonly string _tempDirectory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _disposeLock = new();
    private IBrowser? _browser;
    private Task? _disposeTask;
    private int _disposeRequested;

    public ChromiumPdfRenderer(string tempDirectory) => _tempDirectory = tempDirectory;

    public async Task RenderAsync(string html, string outputPath, PdfProfile profile, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeRequested) != 0, this);
        await _gate.WaitAsync(cancellationToken);
        var htmlPath = Path.Combine(_tempDirectory, $"render-{Guid.NewGuid():N}.html");
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeRequested) != 0, this);
            Directory.CreateDirectory(_tempDirectory);
            await File.WriteAllTextAsync(htmlPath, html, new System.Text.UTF8Encoding(false), cancellationToken);
            var browser = await GetBrowserAsync();
            await using var page = await browser.NewPageAsync();
            await page.SetJavaScriptEnabledAsync(false);
            await page.GoToAsync(new Uri(htmlPath).AbsoluteUri, new NavigationOptions
            {
                WaitUntil = new[] { WaitUntilNavigation.Load },
                Timeout = 60000,
            });
            await page.PdfAsync(outputPath, new PdfOptions
            {
                Width = Mm(profile.PageWidthMm),
                Height = Mm(profile.PageHeightMm),
                Scale = (decimal)profile.Scale,
                PrintBackground = profile.PrintBackgrounds,
                PreferCSSPageSize = true,
                MarginOptions = new MarginOptions
                {
                    Top = Mm(profile.MarginTopMm), Bottom = Mm(profile.MarginBottomMm),
                    Left = Mm(profile.MarginLeftMm), Right = Mm(profile.MarginRightMm),
                },
            });
        }
        finally
        {
            try { if (File.Exists(htmlPath)) File.Delete(htmlPath); } catch (IOException) { }
            _gate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeLock)
        {
            if (_disposeTask is not null) return new ValueTask(_disposeTask);
            Interlocked.Exchange(ref _disposeRequested, 1);
            _disposeTask = DisposeCoreAsync();
            return new ValueTask(_disposeTask);
        }
    }

    private async Task DisposeCoreAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_browser is null) return;
            var browser = _browser;
            try { await browser.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (Exception exception)
            {
                MacAppLog.Error("No se pudo cerrar Chromium ordenadamente: " + exception);
                try { browser.Process?.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
            try { await browser.DisposeAsync().ConfigureAwait(false); }
            catch (Exception exception) { MacAppLog.Error("No se pudo liberar Chromium al cerrar Scrinium: " + exception); }
            _browser = null;
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private async Task<IBrowser> GetBrowserAsync()
    {
        if (_browser is { IsClosed: false }) return _browser;
        var userApplications = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications");
        var executablePath = MacBrowserPathResolver.FindInstalled("/Applications", userApplications);
        if (executablePath is null)
            throw new FileNotFoundException("No se encontró Google Chrome, Chromium, Microsoft Edge ni Brave Browser en Aplicaciones.");
        _browser = await Puppeteer.LaunchAsync(new LaunchOptions
        {
            ExecutablePath = executablePath,
            Headless = true,
            Timeout = 30_000,
            Args = new[] { "--disable-gpu", "--no-first-run", "--no-default-browser-check" },
        });
        return _browser;
    }

    private static string Mm(double value) => string.Create(CultureInfo.InvariantCulture, $"{value}mm");
}
