using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Scrinium.Search;

namespace Anaquel.Core.Cli
{
    internal static partial class Commands
    {
        // ---- bases ----

        /// <summary>
        /// The «Bases» list of the local config.json. With shared settings the list belongs to the shared file, which is edited from Windows or the Mac;
        /// the bases of this computer only («--local», machine.json) can always be changed here.
        /// </summary>
        public static int BasesCommand(Env env, Options o)
        {
            var sub = o.Words.Count > 0 ? o.Words[0].ToLowerInvariant() : "list";
            var args = o.Words.Skip(1).ToList();
            var configured = env.Bases();
            switch (sub)
            {
                case "list":
                    if (configured.Count == 0) Console.WriteLine("No hay bases en la configuración (añade una con: bases add CARPETA).");
                    var groups = env.BaseGroups();
                    foreach (var b in configured)
                    {
                        var name = env.BaseName(b);
                        var group = BaseGrouping.Of(groups, b);
                        Console.WriteLine("  " + (name != BaseNaming.FolderName(b) ? "«" + name + "» " : "") + b + (group != null ? "   [grupo " + group.Name + "]" : "") + (env.IsLocalBase(b) ? "   (solo este equipo)" : "") + (Directory.Exists(b) ? "" : "   (no existe)"));
                    }
                    return 0;
                case "add":
                {
                    if (args.Count != 1) { Console.Error.WriteLine("Uso: bases add CARPETA [--name NOMBRE] [--group GRUPO] [--local]"); return 2; }
                    var folder = Path.GetFullPath(args[0]).TrimEnd('/');
                    if (!Directory.Exists(folder)) { Console.Error.WriteLine("No existe la carpeta " + folder); return 2; }
                    if (configured.Any(b => SameFolder(b, folder))) { Console.WriteLine("Ya era una base."); return 0; }
                    var name = o.Get("name");
                    if (o.Has("local"))
                    {
                        var locals = env.Machine.LocalBases.ToList();
                        locals.Add(new LocalBase { Path = folder, Name = CleanName(folder, name), Group = CleanGroup(o.Get("group")) });
                        SaveLocalBases(locals);
                        Console.WriteLine("Base de este equipo añadida: " + folder + " como «" + BaseNaming.DisplayName(folder, name) + "»");
                        return 0;
                    }
                    if (SharedFile() != null) { Console.Error.WriteLine("Las bases viven en la configuración compartida (scrinium-shared.json): añádelas desde Windows o el Mac, o usa --local para una solo de este equipo."); return 1; }
                    var listed = env.ListedBases();
                    listed.Add(folder);
                    SaveBases(listed);
                    if (!string.IsNullOrWhiteSpace(name)) SaveName(folder, name);
                    if (CleanGroup(o.Get("group")) is string group) PutInGroup(folder, group);
                    Console.WriteLine("Base añadida: " + folder + " como «" + BaseNaming.DisplayName(folder, name) + "»");
                    return 0;
                }
                case "rename":
                {
                    if (args.Count != 2) { Console.Error.WriteLine("Uso: bases rename CARPETA|NOMBRE NUEVO_NOMBRE (\"\" = el nombre de la carpeta)"); return 2; }
                    var root = Find(args[0]);
                    if (root == null) return 2;
                    if (env.IsLocalBase(root))
                    {
                        var locals = env.Machine.LocalBases.Select(b => BaseNaming.SamePath(b.Path, root) ? new LocalBase { Path = b.Path, Name = CleanName(root, args[1]), Group = b.Group } : b).ToList();
                        SaveLocalBases(locals);
                    }
                    else if (SharedFile() != null) { Console.Error.WriteLine("Esta base está en la configuración compartida: cámbiale el nombre desde Windows o el Mac."); return 1; }
                    else SaveName(root, args[1]);
                    Console.WriteLine("La base " + root + " se llama ahora «" + BaseNaming.DisplayName(root, args[1]) + "».");
                    return 0;
                }
                case "local":
                case "share":
                {
                    if (args.Count != 1) { Console.Error.WriteLine("Uso: bases " + sub + " CARPETA|NOMBRE"); return 2; }
                    var root = Find(args[0]);
                    if (root == null) return 2;
                    var makeLocal = sub == "local";
                    if (makeLocal == env.IsLocalBase(root)) { Console.WriteLine(makeLocal ? "Ya era solo de este equipo." : "Ya se compartía."); return 0; }
                    if (SharedFile() != null) { Console.Error.WriteLine("Con la configuración compartida, esto cambia el fichero compartido: hazlo desde Windows o el Mac."); return 1; }
                    var name = BaseNaming.NameOf(root, env.BaseNames(), env.Machine.LocalBases);
                    var group = BaseGrouping.Of(env.BaseGroups(), root)?.Name;
                    var listed = env.ListedBases();
                    var locals = env.Machine.LocalBases.ToList();
                    if (makeLocal)
                    {
                        listed.RemoveAll(b => SameFolder(b, root));
                        locals.Add(new LocalBase { Path = root, Name = name, Group = group });
                        SaveBases(listed);
                        SaveName(root, null);
                    }
                    else
                    {
                        locals.RemoveAll(b => BaseNaming.SamePath(b.Path, root));
                        listed.Add(root);
                        SaveBases(listed);
                        if (name != null) SaveName(root, name);
                    }
                    SaveLocalBases(locals);
                    if (!makeLocal && group != null) PutInGroup(root, group);
                    Console.WriteLine(makeLocal ? "«" + BaseNaming.DisplayName(root, name) + "» es ahora solo de este equipo." : "«" + BaseNaming.DisplayName(root, name) + "» vuelve a la lista de bases (config.json).");
                    return 0;
                }
                case "remove":
                {
                    if (args.Count != 1) { Console.Error.WriteLine("Uso: bases remove CARPETA|NOMBRE [--keep-index] [--json]"); return 2; }
                    var wanted = args[0].TrimEnd('/');
                    bool Matches(string root) => SameFolder(root, wanted) || string.Equals(Path.GetFileName(root.TrimEnd('/')), wanted, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(env.BaseName(root), wanted, StringComparison.OrdinalIgnoreCase);
                    var inConfig = configured.Where(Matches).ToList();
                    // A base can exist only as an index in the store (made with «index --base», or copied from another computer): removing it is deleting that index
                    var known = KnownBases(env).Where(d => d.PortableId != "{Inbox}" && (Matches(d.BaseRoot) || string.Equals(d.Name, wanted, StringComparison.OrdinalIgnoreCase))).ToList();
                    if (inConfig.Count == 0 && known.Count == 0) { Console.Error.WriteLine("No hay ninguna base así (mira: bases list)."); return 2; }
                    if (inConfig.Count > 1 || known.Count > 1) { Console.Error.WriteLine("Hay varias coincidencias: usa la ruta completa."); return 2; }
                    var removingLocal = inConfig.Count == 1 && env.IsLocalBase(inConfig[0]);
                    if (inConfig.Count == 1 && !removingLocal && RulesStore.SharedFile(env) != null) { Console.Error.WriteLine("Las bases viven en la configuración compartida (scrinium-shared.json): quítalas desde la aplicación de Windows."); return 1; }

                    if (inConfig.Count == 1) TakeOut(inConfig[0]);
                    var (freed, deleted, problem) = o.Has("keep-index") ? (0L, false, null) : DropIndexes(known);
                    if (o.Has("json")) { PrintJson(new { removedFromConfig = inConfig.Count == 1, indexDeleted = deleted, freedBytes = freed, problem }); return problem == null ? 0 : 1; }
                    Console.WriteLine((inConfig.Count == 1 ? "Base quitada de la lista: " + inConfig[0] : "«" + wanted + "» no estaba en la lista (venía de un índice ya existente)")
                        + (deleted ? ". Índice borrado (" + Size(freed) + "); una actualización lo reconstruye." : o.Has("keep-index") ? ". Se conserva su índice." : "."));
                    Console.WriteLine("No se ha borrado ningún fichero de la base.");
                    if (problem != null) { Console.Error.WriteLine(problem); return 1; }
                    return 0;
                }
                case "move":
                {
                    if (args.Count != 2 || (args[1] != "up" && args[1] != "down")) { Console.Error.WriteLine("Uso: bases move CARPETA|NOMBRE up|down"); return 2; }
                    var wantedBase = args[0].TrimEnd('/');
                    var target = configured.FirstOrDefault(r => SameFolder(r, wantedBase) || string.Equals(Path.GetFileName(r.TrimEnd('/')), wantedBase, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(env.BaseName(r), wantedBase, StringComparison.OrdinalIgnoreCase));
                    if (target == null) { Console.Error.WriteLine("No hay ninguna base así en la lista (mira: bases list)."); return 2; }
                    // The bases of this computer go after the listed ones and move among themselves (machine.json)
                    if (env.IsLocalBase(target))
                    {
                        var locals = env.Machine.LocalBases.ToList();
                        var paths = locals.Select(b => b.Path).ToList();
                        if (!BaseGrouping.Move(paths, env.BaseGroups(), target, args[1] == "up" ? -1 : 1)) { Console.WriteLine("Ya está en el extremo (las bases de este equipo van tras las demás)."); return 0; }
                        SaveLocalBases(paths.Select(p => locals.First(b => b.Path == p)).ToList());
                        Console.WriteLine("Orden cambiado.");
                        return 0;
                    }
                    if (RulesStore.SharedFile(env) != null) { Console.Error.WriteLine("Las bases viven en la configuración compartida: cambia el orden desde Windows."); return 1; }
                    var listedBases = env.ListedBases();
                    if (!BaseGrouping.Move(listedBases, env.BaseGroups(), target, args[1] == "up" ? -1 : 1)) { Console.WriteLine("Ya está en el extremo."); return 0; }
                    SaveBases(listedBases);
                    Console.WriteLine("Orden cambiado.");
                    return 0;
                }
                case "group":
                {
                    if (args.Count != 2) { Console.Error.WriteLine("Uso: bases group CARPETA|NOMBRE GRUPO (\"\" = ninguno; si no existe, se crea)"); return 2; }
                    var root = Find(args[0]);
                    if (root == null) return 2;
                    if (!env.IsLocalBase(root) && SharedFile() != null) { Console.Error.WriteLine("Esta base está en la configuración compartida: cámbiala de grupo desde Windows o el Mac."); return 1; }
                    PutInGroup(root, args[1]);
                    var now = BaseGrouping.Of(env.BaseGroups(), root);
                    Console.WriteLine("«" + env.BaseName(root) + "» " + (now == null ? "ya no está en ningún grupo." : "está ahora en el grupo «" + now.Name + "».") + " Su carpeta y su índice no cambian.");
                    return 0;
                }
                case "groups": return GroupsCommand();
                case "subfolders": return SubfoldersCommand();
                default: Console.Error.WriteLine("Subórdenes de «bases»: list, add, rename, local, share, remove, move, group, groups, subfolders."); return 2;
            }

            // Out of the list, whichever it is in
            void TakeOut(string root)
            {
                if (env.IsLocalBase(root)) { SaveLocalBases(env.Machine.LocalBases.Where(b => !BaseNaming.SamePath(b.Path, root)).ToList()); return; }
                var listed = env.ListedBases();
                listed.RemoveAll(b => SameFolder(b, root));
                SaveBases(listed);
                SaveName(root, null);
            }

            // As in the Windows app, removing a base deletes its index (an update brings it back) and its saved verification state
            (long Freed, bool Deleted, string Problem) DropIndexes(List<IndexDefinition> definitions)
            {
                long freed = 0; var deleted = false; string problem = null;
                foreach (var d in definitions)
                {
                    var dir = env.DirectoryFor(d);
                    if (!Directory.Exists(dir)) continue;
                    try
                    {
                        freed = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(x => new FileInfo(x).Length);
                        Directory.Delete(dir, recursive: true);
                        IntegrityStore.Delete(d.BaseRoot);
                        deleted = true;
                    }
                    catch (IOException ex) { problem = "no se pudo borrar el índice (¿se está actualizando?): " + ex.Message; }
                    catch (UnauthorizedAccessException ex) { problem = "no se pudo borrar el índice: " + ex.Message; }
                }
                return (freed, deleted, problem);
            }

            int GroupsCommand()
            {
                const string usage = "Uso: bases groups list | rename GRUPO NOMBRE | move GRUPO up|down | remove GRUPO";
                var action = args.Count > 0 ? args[0].ToLowerInvariant() : "list";
                var groups = env.BaseGroups();
                if (action == "list")
                {
                    if (groups.Count == 0) Console.WriteLine("No hay grupos (crea uno con: bases group BASE GRUPO).");
                    foreach (var g in groups) Console.WriteLine("  " + g.Name + "   " + string.Join(", ", BaseGrouping.Members(g, configured).Select(env.BaseName)));
                    return 0;
                }
                if (args.Count != (action == "remove" ? 2 : 3) || (action != "remove" && action != "rename" && action != "move") || (action == "move" && args[2] != "up" && args[2] != "down")) { Console.Error.WriteLine(usage); return 2; }
                var group = BaseGrouping.Named(groups, args[1]);
                if (group == null) { Console.Error.WriteLine("No hay ningún grupo «" + args[1] + "» (mira: bases groups list)."); return 2; }
                if (SharedFile() != null && (action == "move" || BaseGrouping.Named(env.ListedGroups(), group.Name) != null)) { Console.Error.WriteLine("Los grupos viven en la configuración compartida: cámbialos desde Windows o el Mac."); return 1; }
                var before = group.Name;
                switch (action)
                {
                    case "rename":
                        if (!BaseGrouping.Rename(groups, group, args[2])) { Console.Error.WriteLine(string.IsNullOrWhiteSpace(args[2]) ? "El grupo necesita un nombre." : "Ya hay un grupo que se llama «" + args[2].Trim() + "»."); return 2; }
                        SaveGroups(groups);
                        // The saved searches limited to it go by its name
                        var searches = ReadList<SavedSearch>(env, "SavedSearches").ToList();
                        if (SharedFile() == null && searches.Any(s => BaseGrouping.SameName(s.Group, before)))
                        {
                            foreach (var s in searches.Where(s => BaseGrouping.SameName(s.Group, before))) s.Group = group.Name;
                            SaveList(env, "SavedSearches", searches);
                        }
                        Console.WriteLine("El grupo «" + before + "» se llama ahora «" + group.Name + "».");
                        return 0;
                    case "move":
                        // Those with only bases of this computer have no place in the list: they always come after the others
                        var listed = groups.Where(g => g.Bases.Count == 0 || g.Bases.Any(b => !env.IsLocalBase(b))).ToList();
                        var at = listed.IndexOf(group);
                        var to = args[2] == "up" ? at - 1 : at + 1;
                        if (at < 0 || to < 0 || to >= listed.Count) { Console.WriteLine("Ya está en el extremo."); return 0; }
                        (listed[at], listed[to]) = (listed[to], listed[at]);
                        SaveGroups(listed.Concat(groups.Except(listed)).ToList());
                        Console.WriteLine("Orden cambiado.");
                        return 0;
                    default:
                        groups.Remove(group);
                        SaveGroups(groups);
                        Console.WriteLine("Grupo «" + before + "» quitado." + (group.Bases.Count > 0 ? " Sus bases están ahora en la raíz, con sus índices." : ""));
                        return 0;
                }
            }

            // «Una base por cada subcarpeta»: without --add it only says what there is
            int SubfoldersCommand()
            {
                if (args.Count != 1) { Console.Error.WriteLine("Uso: bases subfolders CARPETA [--add [--only RUTA]… [--group GRUPO] [--local] [--remove-parent]] [--json]"); return 2; }
                var folder = Path.GetFullPath(args[0]).TrimEnd('/');
                if (!Directory.Exists(folder)) { Console.Error.WriteLine("No existe la carpeta " + folder); return 2; }
                var (folders, loose) = BaseGrouping.Subfolders(folder, configured);
                folders.RemoveAll(c => new DirectoryInfo(c.Path).LinkTarget != null); // the indexer does not follow links
                var parent = configured.FirstOrDefault(b => SameFolder(b, folder));
                var suggested = parent != null ? env.BaseName(parent) : BaseNaming.FolderName(folder);
                var canRemoveParent = parent != null && (env.IsLocalBase(parent) || SharedFile() == null);
                if (!o.Has("add"))
                {
                    if (o.Has("json")) return PrintJson(new { folder, suggested, looseFiles = loose, isBase = parent != null, canRemoveParent, folders = folders.Select(c => new { path = c.Path, name = c.Name, isBase = c.IsBase }).ToArray() });
                    foreach (var c in folders) Console.WriteLine("  " + c.Name + (c.IsBase ? "   (ya es una base)" : ""));
                    if (loose > 0) Console.WriteLine(loose + " fichero(s) sueltos en la carpeta no quedarían en ninguna base.");
                    return 0;
                }

                // Looked at before anything is written: the bases must not be made and the big one left behind
                var removeParent = o.Has("remove-parent");
                if (removeParent && parent == null) { Console.Error.WriteLine("--remove-parent: " + folder + " no es una base."); return 2; }
                if (removeParent && !canRemoveParent) { Console.Error.WriteLine("--remove-parent: «" + suggested + "» está en la configuración compartida (scrinium-shared.json): quítala desde Windows o el Mac."); return 1; }

                var only = o.GetAll("only").Select(p => Path.GetFullPath(p).TrimEnd('/')).ToList();
                if (only.Count > 0) folders.RemoveAll(c => !only.Any(p => SameFolder(p, c.Path)));
                if (folders.Count == 0) { Console.Error.WriteLine("No hay subcarpetas que añadir."); return 2; }
                // The bases made from one of this computer are of this computer too
                var local = o.Has("local") || (parent != null && env.IsLocalBase(parent));
                if (!local && SharedFile() != null) { Console.Error.WriteLine("Las bases viven en la configuración compartida (scrinium-shared.json): hazlo desde Windows o el Mac, o usa --local para bases solo de este equipo."); return 1; }

                var group = CleanGroup(o.Get("group"));
                var taken = configured.Select(env.BaseName).ToList();
                var listed = env.ListedBases();
                var locals = env.Machine.LocalBases.ToList();
                var names = new List<(string Path, string Name)>();
                foreach (var c in folders.Where(c => !c.IsBase))
                {
                    var name = BaseGrouping.FreeName(c.Name, group ?? suggested, taken);
                    taken.Add(name);
                    names.Add((c.Path, name));
                    if (local) locals.Add(new LocalBase { Path = c.Path, Name = CleanName(c.Path, name) });
                    else listed.Add(c.Path);
                }
                if (local) SaveLocalBases(locals);
                else
                {
                    SaveBases(listed);
                    foreach (var (path, name) in names) if (CleanName(path, name) != null) SaveName(path, name);
                }
                if (group != null)
                {
                    var groups = env.BaseGroups();
                    foreach (var c in folders.Where(c => SharedFile() == null || env.IsLocalBase(c.Path))) BaseGrouping.Put(groups, c.Path, group);
                    SaveGroups(groups);
                }
                var said = (names.Count == 1 ? "1 base nueva" : names.Count + " bases nuevas") + (group != null ? " en el grupo «" + group + "»" : "") + (names.Count > 0 ? ". Falta crear sus índices." : ".");
                if (removeParent)
                {
                    var indexes = KnownBases(env).Where(d => d.PortableId != "{Inbox}" && SameFolder(d.BaseRoot, parent)).ToList(); // before it leaves the list: its name goes with it
                    TakeOut(parent);
                    var (freed, deleted, problem) = DropIndexes(indexes);
                    said += " Base «" + suggested + "» quitada" + (deleted ? " y su índice borrado (" + Size(freed) + ")" : "") + (problem != null ? ", pero " + problem : ".");
                    if (problem != null) { Console.Error.WriteLine(said); return 1; }
                }
                Console.WriteLine(said);
                return 0;
            }

            static string CleanGroup(string name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();

            void PutInGroup(string root, string name)
            {
                var groups = env.BaseGroups();
                BaseGrouping.Put(groups, root, name);
                SaveGroups(groups);
            }

            // The listed bases go to config.json (never written with shared settings: their groups are the shared file's), those of this computer to machine.json
            void SaveGroups(List<BaseGroup> groups)
            {
                if (SharedFile() == null) SaveList(env, "BaseGroups", BaseGrouping.Shared(groups, env.IsLocalBase));
                if (env.Machine.LocalBases.Count > 0)
                    SaveLocalBases(env.Machine.LocalBases.Select(b => { var copy = b.Copy(); copy.Group = BaseGrouping.Of(groups, b.Path)?.Name; return copy; }).ToList());
            }

            string SharedFile() => RulesStore.SharedFile(env);

            string Find(string wanted)
            {
                wanted = wanted.TrimEnd('/');
                var found = configured.Where(r => SameFolder(r, wanted) || string.Equals(env.BaseName(r), wanted, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileName(r.TrimEnd('/')), wanted, StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
                if (found.Count == 1) return found[0];
                Console.Error.WriteLine(found.Count == 0 ? "No hay ninguna base así (mira: bases list)." : "Hay varias coincidencias: usa la ruta completa.");
                return null;
            }

            static string CleanName(string root, string name) =>
                string.IsNullOrWhiteSpace(name) || name.Trim() == BaseNaming.FolderName(root) ? null : name.Trim();

            // config.json «BaseNames»: only used without shared settings (with them the names are the shared file's)
            void SaveName(string root, string name)
            {
                var file = Path.Combine(env.DataDir, "config.json");
                var node = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject() : new JsonObject();
                var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (node["BaseNames"] is JsonObject existing)
                    foreach (var pair in existing) if (pair.Value != null) names[pair.Key] = pair.Value.GetValue<string>();
                BaseNaming.Set(names, root, name);
                node["BaseNames"] = JsonSerializer.SerializeToNode(names);
                WriteJson(file, node);
            }

            void SaveLocalBases(List<LocalBase> locals)
            {
                var file = Path.Combine(env.DataDir, "machine.json");
                var node = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject() : new JsonObject();
                node["LocalBases"] = JsonSerializer.SerializeToNode(locals.Select(b => b.Copy()).ToList());
                WriteJson(file, node);
                env.Machine.LocalBases = locals;
            }

            void WriteJson(string file, JsonObject node)
            {
                Directory.CreateDirectory(env.DataDir);
                var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(staging, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new UTF8Encoding(false));
                File.Move(staging, file, overwrite: true);
            }

            void SaveBases(List<string> bases)
            {
                var file = Path.Combine(env.DataDir, "config.json");
                var root = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject() : new JsonObject();
                root["Bases"] = JsonNode.Parse(JsonSerializer.Serialize(bases));
                Directory.CreateDirectory(env.DataDir);
                var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(staging, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                File.Move(staging, file, overwrite: true);
            }
        }
    }
}
