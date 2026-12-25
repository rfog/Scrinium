using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Anaquel.Core.Cli
{
    /// <summary>
    /// Which document comes from which (a summary, an OCR copy, a translation, the notes of a PDF…), in the same file and format as the Windows app
    /// (<c>scrinium-relations.json</c> in the shared folder, else <c>relations.json</c> in the data folder): every document that takes part has a UUID in a
    /// table <c>portable path → UUID</c> and the links are <c>derived UUID → origin UUID</c>. Paths are {Inbox}/x, {Alias}/sub/x or absolute.
    /// </summary>
    /// <summary>The document relations of this Linux core: the table and its rules are <see cref="DocRelationStore"/> in the core library.</summary>
    internal static class Relations
    {
        static DocRelationStore _store;
        static readonly object Gate = new object();

        static DocRelationStore For(Env env)
        {
            lock (Gate)
                return _store ??= new DocRelationStore(() => env.InboxPath, () => env.Machine.SharedFolder, () => env.Machine.Roots, env.DataDir);
        }

        public static string KeyOf(Env env, string path) => For(env).KeyOf(path);

        public static string PathOf(Env env, string key) => For(env).PathOf(key);

        public static void Add(Env env, string derivedPath, string originPath, string kind) => For(env).Add(derivedPath, originPath, kind);

        public static List<KeyValuePair<string, string>> OriginsOf(Env env, string path) =>
            For(env).OriginsOf(path).Where(o => o.Path != null).Select(o => new KeyValuePair<string, string>(o.Path, o.Kind)).ToList();

        public static List<KeyValuePair<string, string>> DerivativesOf(Env env, string path) =>
            For(env).DerivativesOf(path).Select(d => new KeyValuePair<string, string>(d.Path, d.Kind)).ToList();

        /// <summary>The UUID of a document (created and stored when it has none): what an scrinium://doc/UUID link needs.</summary>
        public static string IdOf(Env env, string path) => For(env).IdsFor(new[] { path }).TryGetValue(path, out var id) ? id : null;

        public static string PathOfId(Env env, string id) => For(env).PathOfId(id);

        /// <summary>After a move, rename or delete (the destination is the path itself, gone): the table follows the files; what was deleted loses its UUID and its derived-links.</summary>
        public static void Moved(Env env, IEnumerable<KeyValuePair<string, string>> items)
        {
            var list = items.ToList();
            env.Journal.Note(list, moved: true); // moves, renames and deletions all pass here
            Commands.Originals(env).Moved(list);
            For(env).Moved(list.Select(i => (i.Key, i.Value)));
        }
    }

    internal static partial class Commands
    {
        /// <summary>The kind of link that a core command leaves after it makes a document, never failing the work itself.</summary>
        public static void Relate(Env env, string derived, string origin, string kind)
        {
            try { if (File.Exists(derived) && File.Exists(origin)) Relations.Add(env, derived, origin, kind); }
            catch (Exception) { }
        }

        /// <summary>«related FICHERO [--json]»: what it was made from and what was made from it. «related --id UUID»: the path of a document by its id. «related FICHERO --link [--page N]»: its scrinium:// link.</summary>
        public static int RelatedCommand(Env env, Options o)
        {
            if (o.Has("id"))
            {
                var path = Relations.PathOfId(env, o.Get("id"));
                if (o.Has("json")) return PrintJson(new { ok = path != null, path = path ?? "" });
                if (path == null) { Console.Error.WriteLine("No se conoce ese documento (o no está en este equipo)."); return 1; }
                Console.WriteLine(path);
                return 0;
            }
            if (o.Words.Count == 0) { Console.Error.WriteLine("Uso: related FICHERO [--json | --link [--page N]]   ·   related --id UUID"); return 2; }
            var file = Path.GetFullPath(o.Words[0]);
            if (o.Has("link"))
            {
                var id = Relations.IdOf(env, file);
                var page = o.GetInt("page", 0);
                var url = id == null ? null : DocLinks.Compose(id, page);
                if (url == null) { Console.Error.WriteLine("Este fichero no admite enlace."); return 2; }
                Console.WriteLine(url);
                return 0;
            }
            var origins = Relations.OriginsOf(env, file);
            var derivatives = Relations.DerivativesOf(env, file);
            if (o.Has("json"))
                return PrintJson(new { ok = true, origins = origins.Select(p => new { path = p.Key, kind = p.Value }).ToArray(), derivatives = derivatives.Select(p => new { path = p.Key, kind = p.Value }).ToArray() });
            foreach (var p in origins) Console.WriteLine("de: " + p.Key + "  (" + p.Value + ")");
            foreach (var p in derivatives) Console.WriteLine("hecho a partir de este: " + p.Key + "  (" + p.Value + ")");
            if (origins.Count + derivatives.Count == 0) Console.WriteLine("Sin documentos relacionados.");
            return 0;
        }
    }
}
