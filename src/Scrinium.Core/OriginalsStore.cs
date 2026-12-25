using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;

namespace Scrinium.Core
{
    /// <summary>A file kept before it was replaced.</summary>
    internal sealed class OriginalFile
    {
        /// <summary>Its name inside the folder.</summary>
        public string File { get; set; } = "";

        /// <summary>Where it was, and where it is put back; "" when a file was found in the folder that the list did not have.</summary>
        public string Path { get; set; } = "";
        public DateTime Replaced { get; set; }
        public long Size { get; set; }
        public string Sha256 { get; set; } = "";

        /// <summary>Of the file that took its place, to tell whether it was changed afterwards.</summary>
        public string NewSha256 { get; set; } = "";
        public string Note { get; set; } = "";
    }

    internal enum OriginalState { Same, Changed, Missing }

    /// <summary>
    /// «Originales»: a folder of the profile with the files the program replaced, as they were, and a list (<c>originales.json</c>) of where each one belongs.
    /// Nothing is ever deleted from it unless asked to.
    /// </summary>
    internal sealed class OriginalsStore
    {
        const string ListName = "originales.json";
        static readonly object Gate = new object();
        static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        public OriginalsStore(string folder) { Folder = folder; }

        public string Folder { get; }
        public string FullPath(OriginalFile file) => Path.Combine(Folder, file.File);
        string ListFile => Path.Combine(Folder, ListName);

        /// <summary>What is in the folder: a file deleted by hand leaves the list, and one the list does not know appears without its place.</summary>
        public List<OriginalFile> List() { lock (Gate) return Read(); }

        List<OriginalFile> Read()
        {
            if (!Directory.Exists(Folder)) return new List<OriginalFile>();
            List<OriginalFile> listed;
            if (!File.Exists(ListFile)) listed = new List<OriginalFile>();
            else
                try { listed = JsonSerializer.Deserialize<List<OriginalFile>>(File.ReadAllText(ListFile)) ?? new List<OriginalFile>(); }
                catch (JsonException)
                {
                    // Writing over it would lose where everything belongs: it is put aside to be repaired by hand
                    File.Copy(ListFile, ListFile + ".dañado", true);
                    listed = new List<OriginalFile>();
                }

            var found = new DirectoryInfo(Folder).EnumerateFiles().Where(f => !f.Name.StartsWith(ListName, StringComparison.OrdinalIgnoreCase) && f.Extension != ".tmp")
                .ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
            var kept = listed.Where(f => f != null && found.Remove(f.File)).ToList();
            kept.AddRange(found.Values.Select(f => new OriginalFile { File = f.Name, Size = f.Length, Replaced = f.CreationTime }));
            return kept.OrderByDescending(f => f.Replaced).ToList();
        }

        void Write(List<OriginalFile> files)
        {
            Directory.CreateDirectory(Folder);
            var temp = ListFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(files, Json));
            File.Move(temp, ListFile, true);
        }

        /// <summary>
        /// Puts <paramref name="prepared"/> (next to the target) in the place of <paramref name="target"/>, keeping the old one here first. If anything fails the
        /// target stays as it was.
        /// </summary>
        /// <param name="expected">Hash of the target when the new file was made from it: if it changed meanwhile, nothing is replaced.</param>
        public OriginalFile Replace(string target, string prepared, string expected, string note)
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                var name = Path.GetFileNameWithoutExtension(target);
                if (name.Length > 100) name = name.Substring(0, 100).TrimEnd();
                var entry = new OriginalFile
                {
                    File = name + " [" + Guid.NewGuid().ToString("N").Substring(0, 8) + "]" + Path.GetExtension(target),
                    Path = Path.GetFullPath(target), Replaced = DateTime.Now, Size = new FileInfo(target).Length, Sha256 = expected, NewSha256 = Hash(prepared), Note = note,
                };
                var copy = FullPath(entry);
                var temp = copy + ".tmp";
                try
                {
                    File.Copy(target, temp);
                    File.SetAttributes(temp, FileAttributes.Normal);
                    if (Hash(temp) != expected) throw new IOException("el fichero ha cambiado mientras se preparaba el nuevo; vuelve a intentarlo");
                    File.Move(temp, copy);
                    var files = Read().Where(f => !Same(f.File, entry.File)).ToList();
                    files.Insert(0, entry);
                    Write(files);
                    try { Swap(prepared, target, null); }
                    catch
                    {
                        // The target is untouched unless it already is the new one
                        if (File.Exists(target) && Hash(target) == expected) { File.Delete(copy); files.Remove(entry); Write(files); }
                        throw;
                    }
                    return entry;
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }

