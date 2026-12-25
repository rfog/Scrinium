using System;
using System.Collections.Generic;
using System.Linq;

namespace Anaquel
{
    /// <summary>
    /// Where the reading of each PDF (and Markdown note) of the Inbox stopped: the file and its rules are <see cref="ReadingPositionStore"/> in the core; what is
    /// here is this app's instance of it (Inbox and shared folder of this computer).
    /// </summary>
    internal static class PdfPositions
    {
        public const string FileName = ReadingPositionStore.SharedFileName;
        public const int MaxEntries = ReadingPositionStore.MaxEntries;

        static readonly Lazy<ReadingPositionStore> Store = new Lazy<ReadingPositionStore>(() =>
            new ReadingPositionStore(() => Config.InboxPath, () => MachineSettings.Current.SharedFolder, Config.Dir));

        /// <summary>Path relative to the Inbox with «/», or null when the path is not inside it.</summary>
        public static string KeyOf(string path) => Store.Value.KeyOf(path);

        public static bool IsInboxMarkdown(string path) => path != null && Store.Value.IsInboxMarkdown(path);

        public static bool IsInboxPdf(string path) => path != null && Store.Value.IsInboxPdf(path);

        /// <summary>Entries of PDFs no longer in the Inbox and the excess over <see cref="MaxEntries"/>. With <paramref name="apply"/> false it only counts.</summary>
        public static int CleanOrphans(bool apply) => Store.Value.CleanOrphans(apply);

        /// <summary>The page to resume at (1-based), or 0 when nothing is remembered.</summary>
        public static int PageFor(string path) => Store.Value.PageFor(path);

        /// <summary>Remembers where the reading stopped; the first page is the default, so it just clears the entry.</summary>
        public static void Remember(string path, int page, int total) => Store.Value.Remember(path, page, total);

        /// <summary>Markdown: the block (1-based) at the top of the view and how far into it; (0, 0) = the start.</summary>
        public static (int Block, double Within) SpotFor(string path) => Store.Value.SpotFor(path);

        /// <summary>Markdown: remembers the block at the top of the view; block 0 (the start) clears the entry.</summary>
        public static void RememberSpot(string path, int block, int total, double within) => Store.Value.RememberSpot(path, block, total, within);

        /// <summary>After a move (or a delete): entries of what left the Inbox are dropped, and those of what stayed inside it follow it.</summary>
        public static void Moved(IEnumerable<KeyValuePair<string, string>> items) => Store.Value.Moved(items.Select(i => (i.Key, i.Value)));
    }
}
