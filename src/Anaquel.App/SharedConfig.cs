using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Anaquel
{
    /// <summary>
    /// The shared settings file for this app: the reading, the three-way merge and the writing are <see cref="SharedConfigStore"/> in the core;
    /// what stays here is how this app's <see cref="Config"/> maps to and from <see cref="SharedSettings"/>.
    /// </summary>
    internal static class SharedConfig
    {
        public const string FileName = SharedConfigStore.FileName;

        static readonly SharedConfigStore Store = new SharedConfigStore();

        /// <summary>Set when the shared file must not be written (the user chose to load it and the app has not restarted yet).</summary>
        public static bool WriteSuspended { get => Store.WriteSuspended; set => Store.WriteSuspended = value; }

        // ---- aliases ----

        public static string Resolve(string path, IDictionary<string, string> roots) => PathAlias.Resolve(path, roots);

        public static string MakePortable(string path, IDictionary<string, string> roots) => PathAlias.MakePortable(path, roots);

        public static string MissingAlias(string path, IDictionary<string, string> roots) => PathAlias.MissingAlias(path, roots);

        /// <summary>Aliases the shared file uses that this computer does not define (their folders will not be found here).</summary>
        public static List<string> MissingAliases(MachineSettings machine) => Store.MissingAliases(machine);

        // ---- Config <-> SharedSettings (local paths on both sides; the store turns them into {Alias}/rest) ----

        static SharedSettings Capture(Config c) => new SharedSettings
        {
            // The bases of this computer only never reach the shared file, nor their names
            Bases = c.SharedBases,
            BaseNames = new Dictionary<string, string>(c.BaseNames, StringComparer.OrdinalIgnoreCase),
            BaseGroups = BaseGrouping.Shared(c.BaseGroups, c.IsLocalBase),
            FavoriteFolders = c.FavoriteFolders.ToList(),
            SavedSearches = c.SavedSearches.Select(s => new SavedSearch { Name = s.Name, Query = s.Query, Base = s.Base, Folder = s.Folder, Group = s.Group }).ToList(),
            FeedSources = c.FeedSources.ToList(),
            FeedProfile = c.FeedProfile,
            FeedOldestFirst = c.FeedOldestFirst,
            FeedAutoReadOnNext = c.FeedAutoReadOnNext,
            FeedCustomCss = c.FeedCustomCss,
            FeedPdfFolder = c.FeedPdfFolder,
            FeedSummaryFolder = c.FeedSummaryFolder,
            CacheFolder = c.CacheFolder,
            SummaryPrompt = c.SummaryPrompt,
            TranslationPrompt = c.TranslationPrompt,
            SuggestFolders = c.SuggestFolders,
            Audio = c.Audio,
            Search = c.Search,
            Rules = c.Rules,
            Ocr = c.Ocr,
            PdfAnnotations = c.PdfAnnotations,
        };

        /// <summary>Overlays the shared file (if this machine uses one and it exists) on a freshly loaded configuration.</summary>
        public static void ApplyTo(Config c)
        {
            try
            {
                var machine = MachineSettings.Load();
                var s = Store.Read(machine);
                if (s == null) return;

                c.Bases = s.Bases;
                c.BaseNames = new Dictionary<string, string>(s.BaseNames ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
                c.BaseGroups = s.BaseGroups;
                c.FavoriteFolders = s.FavoriteFolders;
                c.SavedSearches = s.SavedSearches;
                c.FeedSources = s.FeedSources;
                c.FeedProfile = s.FeedProfile;
                c.FeedOldestFirst = s.FeedOldestFirst;
                c.FeedAutoReadOnNext = s.FeedAutoReadOnNext;
                c.FeedCustomCss = s.FeedCustomCss;
                c.FeedPdfFolder = s.FeedPdfFolder;
                c.FeedSummaryFolder = s.FeedSummaryFolder;
                c.CacheFolder = s.CacheFolder;
                c.SummaryPrompt = s.SummaryPrompt;
                c.TranslationPrompt = Scrinium.Feeds.FeedTranslationPrompt.Custom(s.TranslationPrompt); // the Mac writes the default one too
                c.SuggestFolders = s.SuggestFolders;
                s.Audio.ToolsFolder = c.Audio.ToolsFolder; // per computer
                c.Audio = s.Audio;
                c.Search = s.Search;
                c.Rules = s.Rules;
                c.Ocr = s.Ocr;
                c.PdfAnnotations = s.PdfAnnotations;
                Store.AccountFor(Capture(c), machine); // what this computer now has accounted for
                AppLog.Info("Configuración compartida cargada de " + machine.SharedFile + " (guardada por " + s.SavedBy + " el " + s.SavedAt + ")");
            }
            catch (Exception ex) { App.Log("SharedConfig.ApplyTo", ex); }
        }

        /// <summary>Writes the shared file after the local one is saved. Skipped when nothing changed, so the sync client has nothing to upload.</summary>
        public static void Write(Config c)
        {
            try { Store.Write(Capture(c), MachineSettings.Load()); }
            catch (Exception ex) { App.Log("SharedConfig.Write", ex); }
        }
    }
}
