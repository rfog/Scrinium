using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Core;
using Scrinium.Core.Platform;

namespace Anaquel.Core.Cli
{
    internal static partial class Commands
    {
        // ---- pairs (Carpetas emparejadas, FolderSync of the core; same machine.json keys as the Windows and Mac apps) ----

        static readonly JsonSerializerOptions PairJson = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        static (List<FolderPair> Pairs, int Minutes, int MaxDeletes) LoadPairs(Env env)
        {
            var node = LoadMachineNode(env);
            var pairs = node["FolderPairs"] is JsonArray array ? array.Deserialize<List<FolderPair>>(PairJson) ?? new List<FolderPair>() : new List<FolderPair>();
            var minutes = node["FolderSyncMinutes"] is JsonValue value && value.TryGetValue<int>(out var m) ? m : 15;
            var maxDeletes = node["FolderSyncMaxDeletes"] is JsonValue limit && limit.TryGetValue<int>(out var d) ? FolderSyncOptions.ClampMaxDeletes(d) : FolderSyncOptions.DefaultMaxDeletes;
            return (pairs.Where(p => p != null && !string.IsNullOrWhiteSpace(p.Id)).ToList(), minutes, maxDeletes);
        }

        static void SavePairs(Env env, List<FolderPair> pairs, int minutes, int maxDeletes)
        {
            var node = LoadMachineNode(env);
            node["FolderPairs"] = JsonSerializer.SerializeToNode(pairs);
            node["FolderSyncMinutes"] = minutes;
            node["FolderSyncMaxDeletes"] = maxDeletes;
            SaveMachineNode(env, node);
        }

        static FolderPair FindPair(List<FolderPair> pairs, string key) =>
            pairs.FirstOrDefault(p => p.Id == key)
            ?? pairs.FirstOrDefault(p => string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase))
            ?? pairs.FirstOrDefault(p => string.Equals(p.Title, key, StringComparison.OrdinalIgnoreCase))
            ?? (key.Length >= 4 ? pairs.SingleOrDefaultSafe(p => p.Id.StartsWith(key, StringComparison.OrdinalIgnoreCase)) : null);

        static FolderSyncOptions PairOptions(CancellationToken ct, int maxDeletes) => new FolderSyncOptions
        {
            MaxDeletes = maxDeletes,
            Trash = async path =>
            {
                var run = await Tools.RunAsync("gio", new[] { "trash", "--", path }, TimeSpan.FromSeconds(60), ct);
                if (!run.Ok) throw new IOException("la papelera no lo aceptó: " + FirstLineOf(run.Error));
            },
        };

        public static async Task<int> PairsAsync(Env env, Options o, CancellationToken ct)
        {
            var verb = o.Words.Count > 0 ? o.Words[0] : "list";
            var args = o.Words.Skip(1).ToList();
            var (pairs, minutes, maxDeletes) = LoadPairs(env);
            switch (verb)
            {
                case "list":
                    if (o.Has("json"))
                        return PrintJson(new
                        {
                            minutes,
                            maxDeletes,
                            pairs = pairs.Select(p => new
                            {
                                id = p.Id, name = p.Name, title = p.Title, left = p.Left, right = p.Right, oneWay = p.OneWay, enabled = p.Enabled,
                                last = FolderSync.LastSync(env.DataDir, p)?.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                                problem = FolderSync.Problem(p, pairs, env.DataDir),
                            }).ToArray(),
                        });
                    if (pairs.Count == 0) Console.WriteLine("No hay carpetas emparejadas. Añade una con: pairs add CARPETA_A CARPETA_B");
                    foreach (var p in pairs)
                    {
                        var last = FolderSync.LastSync(env.DataDir, p);
                        Console.WriteLine(p.Id[..8] + "  " + p.Title + (p.Enabled ? "" : "  (en pausa)"));
                        Console.WriteLine("    A: " + p.Left);
                        Console.WriteLine("    B: " + p.Right + (p.OneWay ? "  (copia de A)" : ""));
                        Console.WriteLine("    " + (last == null ? "aún no sincronizada" : "última: " + last.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm")));
                        if (FolderSync.Problem(p, pairs, env.DataDir) is string problem) Console.WriteLine("    ⚠ " + problem);
                    }
                    Console.WriteLine("Revisión periódica: " + (minutes > 0 ? "cada " + minutes + " min" : "solo al cambiar algo") + " (servicio scrinium-pairs).");
                    Console.WriteLine("Sincronizar a mano si una pasada borraría más de " + maxDeletes + " ficheros (o más de la mitad).");
                    return 0;

                case "add":
                {
                    if (args.Count != 2) { Console.Error.WriteLine("Uso: pairs add CARPETA_A CARPETA_B [--name NOMBRE] [--one-way] [--disabled]"); return 2; }
                    var pair = new FolderPair
                    {
                        Name = o.Get("name") ?? "",
                        Left = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ExpandHome(args[0]))),
                        Right = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ExpandHome(args[1]))),
                        OneWay = o.Has("one-way"),
                        Enabled = !o.Has("disabled"),
                    };
                    if (FolderSync.Problem(pair, pairs, env.DataDir) is string problem) { Console.Error.WriteLine(problem); return 2; }
                    pairs.Add(pair);
                    SavePairs(env, pairs, minutes, maxDeletes);
                    if (o.Has("json")) return PrintJson(new { id = pair.Id, title = pair.Title });
                    Console.WriteLine("Añadida «" + pair.Title + "» (" + pair.Id[..8] + "). La primera sincronización junta las dos carpetas sin borrar nada: «pairs sync " + pair.Id[..8] + " --dry-run» enseña lo que haría.");
                    return 0;
                }

