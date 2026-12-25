using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Scrinium.Core.Platform;

namespace Scrinium.Core
{
    /// <summary>A pending «make a document from this file» of a rule (OCR, summary, translation, transcription): slow, so the rules only queue them.</summary>
    internal sealed class DeriveJob
    {
        public string Rule { get; set; }
        public string Action { get; set; }

        /// <summary>The file as it stands when the job runs: a later rule of the same chain may have moved or renamed it.</summary>
        public string Path { get; set; }

        /// <summary>The file the rule matched, where it was before the chain moved it.</summary>
        public string Origin { get; set; }

        /// <summary>Where the new document goes; null = next to the original.</summary>
        public string Folder { get; set; }
    }

    internal sealed class RuleOp { public string Kind { get; set; } public string From { get; set; } public string To { get; set; } }

    /// <summary>What the rules did (or, in a dry run, would do) to a batch of files.</summary>
    internal sealed class RuleOutcome
    {
        /// <summary>Every operation in the order it happened: undoing them backwards is what puts a rename-then-move chain right.</summary>
        public readonly List<RuleOp> Ops = new List<RuleOp>();
        public readonly List<KeyValuePair<string, string>> Moved = new List<KeyValuePair<string, string>>();
        public readonly List<KeyValuePair<string, string>> Copied = new List<KeyValuePair<string, string>>();
        public readonly List<KeyValuePair<string, string>> Renamed = new List<KeyValuePair<string, string>>();
        public readonly List<string> Errors = new List<string>();
        public readonly List<string> Lines = new List<string>();

        /// <summary>Folders that changed (the tree refreshes them).</summary>
        public readonly List<string> Folders = new List<string>();
        public readonly List<DeriveJob> Derive = new List<DeriveJob>();
        public int Skipped;
        public string FirstRule;
        public int Applied => Moved.Count + Copied.Count + Renamed.Count + Derive.Count;

        /// <summary>Every path a change touched, sources and results: what has to be indexed again.</summary>
        public IEnumerable<string> Touched => Moved.Concat(Copied).Concat(Renamed).SelectMany(p => new[] { p.Key, p.Value });
    }

    /// <summary>How the rules are applied on this computer. Everything is optional: the defaults are the plain behaviour.</summary>
    internal sealed class RuleRunnerOptions
    {
        public IDictionary<string, string> Roots { get; set; } = new Dictionary<string, string>();

        /// <summary>The text of a file for the «content contains» condition (asked for only when a rule needs it).</summary>
        public Func<string, string> Content { get; set; }

        /// <summary>Say what would be done and change nothing.</summary>
        public bool DryRun { get; set; }

        /// <summary>When not empty, the rules only touch files inside these folders (the bases and the Inbox).</summary>
        public IReadOnlyList<string> ManagedRoots { get; set; }

        /// <summary>The app's own folders (data, indexes): a destination may not overlap them.</summary>
        public IReadOnlyList<string> BlockedRoots { get; set; }

        /// <summary>The Inbox, when it may live inside a blocked folder (on Mac it defaults to the data folder): what goes in it is the user's, so it is allowed.</summary>
        public string InboxRoot { get; set; }

        /// <summary>Refuse sources and destinations that go through a symbolic link.</summary>
        public bool RefuseLinks { get; set; }

        /// <summary>Whether the content of a file may be read to copy it (a base that is only names, online-only files…). Default: always.</summary>
        public Func<string, bool> CanReadSource { get; set; }

        /// <summary>Moves a file to an exact path that is free. Default: File.Move (across volumes it copies then deletes).</summary>
        public Func<string, string, string> MoveFile { get; set; }

        /// <summary>The old «archive by date» rule, applied last to what no rule handled: the folder (with its alias resolved), already checked.</summary>
        public string ArchiveFolder { get; set; }
        public string ArchiveSubfolder { get; set; }
    }