        /// <summary>Whether the file that took its place is still as it was left.</summary>
        public static OriginalState StateOf(OriginalFile file) =>
            file.Path.Length == 0 || !File.Exists(file.Path) ? OriginalState.Missing : Hash(file.Path) == file.NewSha256 ? OriginalState.Same : OriginalState.Changed;

        /// <summary>Puts the original back in its place.</summary>
        /// <param name="discard">Gets rid of the file that had taken its place (the system's trash).</param>
        public void Recover(OriginalFile file, Action<string> discard)
        {
            if (file.Path.Length == 0) throw new InvalidOperationException("no se sabe dónde estaba este fichero");
            lock (Gate)
            {
                var folder = Path.GetDirectoryName(file.Path);
                if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("ya no existe la carpeta " + folder);
                var temp = Path.Combine(folder, "~" + Guid.NewGuid().ToString("N") + ".tmp");
                string aside = null;
                try
                {
                    File.Copy(FullPath(file), temp);
                    if (file.Sha256.Length > 0 && Hash(temp) != file.Sha256) throw new IOException("la copia guardada está dañada");
                    // Now, not its old date: a synced folder would take the older file for the outdated one
                    File.SetLastWriteTimeUtc(temp, DateTime.UtcNow);
                    if (File.Exists(file.Path))
                    {
                        var name = Path.GetFileNameWithoutExtension(file.Path) + " (con OCR de Scrinium)";
                        aside = Path.Combine(folder, name + Path.GetExtension(file.Path));
                        for (var i = 2; File.Exists(aside); i++) aside = Path.Combine(folder, name + " (" + i + ")" + Path.GetExtension(file.Path));
                        Swap(temp, file.Path, aside);
                    }
                    else File.Move(temp, file.Path);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                // Back in its place from here on: the copy here is no longer the only one
                File.Delete(FullPath(file));
                Write(Read());
                if (aside != null) discard(aside);
            }
        }

        /// <summary>Deletes the kept files for good.</summary>
        public void Delete(IEnumerable<OriginalFile> files)
        {
            lock (Gate)
                try { foreach (var file in files) File.Delete(FullPath(file)); }
                finally { Write(Read()); }
        }

        /// <summary>Files or folders moved by the program: their originals go back to the new place.</summary>
        public void Moved(IEnumerable<KeyValuePair<string, string>> items)
        {
            lock (Gate)
            {
                if (!File.Exists(ListFile)) return;
                var files = Read();
                var changed = false;
                foreach (var item in items.Where(i => !string.IsNullOrEmpty(i.Key) && !string.IsNullOrEmpty(i.Value) && !Same(i.Key, i.Value)))
                    foreach (var file in files.Where(f => f.Path.Length > 0))
                    {
                        if (Same(file.Path, item.Key)) file.Path = item.Value;
                        else if (file.Path.StartsWith(item.Key.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) file.Path = item.Value.TrimEnd('\\', '/') + file.Path.Substring(item.Key.TrimEnd('\\', '/').Length);
                        else continue;
                        changed = true;
                    }
                if (changed) Write(files);
            }
        }

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>The preview or the client of a synced folder can hold the file for a moment.</summary>
        static void Swap(string source, string target, string backup)
        {
            for (var attempt = 0; ; attempt++)
                try { File.Replace(source, target, backup, true); return; }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 15 && File.Exists(source) && File.Exists(target)) { Thread.Sleep(200); }
        }

        public static string Hash(string path) => Scrinium.Ocr.FileHash.Of(path);
    }
}
