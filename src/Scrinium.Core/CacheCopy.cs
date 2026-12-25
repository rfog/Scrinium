using System;
using System.IO;
using Scrinium.Core.Platform;

namespace Scrinium.Core
{
    /// <summary>
    /// A second copy of what is produced, in the cache folder of the shared profile (Configuración › General). It is a side effect of the real work,
    /// never a reason for it to fail: a missing or unreachable cache only leaves a line in the log. The apps and the server use it.
    /// </summary>
    public static class CacheCopy
    {
        /// <param name="overwrite">
        /// True replaces a file of the same name (outputs that are themselves overwritten); false keeps what is there and numbers the copy «(2)»,
        /// unless what is there is this very file: then nothing is copied, so asking twice for the same document leaves one copy.
        /// </param>
        /// <returns>The path of the copy, or null if there was none to make or it failed.</returns>
        public static string Copy(string cacheFolder, string sourcePath, bool overwrite)
        {
            if (string.IsNullOrWhiteSpace(cacheFolder) || !File.Exists(sourcePath)) return null;

            try
            {
                var folder = Path.GetFullPath(cacheFolder).TrimEnd('\\', '/');
                var sourceDirectory = Path.GetDirectoryName(Path.GetFullPath(sourcePath)).TrimEnd('\\', '/');
                if (string.Equals(folder, sourceDirectory, StringComparison.OrdinalIgnoreCase)) return null; // already in the cache

                Directory.CreateDirectory(folder);
                var name = Path.GetFileName(sourcePath);
                var same = Path.Combine(folder, name);
                if (!overwrite && File.Exists(same) && SameContent(same, sourcePath)) return same;
                var target = overwrite ? same : FileOps.UniquePath(same, false);

                // Through a temp name and a rename: the cache is usually a synced folder too
                var staging = Path.Combine(folder, "~" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.Copy(sourcePath, staging, true);
                    if (overwrite && File.Exists(target)) File.Delete(target);
                    File.Move(staging, target);
                }
                finally { if (File.Exists(staging)) File.Delete(staging); }

                PlatformServices.Log.Info("Copia en la caché: " + target);
                OwnChanges.Changed(target); // the cache may be inside a base
                return target;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                PlatformServices.Log.Warn("No se pudo copiar a la caché (" + sourcePath + ")", ex);
                return null;
            }
        }

        /// <summary>Byte for byte, the length first; the Mac's own copy asks it too.</summary>
        internal static bool SameContent(string a, string b)
        {
            var first = new FileInfo(a);
            var second = new FileInfo(b);
            if (first.Length != second.Length) return false;
            using var x = first.OpenRead();
            using var y = second.OpenRead();
            var bufferX = new byte[81920];
            var bufferY = new byte[81920];
            while (true)
            {
                var read = x.Read(bufferX, 0, bufferX.Length);
                if (read == 0) return true;
                var got = 0;
                while (got < read) { var n = y.Read(bufferY, got, read - got); if (n == 0) return false; got += n; }
                if (!bufferX.AsSpan(0, read).SequenceEqual(bufferY.AsSpan(0, read))) return false;
            }
        }
    }
}