                case "edit":
                {
                    var pair = args.Count == 1 ? FindPair(pairs, args[0]) : null;
                    if (pair == null) { Console.Error.WriteLine("Uso: pairs edit ID|NOMBRE [--name N] [--left A] [--right B] [--one-way|--two-way] [--enable|--disable]"); return 2; }
                    var changed = pair.Clone();
                    if (o.Get("name") is string name) changed.Name = name;
                    if (o.Get("left") is string left) changed.Left = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ExpandHome(left)));
                    if (o.Get("right") is string right) changed.Right = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ExpandHome(right)));
                    if (o.Has("one-way")) changed.OneWay = true;
                    if (o.Has("two-way")) changed.OneWay = false;
                    if (o.Has("enable")) changed.Enabled = true;
                    if (o.Has("disable")) changed.Enabled = false;
                    if (FolderSync.Problem(changed, pairs, env.DataDir) is string problem) { Console.Error.WriteLine(problem); return 2; }
                    pairs[pairs.IndexOf(pair)] = changed;
                    SavePairs(env, pairs, minutes, maxDeletes);
                    Console.WriteLine("Guardada «" + changed.Title + "».");
                    return 0;
                }

                case "remove":
                {
                    var pair = args.Count == 1 ? FindPair(pairs, args[0]) : null;
                    if (pair == null) { Console.Error.WriteLine("Uso: pairs remove ID|NOMBRE"); return 2; }
                    pairs.Remove(pair);
                    SavePairs(env, pairs, minutes, maxDeletes);
                    FolderSync.ForgetState(env.DataDir, pair);
                    Console.WriteLine("Quitada «" + pair.Title + "». Las carpetas y sus ficheros siguen como estaban.");
                    return 0;
                }

                case "set":
                    if (!o.Has("interval") && !o.Has("max-deletes")) { Console.Error.WriteLine("Uso: pairs set [--interval MINUTOS (0 = solo al cambiar algo)] [--max-deletes FICHEROS]"); return 2; }
                    SavePairs(env, pairs, o.Has("interval") ? Math.Clamp(o.GetInt("interval", 15), 0, 24 * 60) : minutes,
                        o.Has("max-deletes") ? FolderSyncOptions.ClampMaxDeletes(o.GetInt("max-deletes", FolderSyncOptions.DefaultMaxDeletes)) : maxDeletes);
                    Console.WriteLine("Guardado. El servicio scrinium-pairs lo aplica en menos de un minuto.");
                    return 0;

                case "sync":
                    return await SyncPairsAsync(env, o, pairs, maxDeletes, args, ct);

                case "watch":
                    return await WatchPairsAsync(env, o, ct);

                default:
                    Console.Error.WriteLine("Órdenes: pairs list | add | edit | remove | set | sync | watch");
                    return 2;
            }
        }

        static async Task<int> SyncPairsAsync(Env env, Options o, List<FolderPair> pairs, int maxDeletes, List<string> keys, CancellationToken ct)
        {
            var chosen = new List<FolderPair>();
            if (keys.Count == 0 || o.Has("all")) chosen.AddRange(pairs.Where(p => p.Enabled || !o.Has("scheduled")));
            foreach (var key in keys)
            {
                var pair = FindPair(pairs, key);
                if (pair == null) { Console.Error.WriteLine("No hay ninguna pareja «" + key + "» (pairs list)."); return 2; }
                if (!chosen.Contains(pair)) chosen.Add(pair);
            }
            var report = new List<object>();
            var exit = 0;
            foreach (var pair in chosen)
            {
                if (FolderSync.Problem(pair, pairs, env.DataDir) is string problem)
                {
                    exit = 1;
                    report.Add(new { id = pair.Id, title = pair.Title, aborted = true, reason = problem });
                    if (!o.Has("json")) Console.Error.WriteLine("✗ " + pair.Title + ": " + problem);
                    continue;
                }
                var options = PairOptions(ct, maxDeletes);
                options.DryRun = o.Has("dry-run");
                // A mass deletion is only accepted by a person at the command line: the scheduled run never passes it
                options.AllowManyDeletes = o.Has("yes") && !o.Has("scheduled");
                var result = await FolderSync.RunAsync(pair, env.DataDir, options, ct);
                if (result.Aborted) exit = 1;
                report.Add(new
                {
                    id = pair.Id, title = pair.Title, firstSync = result.FirstSync, aborted = result.Aborted, busy = result.Busy, reason = result.AbortReason,
                    needsConfirmation = result.NeedsDeleteConfirmation, plannedDeletes = result.PlannedDeletes, summary = result.Summary,
                    toLeft = result.ToLeft, toRight = result.ToRight, deleted = result.Deleted, conflicts = result.Conflicts,
                    changes = result.Changes, problems = result.Problems,
                });
                if (!options.DryRun && (result.Changed || result.Problems.Count > 0 || result.Aborted)) LogPairResult(result);
                if (o.Has("json")) continue;
                if (o.Has("quiet") && !result.Changed && !result.Aborted && result.Problems.Count == 0) continue;
                Console.WriteLine((result.Aborted ? "✗ " : "✓ ") + pair.Title + (result.FirstSync ? " (primera vez)" : "") + ": " + (options.DryRun && !result.Aborted ? (result.Changes.Count == 0 ? "nada que hacer" : "haría esto:") : result.Summary));
                foreach (var line in result.Changes) Console.WriteLine("    " + line);
                foreach (var line in result.Problems) Console.Error.WriteLine("    ⚠ " + line);
                if (result.NeedsDeleteConfirmation) Console.Error.WriteLine("    Revisa con «pairs sync " + pair.Id[..8] + " --dry-run --yes» y, si está bien, «pairs sync " + pair.Id[..8] + " --yes».");
            }
            if (o.Has("json")) PrintJson(report);
            return exit;
        }

        static void LogPairResult(FolderSyncResult result)
        {
            var log = PlatformServices.Log;
            if (log == null) return;
            var title = "Carpetas emparejadas «" + result.Pair.Title + "»" + (result.FirstSync ? " (primera vez)" : "") + ": ";
            if (result.Aborted) { log.Warn(title + result.AbortReason); return; }
            log.Info(title + result.Summary);
            foreach (var line in result.Changes.Take(300)) log.Info("  " + line);
            foreach (var line in result.Problems.Take(100)) log.Warn("  " + line);
        }

        /// <summary>
        /// The service scrinium-pairs: FolderSyncService of the core (a pass a few seconds after a change, plus the periodic one), re-reading the pairs
        /// when machine.json changes.
        /// </summary>
        static async Task<int> WatchPairsAsync(Env env, Options o, CancellationToken ct)
        {
            var currentMaxDeletes = FolderSyncOptions.DefaultMaxDeletes;
            using var service = new FolderSyncService(env.DataDir, () => PairOptions(ct, currentMaxDeletes), PlatformServices.Log);
            service.Completed += result =>
            {
                if (result.Busy) return;
                Console.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " " + result.Pair.Title + ": " + result.Summary);
                foreach (var line in result.Changes.Take(50)) Console.WriteLine("    " + line);
            };
            var file = Path.Combine(env.DataDir, "machine.json");
            DateTime stamp = DateTime.MinValue;
            string signature = null;
            Console.WriteLine("Vigilando las carpetas emparejadas (Ctrl+C para parar).");
            while (!ct.IsCancellationRequested)
            {
                var now = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;
                if (now != stamp)
                {
                    stamp = now;
                    var (pairs, minutes, maxDeletes) = LoadPairs(env);
                    currentMaxDeletes = maxDeletes;
                    var next = JsonSerializer.Serialize(new { pairs, minutes, maxDeletes });
                    if (next != signature)
                    {
                        var first = signature == null;
                        signature = next;
                        var valid = pairs.Where(p => p.Enabled && FolderSync.Problem(p, pairs, env.DataDir) == null).ToList();
                        foreach (var p in pairs.Where(p => p.Enabled).Except(valid)) Console.Error.WriteLine("⚠ " + p.Title + ": " + FolderSync.Problem(p, pairs, env.DataDir));
                        service.Configure(valid, minutes, startSoon: true);
                        Console.WriteLine((first ? "" : "Configuración nueva: ") + valid.Count + " pareja(s), revisión " + (minutes > 0 ? "cada " + minutes + " min" : "solo al cambiar algo") + ".");
                    }
                }
                try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { break; }
            }
            return 0;
        }

        static string ExpandHome(string path) =>
            path == "~" || path.StartsWith("~/", StringComparison.Ordinal) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path.Substring(1) : path;

        static T SingleOrDefaultSafe<T>(this IEnumerable<T> items, Func<T, bool> match) where T : class
        {
            var found = items.Where(match).Take(2).ToList();
            return found.Count == 1 ? found[0] : null;
        }
    }
}
