using System.Security.Cryptography;
using System.Text;
using Scrinium.Core.Platform;

namespace Scrinium.Core;

/// <summary>A style sheet that ships with the app: its file name and how to read it.</summary>
public sealed record BuiltInCss(string FileName, Func<Stream> Open);

/// <summary>
/// The style sheets of the feed articles (and of the PDFs made from them). The built-in ones are written to the local <c>css</c> folder the first time (a copy
/// that is exactly an old built-in is brought up to date, an edited one is never overwritten); the custom ones live in the <c>css</c> folder of the shared
/// configuration folder when there is one, so every computer uses the same, otherwise in the local one. Names and sizes are checked and links refused: a shared
/// folder is not trusted.
/// </summary>
public sealed class FeedCss
{
    public const string None = "(ninguno)";
    const int MaximumCssBytes = 1024 * 1024;

    readonly string _dataDirectory;
    readonly Func<string?> _sharedFolder;
    readonly Func<IEnumerable<BuiltInCss>> _builtIns;

    public FeedCss(string dataDirectory, Func<string?> sharedFolder, Func<IEnumerable<BuiltInCss>> builtIns)
    {
        _dataDirectory = dataDirectory;
        _sharedFolder = sharedFolder;
        _builtIns = builtIns;
    }

    // SHA-256 of the text (line breaks removed, trimmed) of every built-in version shipped before the current one. When a built-in changes, the hash of the
    // version being replaced is added here, so installations that never touched their copy follow the change.
    static readonly Dictionary<string, string[]> OldBuiltIns = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["default.css"] = new[]
        {
            "71c6dabd8f9862d04a2f785ca494566e534a1e0fc1416f659c7d4db704f3bc41", "7b28a9347de3acc7d55058430711eb11e741c3f65b4afd60817c0f6c467a9e12",
            "96d89fa8714bbbbb31a7288dd038106eeef762efd623b89aa5342fed23f51e2b", "bb4c588fcc024b683767ae8d77b8e7ed76a592c4d86baafaa5e1520c345c4366",
        },
        ["reader.css"] = new[]
        {
            "b73c964656a83a33dda3eb90eb79dd196b852b2519f5562c87470f3cc8c48bb9", "7688e599d91c282dc1867dc0b3fe6e8fdb378a73d017d8ee369b815c5a6f5b19",
            "648e74f502670dc4cfd8218122dabb366f8bfeb3cf28da82ac057a536c7f492c", "30f76442e9e171b7dd725f28a4baac11764c3fa0a69ee2f0d63e52c4ee279e2d",
        },
    };

    public string LocalFolder => Path.Combine(_dataDirectory, "css");

    /// <summary>The css folder inside the shared configuration folder, or null when settings are not shared.</summary>
    public string? SharedFolder => string.IsNullOrWhiteSpace(_sharedFolder()) ? null : Path.Combine(_sharedFolder()!, "css");

    /// <summary>Where the user keeps custom stylesheets: the shared folder when there is one, otherwise the local one.</summary>
    public string CustomFolder => SharedFolder ?? LocalFolder;

    IReadOnlyList<string> BuiltInNames => _builtIns().Select(b => b.FileName).ToList();

    bool IsBuiltIn(string name) => BuiltInNames.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Writes the built-in stylesheets to the local folder the first time; copies that are exactly an old built-in are updated, edited ones never overwritten.</summary>
    public void EnsureBuiltIns()
    {
        Directory.CreateDirectory(LocalFolder);
        foreach (var builtIn in _builtIns())
        {
            var target = Path.Combine(LocalFolder, builtIn.FileName);
            if (File.Exists(target) && !IsUnmodifiedOldBuiltIn(builtIn.FileName, target)) continue;
            using (var stream = builtIn.Open())
            using (var output = File.Create(target)) stream.CopyTo(output);
        }
    }

    static bool IsUnmodifiedOldBuiltIn(string file, string path)
    {
        if (!OldBuiltIns.TryGetValue(file, out var known)) return false;
        try
        {
            var text = File.ReadAllText(path).Replace("\r", "").Trim();
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
            return known.Contains(hash);
        }
        catch (IOException) { return false; }
    }

    /// <summary>Copies the custom stylesheets that exist only locally to the shared folder (never overwriting), so an installation that already had some shares them.</summary>
    void ShareLocalCustom()
    {
        var shared = SharedFolder;
        if (shared == null) return;
        try
        {
            Directory.CreateDirectory(shared);
            foreach (var file in Directory.GetFiles(LocalFolder, "*.css"))
            {
                var name = Path.GetFileName(file);
                if (IsBuiltIn(name)) continue;
                var target = Path.Combine(shared, name);
                if (File.Exists(target)) continue;
                File.Copy(file, target);
                PlatformServices.Log.Info("CSS personalizado compartido: " + name + " → " + shared);
            }
        }
        catch (Exception ex) { PlatformServices.Log.Warn("No se pudo compartir el CSS personalizado en " + shared, ex); }
    }

    /// <summary>The names of every stylesheet there is (built-in and custom), sorted.</summary>
    public List<string> Files()
    {
        EnsureBuiltIns();
        ShareLocalCustom();
        var names = new HashSet<string>(BuiltInNames, StringComparer.OrdinalIgnoreCase);
        foreach (var folder in new[] { LocalFolder, SharedFolder }.Where(f => f != null).Distinct(PathSemantics.Comparer))
        {
            try
            {
                if (!Directory.Exists(folder) || HasLinkInPath(folder!)) continue;
                foreach (var path in Directory.EnumerateFiles(folder!, "*.css", SearchOption.TopDirectoryOnly))
                    if (IsSafeName(Path.GetFileName(path)) && !HasLinkInPath(path)) names.Add(Path.GetFileName(path));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { PlatformServices.Log.Warn("No se pudo leer la carpeta de CSS " + folder, ex); }
        }
        return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>A stylesheet by name: the shared one wins over a local copy (the built-in sheets are only local). Empty when there is none, it is too big or not safe.</summary>
    public string Load(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name == None || !IsSafeName(name)) return string.Empty;
        if (IsBuiltIn(name)) EnsureBuiltIns();
        var candidates = IsBuiltIn(name)
            ? new[] { Path.Combine(LocalFolder, name) }
            : new[] { SharedFolder, LocalFolder }.Where(f => f != null).Select(f => Path.Combine(f!, name)).ToArray();
        foreach (var path in candidates)
        {
            try
            {
                if (!File.Exists(path) || HasLinkInPath(path)) continue;
                if (new FileInfo(path).Length > MaximumCssBytes) return string.Empty;
                return File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { PlatformServices.Log.Warn("No se pudo leer el CSS " + name, ex); }
        }
        return string.Empty;
    }

    /// <summary>The profile's stylesheet followed by the extra one, so the extra rules win.</summary>
    public Task<string> LoadAsync(string profileCssFile, string? extraFile) => Task.Run(() =>
    {
        var css = Load(profileCssFile);
        if (!string.IsNullOrWhiteSpace(extraFile))
        {
            var extra = Load(extraFile);
            if (extra.Length > 0) css += "\n/* extra: " + extraFile + " */\n" + extra;
        }
        return css;
    });

    public string CreateCustomFolder()
    {
        EnsureCustomFolder(CustomFolder);
        return CustomFolder;
    }

    public static void EnsureCustomFolder(string folder)
    {
        if (HasLinkInPath(folder)) throw new InvalidOperationException("La carpeta CSS no puede atravesar enlaces simbólicos.");
        Directory.CreateDirectory(folder);
    }

    /// <summary>Why a new custom stylesheet cannot have this name, or null.</summary>
    public string? ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Escribe un nombre para la hoja CSS.";
        var fileName = name.Trim();
        if (!fileName.EndsWith(".css", StringComparison.OrdinalIgnoreCase)) fileName += ".css";
        if (!IsSafeName(fileName) || IsBuiltIn(fileName)) return "Usa un nombre sencillo terminado en .css; los estilos integrados están protegidos.";
        return null;
    }

    public static bool IsSafeSelection(string? name) => string.IsNullOrWhiteSpace(name) || name == None || IsSafeName(name);

    static bool IsSafeName(string name) => Path.GetFileName(name) == name && name.EndsWith(".css", StringComparison.OrdinalIgnoreCase) &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name != "." && name != "..";

    static bool HasLinkInPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (new FileInfo(full).LinkTarget != null) return true;
            for (var current = new DirectoryInfo(Directory.Exists(full) ? full : Path.GetDirectoryName(full)!); current != null; current = current.Parent)
                if (current.LinkTarget != null) return true;
            return false;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return true; }
    }
}
