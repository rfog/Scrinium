using System;
using System.Collections.Generic;
using System.Linq;

namespace Anaquel
{
    /// <summary>
    /// Which document comes from which (summary, OCR copy, translation, notes…): the table and its rules are <see cref="DocRelationStore"/> in the core; what is
    /// here is this app's instance of it (Inbox, shared folder and aliases of this computer) and the shapes its callers already use.
    /// </summary>
    internal static class DocRelations
    {
        public const string FileName = DocRelationStore.SharedFileName;


        static readonly Lazy<DocRelationStore> Backing = new Lazy<DocRelationStore>(() =>
            new DocRelationStore(() => Config.InboxPath, () => MachineSettings.Current.SharedFolder, () => MachineSettings.Current.Roots, Config.Dir));

        /// <summary>The path in the form that is the same on every computer: {Inbox}/x for the Inbox, {Alias}/x for a folder under an alias, else absolute.</summary>
        public static string KeyOf(string path) => Backing.Value.KeyOf(path);

        /// <summary>The local path of a key, or null when it needs an alias this computer does not define.</summary>
        public static string PathOf(string key) => Backing.Value.PathOf(key);

        /// <summary>Records that <paramref name="derivedPath"/> was made from <paramref name="originPath"/> (kind: resumen, ocr, traducción, notas, transcripción…).</summary>
        public static void Add(string derivedPath, string originPath, string kind) => Backing.Value.Add(derivedPath, originPath, kind);

        /// <summary>The documents <paramref name="path"/> was made from, as (local path or null when missing, kind).</summary>
        public static List<KeyValuePair<string, string>> OriginsOf(string path) =>
            Backing.Value.OriginsOf(path).Select(o => new KeyValuePair<string, string>(o.Path, o.Kind)).ToList();

        /// <summary>The documents made from <paramref name="path"/>, as (local path, kind); only those that still exist.</summary>
        public static List<KeyValuePair<string, string>> DerivativesOf(string path) =>
            Backing.Value.DerivativesOf(path).Select(d => new KeyValuePair<string, string>(d.Path, d.Kind)).ToList();

        /// <summary>Drops what points to documents that no longer exist. With <paramref name="apply"/> false it only counts. Returns (UUIDs removed, links removed).</summary>
        public static Tuple<int, int> CleanOrphans(bool apply)
        {
            var result = Backing.Value.CleanOrphans(apply);
            return Tuple.Create(result.Ids, result.Links);
        }

        /// <summary>The UUID of each document (created and stored if it has none yet), in one write: what a link to the document needs.</summary>
        public static Dictionary<string, string> IdsFor(IEnumerable<string> paths) => Backing.Value.IdsFor(paths);

        /// <summary>The local path of the document with this UUID, or null when it is unknown, was deleted, or lives under an alias this computer lacks.</summary>
        public static string PathOfId(string id) => Backing.Value.PathOfId(id);

        /// <summary>After a move, a rename or a delete (the destination is the path itself, now gone): the table follows the files.</summary>
        public static void Moved(IEnumerable<KeyValuePair<string, string>> items) =>
            Backing.Value.Moved(items.Select(i => (i.Key, i.Value)));

        internal static DocRelationStore Instance => Backing.Value;
    }
}
