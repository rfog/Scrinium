using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Core;

namespace Anaquel.Core.Cli
{
    internal static partial class Commands
    {
        // ---- mac-junk ----

        /// <summary>
        /// What macOS leaves in the bases (MacJunkFinder). Without --trash it only lists. With --trash it takes the paths from --list, a JSON array in a file because there
        /// may be more than a command line can hold, and checks each of them again here: this command never trashes a path just because it was told to.
        /// </summary>
        public static async Task<int> MacJunkAsync(Env env, Options o, CancellationToken ct)
        {
            var scopes = Selected(env, o, onlyWithIndex: false).Select(d => new MacJunkScope(d.Name, d.BaseRoot)).ToList();
            return o.Has("trash") ? await TrashMacJunkAsync(env, o, scopes, ct) : ListMacJunk(o, scopes, ct);
        }

        static int ListMacJunk(Options o, List<MacJunkScope> scopes, CancellationToken ct)
        {
            var result = MacJunkFinder.Scan(scopes, ct: ct);
            var items = result.Items.OrderBy(i => i.Recommended ? 0 : 1).ThenBy(i => i.FullPath, StringComparer.Ordinal).ToList();
            if (o.Has("json"))
                return PrintJson(new
                {
                    foreign = result.ForeignDotUnderscore,
                    problems = result.Problems,
                    items = items.Select(i => new { index = i.ScopeName, relative = i.Relative, path = i.FullPath, folder = i.IsFolder, kind = i.Kind, size = i.Size, recommended = i.Recommended, note = i.Note }).ToArray(),
                });

            foreach (var i in items) Console.WriteLine((i.Recommended ? "recomendado    " : "no recomendado ") + "[" + i.ScopeName + "] " + i.Relative + "   " + Size(i.Size) + "   " + i.Note);
            Console.WriteLine(items.Count + " elemento(s), " + Size(items.Sum(i => i.Size)) + (result.ForeignDotUnderscore > 0 ? "  (" + result.ForeignDotUnderscore + " «._» no son de macOS y no se tocan)" : ""));
            foreach (var problem in result.Problems) Console.Error.WriteLine("Sin leer: " + problem);
            return 0;
        }

        static async Task<int> TrashMacJunkAsync(Env env, Options o, List<MacJunkScope> scopes, CancellationToken ct)
        {
            var listFile = o.Get("list");
            if (string.IsNullOrEmpty(listFile) || !File.Exists(listFile)) { Console.Error.WriteLine("--trash necesita --list FICHERO, un JSON con las rutas."); return 2; }
            var paths = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(listFile)) ?? new List<string>();

            var problems = new List<string>();
            var chosen = new List<MacJunkItem>();
            foreach (var path in paths)
            {
                var item = scopes.Select(s => MacJunkFinder.Inspect(s, path)).FirstOrDefault(i => i != null);
                if (item != null) chosen.Add(item);
                else if (File.Exists(path) || Directory.Exists(path)) problems.Add(Path.GetFileName(path) + ": no es basura de macOS de una base");
            }

            var result = await MacJunkFinder.TrashAsync(chosen, async item =>
            {
                var run = await Tools.RunAsync("gio", new[] { "trash", "--", item.FullPath }, TimeSpan.FromSeconds(60), ct);
                if (!run.Ok) throw new IOException(FirstLineOf(run.Error));
                return true;
            }, ct);
            problems.AddRange(result.Problems);
            if (result.Removed.Count > 0) Relations.Moved(env, result.Removed.Select(i => new KeyValuePair<string, string>(i.FullPath, i.FullPath)));

            if (o.Has("json")) return PrintJson(new { removed = result.Removed.Count, freed = result.FreedBytes, problems });
            Console.WriteLine(result.Removed.Count + " a la papelera (" + Size(result.FreedBytes) + "), " + problems.Count + " omitidos. Ejecuta «index» para que el índice lo sepa.");
            foreach (var problem in problems) Console.Error.WriteLine("Omitido: " + problem);
            return 0;
        }
    }
}