    /// <summary>
    /// Runs the rules on a batch of files, in order. A rule that applies and is «stop» ends the processing of that file; otherwise the next rules see it
    /// where it is now. Rules that make documents are only queued (<see cref="RuleOutcome.Derive"/>); the app runs them afterwards. Works on any thread.
    /// </summary>
    internal static class RuleRunner
    {
        public static RuleOutcome Apply(IEnumerable<string> files, IReadOnlyList<AutoRule> rules, RuleRunnerOptions options)
        {
            options = options ?? new RuleRunnerOptions();
            var outcome = new RuleOutcome();
            foreach (var original in files.Distinct(PathSemantics.Comparer))
            {
                if (!File.Exists(original)) { outcome.Skipped++; continue; } // folders are not touched by the rules
                var path = Path.GetFullPath(original);
                if (!IsManaged(path, options)) { outcome.Skipped++; continue; }
                var applied = false;
                var settled = false; // a rule that only makes a document leaves the file where it was, still to be filed
                var jobsFrom = outcome.Derive.Count; // the jobs of this file start here
                foreach (var rule in rules)
                {
                    if (!rule.Enabled || RuleEngine.Problem(rule) != null) continue;
                    try
                    {
                        if (!RuleEngine.Matches(rule, path, options.Content)) continue;
                        var changed = ApplyRule(rule, ref path, options, outcome);
                        applied |= changed;
                        settled |= changed && !RuleEngine.IsDerive(rule.Action);
                        // A document-making action queued earlier in this chain must find the file where a later rule left it
                        for (var j = jobsFrom; j < outcome.Derive.Count; j++) outcome.Derive[j].Path = path;
                        outcome.FirstRule = outcome.FirstRule ?? rule.Name;
                        if (rule.StopAfter) break;
                    }
                    catch (Exception ex)
                    {
                        outcome.Errors.Add(Path.GetFileName(path) + " (" + rule.Name + "): " + ex.Message);
                        PlatformServices.Log.Warn("Regla " + rule.Name + " " + path, ex);
                        break;
                    }
                }

                // The old «archive by date» goes last, to what no rule handled
                if (!settled && !string.IsNullOrWhiteSpace(options.ArchiveFolder) && File.Exists(path))
                {
                    try
                    {
                        if (ArchiveByDate(path, options, outcome))
                        {
                            applied = true;
                            for (var j = jobsFrom; j < outcome.Derive.Count; j++) outcome.Derive[j].Path = outcome.Moved[outcome.Moved.Count - 1].Value;
                        }
                    }
                    catch (Exception ex) { outcome.Errors.Add(Path.GetFileName(path) + ": " + ex.Message); PlatformServices.Log.Warn("Regla " + path, ex); }
                }
                if (!applied) outcome.Skipped++;
            }
            return outcome;
        }

        /// <summary>{folder}/{subfolder}/yyyy/MM by creation date, like the PDF archive of DeskPanel.</summary>
        public static string ArchiveDestination(string folder, string subfolder, string file)
        {
            var created = File.GetCreationTime(file); // a sync client or a copy that changes it files the document under that month
            return Path.Combine(ArchiveRoot(folder, subfolder), created.Year.ToString("0000"), created.Month.ToString("00"));
        }

        /// <summary>{folder}/{subfolder} as a clean full path. The subfolder may climb (..\Scraps, a sibling of the folder); either separator works, because the setting is shared with other systems.</summary>
        public static string ArchiveRoot(string folder, string subfolder)
        {
            var relative = string.IsNullOrWhiteSpace(subfolder) ? "scraps" : subfolder.Trim().Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            return Path.GetFullPath(Path.Combine(folder, relative));
        }

