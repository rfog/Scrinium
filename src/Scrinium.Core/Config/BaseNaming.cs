namespace Scrinium.Core
{
    /// <summary>A base only this computer has (machine.json): its folder and, if the person gave it one, its name.</summary>
    internal sealed class LocalBase
    {
        public string Path { get; set; } = "";

        /// <summary>Null or empty = the folder's own name.</summary>
        public string Name { get; set; }

        /// <summary>The group of the tree it is in (<see cref="BaseGrouping"/>); null = none. Here and not in the shared file, which does not know this base.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string Group { get; set; }

        public LocalBase Copy() => new LocalBase { Path = Path, Name = string.IsNullOrWhiteSpace(Name) ? null : Name, Group = string.IsNullOrWhiteSpace(Group) ? null : Group };
    }

    /// <summary>
    /// How a base is called. By default, by its folder's name; the person can give it another one, kept apart from the path (the shared file's BaseNames,
    /// or <see cref="LocalBase.Name"/>). The index folder never takes this name (<c>IndexLocator.FolderLabel</c>), so renaming keeps the index.
    /// </summary>
    internal static class BaseNaming
    {
        /// <summary>The folder's own name (the whole path when it has none, as a drive root).</summary>
        public static string FolderName(string root)
        {
            if (string.IsNullOrEmpty(root)) return "";
            var leaf = System.IO.Path.GetFileName(root.TrimEnd('/', '\\'));
            return leaf.Length > 0 ? leaf : root;
        }

        /// <summary>The chosen name, or the folder's when there is none.</summary>
        public static string DisplayName(string root, string chosen) => string.IsNullOrWhiteSpace(chosen) ? FolderName(root) : chosen.Trim();

        /// <summary>The name chosen for <paramref name="root"/> in <paramref name="names"/> (keys compared as paths, with or without a trailing separator); null = none.</summary>
        public static string Lookup(IDictionary<string, string> names, string root)
        {
            if (names == null || string.IsNullOrEmpty(root)) return null;
            if (names.TryGetValue(root, out var direct)) return Clean(direct);
            var wanted = Trim(root);
            foreach (var pair in names)
                if (string.Equals(Trim(pair.Key), wanted, StringComparison.OrdinalIgnoreCase)) return Clean(pair.Value);
            return null;
        }

        /// <summary>Sets or (with an empty name, or the folder's own) removes the name of <paramref name="root"/>.</summary>
        public static void Set(IDictionary<string, string> names, string root, string name)
        {
            foreach (var key in names.Keys.Where(k => string.Equals(Trim(k), Trim(root), StringComparison.OrdinalIgnoreCase)).ToList()) names.Remove(key);
            var clean = Clean(name);
            if (clean != null && clean != FolderName(root)) names[root] = clean;
        }

        /// <summary>The chosen name of a base of this computer, whether it is shared or local.</summary>
        public static string NameOf(string root, IDictionary<string, string> sharedNames, IEnumerable<LocalBase> localBases)
        {
            var local = localBases?.FirstOrDefault(b => SamePath(b.Path, root));
            return local != null ? Clean(local.Name) : Lookup(sharedNames, root);
        }

        /// <summary>
        /// Whether a list of base names (the indexes published on the web, a name typed by hand) includes this base: by its name, or by its folder's, which is
        /// what such lists held before bases could be renamed, so renaming a base does not unpublish it.
        /// </summary>
        public static bool IsNamed(Scrinium.Search.IndexDefinition definition, IEnumerable<string> names)
        {
            if (definition == null || names == null) return false;
            var folder = definition.PortableId == "{Inbox}" ? definition.Name : FolderName(definition.BaseRoot);
            return names.Any(n => string.Equals(n, definition.Name, StringComparison.OrdinalIgnoreCase) || string.Equals(n, folder, StringComparison.OrdinalIgnoreCase));
        }

        public static bool SamePath(string a, string b) => string.Equals(Trim(a), Trim(b), StringComparison.OrdinalIgnoreCase);

        static string Clean(string name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();

        static string Trim(string path) => (path ?? "").TrimEnd('/', '\\');
    }
}
