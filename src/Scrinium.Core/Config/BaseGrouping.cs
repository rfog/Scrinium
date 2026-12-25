using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Scrinium.Core
{
    /// <summary>A heading of the tree with bases under it. Only a name: nothing is moved on disk, and a base keeps its index whatever group it is in.</summary>
    internal sealed class BaseGroup
    {
        public string Name { get; set; } = "";

        /// <summary>The folders of its bases. Their order does not matter: it is that of the list of bases.</summary>
        public List<string> Bases { get; set; } = new List<string>();
    }

    /// <summary>
    /// The groups of bases, one level only; a base is in one group at most. In memory they hold the bases of this computer too; those never reach the shared
    /// file (<see cref="Shared"/>), and each one remembers its group in machine.json (<see cref="LocalBase.Group"/>).
    /// </summary>
    internal static class BaseGrouping
    {
        public static bool SameName(string a, string b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.CurrentCultureIgnoreCase);

        public static BaseGroup Named(IEnumerable<BaseGroup> groups, string name) =>
            string.IsNullOrWhiteSpace(name) ? null : groups?.FirstOrDefault(g => SameName(g.Name, name));

        /// <summary>The group a base is in; null = it hangs from the root.</summary>
        public static BaseGroup Of(IEnumerable<BaseGroup> groups, string root) => groups?.FirstOrDefault(g => g.Bases.Any(b => BaseNaming.SamePath(b, root)));

        /// <summary>The bases of a group, in the order of <paramref name="bases"/>.</summary>
        public static List<string> Members(BaseGroup group, IEnumerable<string> bases) =>
            group == null ? new List<string>() : bases.Where(b => group.Bases.Any(m => BaseNaming.SamePath(m, b))).ToList();

        /// <summary>Puts a base in a group, made if it is not there, and takes it out of the one it was in; without a name it goes back to the root.</summary>
        public static void Put(List<BaseGroup> groups, string root, string name)
        {
            foreach (var group in groups) group.Bases.RemoveAll(b => BaseNaming.SamePath(b, root));
            if (string.IsNullOrWhiteSpace(name)) return;
            Add(groups, name).Bases.Add(root);
        }

        /// <summary>The group with that name, made at the end if there is none.</summary>
        public static BaseGroup Add(List<BaseGroup> groups, string name)
        {
            var group = Named(groups, name);
            if (group == null) groups.Add(group = new BaseGroup { Name = name.Trim() });
            return group;
        }

        /// <summary>False when the name is blank or another group has it.</summary>
        public static bool Rename(List<BaseGroup> groups, BaseGroup group, string name)
        {
            if (string.IsNullOrWhiteSpace(name) || groups.Any(g => g != group && SameName(g.Name, name))) return false;
            group.Name = name.Trim();
            return true;
        }

        /// <summary>
        /// Swaps a base with its neighbour in the same group (or among the ones of the root). False at either end.
        /// </summary>
        public static bool Move(List<string> bases, IEnumerable<BaseGroup> groups, string root, int delta)
        {
            var group = Of(groups, root);
            var siblings = Enumerable.Range(0, bases.Count).Where(i => Of(groups, bases[i]) == group).ToList();
            var at = siblings.FindIndex(i => BaseNaming.SamePath(bases[i], root));
            var to = at + delta;
            if (at < 0 || to < 0 || to >= siblings.Count) return false;
            (bases[siblings[at]], bases[siblings[to]]) = (bases[siblings[to]], bases[siblings[at]]);
            return true;
        }

        /// <summary>What the shared file gets: without the bases of this computer, nor the groups that hold nothing else.</summary>
        public static List<BaseGroup> Shared(IEnumerable<BaseGroup> groups, Func<string, bool> isLocal) =>
            groups.Where(g => g.Bases.Count == 0 || g.Bases.Any(b => !isLocal(b)))
                .Select(g => new BaseGroup { Name = g.Name, Bases = g.Bases.Where(b => !isLocal(b)).ToList() }).ToList();

        /// <summary>Puts the bases of this computer back in their groups. One whose group was removed or renamed on another computer gets it back here only.</summary>
        public static void AddLocal(List<BaseGroup> groups, IEnumerable<LocalBase> locals)
        {
            foreach (var local in locals)
                if (!string.IsNullOrWhiteSpace(local.Group)) Put(groups, local.Path, local.Group);
        }

        /// <summary>
        /// A copy with every path converted: no blank or repeated names, each base once and only those in <paramref name="bases"/>. A file edited by hand,
        /// or written by a computer that had not seen the latest list, must not leave a base in two places.
        /// </summary>
        public static List<BaseGroup> Clean(IEnumerable<BaseGroup> groups, IEnumerable<string> bases, Func<string, string> convert = null)
        {
            var result = new List<BaseGroup>();
            var left = bases.ToList();
            foreach (var group in groups ?? Enumerable.Empty<BaseGroup>())
            {
                if (string.IsNullOrWhiteSpace(group?.Name)) continue;
                var target = Add(result, group.Name);
                foreach (var member in group.Bases ?? new List<string>())
                {
                    var at = left.FindIndex(b => BaseNaming.SamePath(b, member));
                    if (at < 0) continue;
                    target.Bases.Add(convert == null ? left[at] : convert(left[at]));
                    left.RemoveAt(at);
                }
            }
            return result;
        }

        /// <summary>
        /// The folder's name for a new base, or with the group's in front when another base is called the same: the server's lists go by name and would take
        /// one for the other.
        /// </summary>
        public static string FreeName(string name, string group, IEnumerable<string> taken)
        {
            var names = taken.ToList();
            bool Taken(string candidate) => names.Any(n => string.Equals(n, candidate, StringComparison.OrdinalIgnoreCase));
            if (!Taken(name)) return name;
            var free = group + " - " + name;
            for (var n = 2; Taken(free); n++) free = group + " - " + name + " (" + n + ")";
            return free;
        }

        /// <summary>A folder that can become a base of its own.</summary>
        public sealed class Candidate
        {
            public string Path { get; set; }
            public string Name => BaseNaming.FolderName(Path);

            /// <summary>It is a base already: it only goes into the group.</summary>
            public bool IsBase { get; set; }
        }

        /// <summary>The subfolders of a folder, for «una base por cada subcarpeta», and how many files lie loose in it, which would be in none of them.</summary>
        public static (List<Candidate> Folders, int LooseFiles) Subfolders(string folder, IEnumerable<string> bases)
        {
            const FileAttributes hidden = FileAttributes.Hidden | FileAttributes.System;
            var known = bases.ToList();
            var info = new DirectoryInfo(folder);
            var folders = info.EnumerateDirectories()
                .Where(d => (d.Attributes & hidden) == 0 && !d.Name.StartsWith('.') && !d.Name.StartsWith('@') && !d.Name.StartsWith('#'))
                .Select(d => System.IO.Path.Combine(folder, d.Name)).OrderBy(p => p, StringComparer.CurrentCultureIgnoreCase)
                .Select(p => new Candidate { Path = p, IsBase = known.Any(b => BaseNaming.SamePath(b, p)) }).ToList();
            var loose = info.EnumerateFiles().Count(f => (f.Attributes & hidden) == 0 && !f.Name.StartsWith('.'));
            return (folders, loose);
        }
    }
}