        /// <summary>Why this archive setting cannot be used, or null. A full path is refused because the setting travels to computers where it means nothing; the result has to stay inside a base.</summary>
        public static string ArchiveProblem(string folder, string subfolder, IEnumerable<string> bases)
        {
            var relative = (subfolder ?? "").Trim();
            if (Path.IsPathRooted(relative) || relative.StartsWith("\\") || relative.StartsWith("/") || relative.Contains(':') || relative.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                return "La subcarpeta tiene que ser relativa a la carpeta de archivo, por ejemplo «Scraps» o «..\\Scraps». Una ruta completa no valdría en tus otros equipos.";
            if (string.IsNullOrWhiteSpace(folder)) return null;
            return bases.Any(b => PathSemantics.IsWithinRoot(ArchiveRoot(folder, subfolder), b)) ? null : "La carpeta donde se archivaría (" + ArchiveRoot(folder, subfolder) + ") queda fuera de tus bases.";
        }

        static bool ArchiveByDate(string path, RuleRunnerOptions options, RuleOutcome outcome)
        {
            var destination = ArchiveDestination(options.ArchiveFolder, options.ArchiveSubfolder, path);
            if (PathSemantics.PathsEqual(Path.GetDirectoryName(path), destination)) return false;
            CheckDestination(destination, options);
            var result = TransferTo(path, destination, options, copy: false);
            outcome.Moved.Add(new KeyValuePair<string, string>(path, result));
            outcome.Folders.Add(destination);
            outcome.Folders.Add(Path.GetDirectoryName(path));
            outcome.Ops.Add(new RuleOp { Kind = "Move", From = path, To = result });
            outcome.Lines.Add("«Archivar por fecha»: " + path + " → " + result);
            outcome.FirstRule = outcome.FirstRule ?? "Archivar por fecha";
            PlatformServices.Log.Info("Regla «Archivar por fecha»: " + path + " → " + result);
            return true;
        }

        /// <summary>Applies one rule that matched; <paramref name="path"/> becomes the file's new path when it moved or was renamed.</summary>
        static bool ApplyRule(AutoRule rule, ref string path, RuleRunnerOptions options, RuleOutcome outcome)
        {
            if (options.RefuseLinks) EnsureNoLinks(path, options);

            if (rule.Action == "Rename")
            {
                var name = RuleEngine.ExpandName(rule, path);
                if (string.Equals(name, Path.GetFileName(path), StringComparison.Ordinal)) return false;
                var folder = Path.GetDirectoryName(path);
                var requested = Path.Combine(folder, name);
                string target;
                if (PathSemantics.PathsEqual(path, requested)) target = requested; // only the case changes: the same entry, renamed through a temporary name
                else target = FileOps.UniquePath(requested, false);
                if (!options.DryRun)
                {
                    if (PathSemantics.PathsEqual(path, requested)) CaseOnlyRename(path, requested);
                    else File.Move(path, target);
                }
                PlatformServices.Log.Info("Regla «" + rule.Name + "»: " + path + " → " + target);
                outcome.Lines.Add("«" + rule.Name + "» (renombrar): " + path + " → " + target);
                outcome.Renamed.Add(new KeyValuePair<string, string>(path, target));
                outcome.Ops.Add(new RuleOp { Kind = "Rename", From = path, To = target });
                path = target;
                return true;
            }

            if (RuleEngine.IsDerive(rule.Action))
            {
                // The original stays; the new document goes to the folder of the rule, or next to it. It is made later, one at a time.
                string folder = null;
                if (!string.IsNullOrWhiteSpace(rule.Destination))
                {
                    folder = ExpandedDestination(rule, path, options);
                    CheckDestination(folder, options);
                }
                outcome.Derive.Add(new DeriveJob { Rule = rule.Name, Action = rule.Action, Origin = path, Path = path, Folder = folder });
                outcome.Lines.Add("«" + rule.Name + "» (" + RuleEngine.ActionLabel(rule.Action).ToLowerInvariant() + "): " + path);
                return true;
            }

            var destination = ExpandedDestination(rule, path, options);
            if (PathSemantics.PathsEqual(Path.GetDirectoryName(path), destination)) return false; // already there
            CheckDestination(destination, options);

            var copy = rule.Action == "Copy";
            var result = TransferTo(path, destination, options, copy);
            outcome.Folders.Add(destination);
            outcome.Folders.Add(Path.GetDirectoryName(path));
            PlatformServices.Log.Info("Regla «" + rule.Name + "» (" + (copy ? "copiar" : "mover") + "): " + path + " → " + result);
            outcome.Lines.Add("«" + rule.Name + "» (" + (copy ? "copiar" : "mover") + "): " + path + " → " + result);
            if (copy)
            {
                outcome.Copied.Add(new KeyValuePair<string, string>(path, result));
                outcome.Ops.Add(new RuleOp { Kind = "Copy", From = path, To = result });
                return true;
            }
            outcome.Moved.Add(new KeyValuePair<string, string>(path, result));
            outcome.Ops.Add(new RuleOp { Kind = "Move", From = path, To = result });
            path = result;
            return true;
        }

        static string ExpandedDestination(AutoRule rule, string path, RuleRunnerOptions options)
        {
            if (rule.Destination.Replace('\\', '/').Split('/').Any(part => part == "." || part == ".."))
                throw new InvalidOperationException("La carpeta de destino contiene segmentos «.» o «..».");
            var roots = options.Roots;
            if (options.InboxRoot != null && !roots.ContainsKey("Inbox")) // {Inbox} is not one of the user's aliases, but a rule can name it
                roots = new Dictionary<string, string>(roots, StringComparer.OrdinalIgnoreCase) { ["Inbox"] = options.InboxRoot };
            var destination = RuleEngine.ExpandDestination(rule, path, roots);
            if (!Path.IsPathRooted(destination))
                throw new InvalidOperationException("la carpeta de destino «" + destination + "» no es una ruta completa (¿falta definir el alias en este equipo?)");
            return Path.GetFullPath(destination);
        }

        static void CheckDestination(string folder, RuleRunnerOptions options)
        {
            var inInbox = options.InboxRoot != null && PathSemantics.IsWithinRoot(folder, options.InboxRoot);
            if (!inInbox && options.BlockedRoots != null && options.BlockedRoots.Any(root => PathSemantics.IsWithinRoot(folder, root) || PathSemantics.IsWithinRoot(root, folder)))
                throw new InvalidOperationException("La carpeta de destino se solapa con los datos internos o los índices de la aplicación.");
            if (options.RefuseLinks) EnsureNoLinks(folder, options);
        }

        /// <summary>Moves or copies a file into <paramref name="folder"/> under a name that is free; returns where it ended. In a dry run only says where.</summary>
        static string TransferTo(string path, string folder, RuleRunnerOptions options, bool copy)
        {
            var target = FileOps.UniquePath(Path.Combine(folder, Path.GetFileName(path)), false);
            if (options.DryRun) return target;
            if (copy && options.CanReadSource != null && !options.CanReadSource(path))
                throw new UnauthorizedAccessException("La copia se bloqueó porque la base no autoriza leer contenido cloud.");
            Directory.CreateDirectory(folder);
            if (options.RefuseLinks) EnsureNoLinks(folder, options);
            if (copy) File.Copy(path, target, overwrite: false);
            else if (options.MoveFile != null) options.MoveFile(path, target);
            else File.Move(path, target);
            return target;
        }

        static bool IsManaged(string path, RuleRunnerOptions options)
        {
            if (options.ManagedRoots == null || options.ManagedRoots.Count == 0) return true;
            return options.ManagedRoots.Any(root => PathSemantics.IsWithinRoot(path, root) && !PathSemantics.PathsEqual(path, root)) && !IsLink(path);
        }

        static void EnsureNoLinks(string path, RuleRunnerOptions options)
        {
            var root = options.ManagedRoots?.FirstOrDefault(r => PathSemantics.IsWithinRoot(path, r)) ?? Path.GetPathRoot(Path.GetFullPath(path));
            var fullRoot = Path.GetFullPath(root);
            var fullPath = Path.GetFullPath(path);
            if (!PathSemantics.IsWithinRoot(fullPath, fullRoot)) return;
            var relative = Path.GetRelativePath(fullRoot, fullPath);
            var current = fullRoot;
            if ((Directory.Exists(current) || File.Exists(current)) && IsLink(current)) throw new InvalidOperationException("La ruta atraviesa un enlace simbólico.");
            if (relative == ".") return;
            foreach (var part in relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                if ((Directory.Exists(current) || File.Exists(current)) && IsLink(current)) throw new InvalidOperationException("La ruta atraviesa un enlace simbólico.");
            }
        }

        static bool IsLink(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return true; }
        }

        /// <summary>A spelling-only rename on a case-insensitive volume: through a temporary name, so the entry is never replaced.</summary>
        static void CaseOnlyRename(string source, string destination)
        {
            var parent = Path.GetDirectoryName(source);
            var temporary = Path.Combine(parent, ".scrinium-case-rename-" + Guid.NewGuid().ToString("N"));
            File.Move(source, temporary);
            try { File.Move(temporary, destination); }
            catch (Exception renameError)
            {
                try { File.Move(temporary, source); }
                catch (Exception rollbackError)
                {
                    throw new IOException("No se pudo completar el cambio de nombre ni restaurar el elemento; permanece en «" + temporary + "».", new AggregateException(renameError, rollbackError));
                }
                throw;
            }
        }
    }
}
