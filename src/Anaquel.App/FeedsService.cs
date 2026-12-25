using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Feeds;

namespace Anaquel
{
    /// <summary>RSS feeds as a database: fetching, the local read state, styles and printing profiles.</summary>
    internal sealed class FeedsService : IDisposable
    {
        readonly Config _config;
        readonly HttpClient _http;

        /// <summary>The client of the feeds, also for what a capture downloads with the page (its images).</summary>
        public HttpClient Http => _http;
        readonly FeedReader _reader;
        readonly FullArticleFetcher _fullArticles;
        readonly Dictionary<string, IReadOnlyList<FeedEntry>> _cache = new Dictionary<string, IReadOnlyList<FeedEntry>>(StringComparer.OrdinalIgnoreCase);
        readonly List<PdfProfile> _profiles = PdfProfile.Defaults();

        public ReadStateStore ReadState { get; }
        public FeedPdfRenderer Renderer { get; } = new FeedPdfRenderer();

        public FeedsService(Config config)
        {
            _config = config;
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("Scrinium/1.0 (lector RSS personal)");
            _reader = new FeedReader(_http);
            _fullArticles = new FullArticleFetcher(_http);
            ReadState = OpenReadState();
        }

        static ReadStateStore OpenReadState() => FeedReadStates.Open(Config.Dir, MachineSettings.Current.SharedFolder);

        public IReadOnlyList<PdfProfile> Profiles => _profiles;

        public PdfProfile CurrentProfile =>
            _profiles.FirstOrDefault(p => p.Name == _config.FeedProfile) ?? _profiles.First();

        // The style sheet logic is in the core; Windows only supplies the built-in sheets, embedded as "Anaquel.Assets.css.<name>.css".
        static readonly FeedCss Css = new FeedCss(Config.Dir, () => MachineSettings.Current.SharedFolder, EmbeddedCss);

        static IEnumerable<BuiltInCss> EmbeddedCss()
        {
            var assembly = Assembly.GetExecutingAssembly();
            foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".css", StringComparison.OrdinalIgnoreCase)))
            {
                var parts = resource.Split('.');
                var name = resource;
                yield return new BuiltInCss(parts[parts.Length - 2] + ".css", () => assembly.GetManifestResourceStream(name));
            }
        }

        public static string CssFolder => Css.LocalFolder;

        /// <summary>Writes the built-in stylesheets to the css folder the first time; copies that are exactly an old built-in are updated, edited ones never overwritten.</summary>
        public static void EnsureCss() => Css.EnsureBuiltIns();

        /// <summary>css folder inside the shared configuration folder, where the custom stylesheets live; null when settings are not shared.</summary>
        public static string SharedCssFolder => Css.SharedFolder;

        /// <summary>Where the user keeps custom stylesheets: the shared folder when there is one, otherwise the local one.</summary>
        public static string CustomCssFolder => Css.CustomFolder;

        public static List<string> CssFiles() => Css.Files();

        /// <summary>Every stylesheet there is, by name, as the app would read it (a shared one wins over a local copy). One that cannot be read is left out.</summary>
        public static Dictionary<string, string> AllCss() =>
            Css.Files().Select(name => (Name: name, Text: Css.Load(name))).Where(s => s.Text.Length > 0).ToDictionary(s => s.Name, s => s.Text, StringComparer.OrdinalIgnoreCase);

        /// <summary>The profile's stylesheet followed by the extra one, so the extra rules win.</summary>
        /// <param name="extraOverride">Replaces only the extra layer: null keeps the configured one, "" means none, otherwise the named file.</param>
        public Task<string> LoadCssAsync(PdfProfile profile, string extraOverride = null) => Css.LoadAsync(profile.CssFile, extraOverride ?? _config.FeedCustomCss);

        /// <summary>Entries of one source; the last download is reused unless <paramref name="force"/> is set.</summary>
        public async Task<IReadOnlyList<FeedEntry>> FetchAsync(FeedSource source, bool force)
        {
            if (!force && _cache.TryGetValue(source.Url, out var cached)) return cached;
            AppLog.Info("Feed «" + source.Name + "»: descargando " + source.Url);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var entries = await _reader.ReadAsync(source.Url, source.Name);
            AppLog.Info("Feed «" + source.Name + "»: " + entries.Count + " entradas (" + timer.ElapsedMilliseconds + " ms)");
            _cache[source.Url] = entries;
            return entries;
        }

        public int UnreadCount(FeedSource source) =>
            _cache.TryGetValue(source.Url, out var entries) ? entries.Count(e => !ReadState.IsRead(e.Id)) : -1;

        public Task<string> FullArticleAsync(FeedEntry entry) => _fullArticles.FetchAsync(entry.Link);
        public Task<FetchedArticle> FetchPageAsync(string url, System.Threading.CancellationToken ct) => _fullArticles.FetchPageAsync(url, ct);

        public void SaveReadState()
        {
            try { ReadState.Save(); }
            catch (Exception ex) { App.Log("ReadState.Save", ex); }
        }

        public void Dispose()
        {
            Renderer.Dispose();
            _http.Dispose();
        }
    }
}
