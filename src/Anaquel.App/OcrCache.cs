using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Search.Extraction;

namespace Anaquel
{
    /// <summary>The recognised text of a file is kept here (one text file per document version) so it is never computed twice.</summary>
    internal static class OcrCache
    {
        static string Folder => Path.Combine(Config.Dir, "ocr");

        static string FileFor(string path)
        {
            var info = new FileInfo(path);
            return FileFor(path, info.Length, info.LastWriteTimeUtc.Ticks);
        }

        static string FileFor(string path, long size, long ticks)
        {
            using (var sha = SHA1.Create())
            {
                var key = path.ToUpperInvariant() + "|" + size + "|" + ticks; // changes when the file changes
                return Path.Combine(Folder, BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key)), 0, 10).Replace("-", "") + ".txt");
            }
        }

        /// <summary>True when OCR was already tried on this version of the file (the text may be empty).</summary>
        public static bool Attempted(string path) { try { return File.Exists(FileFor(path)); } catch (IOException) { return false; } }

        /// <summary>The text the index has for that version of the file is the one kept here: the file has none of its own.</summary>
        public static bool IsIndexedText(string path, long size, long ticks, string hash, long textLength)
        {
            try { var file = FileFor(path, size, ticks); return File.Exists(file) && File.ReadAllText(file, Encoding.UTF8).Trim().Length == textLength; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        public static string Read(string path)
        {
            try { var file = FileFor(path); return File.Exists(file) ? File.ReadAllText(file, Encoding.UTF8) : null; }
            catch (IOException) { return null; }
        }

        public static void Write(string path, string text)
        {
            Directory.CreateDirectory(Folder);
            var file = FileFor(path);
            var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(staging, text ?? "", new UTF8Encoding(false));
                if (File.Exists(file)) File.Delete(file);
                File.Move(staging, file);
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
        }
    }

    /// <summary>What the indexer asks for the text of the PDFs that have none.</summary>
    internal sealed class OcrIndexText : IOcrProvider
    {
        readonly OcrService _ocr;
        readonly Func<OcrSettings> _settings;

        public OcrIndexText(OcrService ocr, Func<OcrSettings> settings) { _ocr = ocr; _settings = settings; }

        public string GetText(string path)
        {
            var cached = OcrCache.Read(path);
            if (cached != null) return cached.Length == 0 ? null : cached;
            if (!_settings().AutoOnIndex) return null;

            try
            {
                var outcome = Task.Run(() => _ocr.RecognizeAsync(path, null, CancellationToken.None)).GetAwaiter().GetResult();
                return outcome.Text.Length == 0 ? null : outcome.Text;
            }
            catch (Exception ex)
            {
                AppLog.Warn("OCR al indexar: " + path + ": " + ex.Message);
                return null;
            }
        }

        public bool CanProvide(string path)
        {
            var cached = OcrCache.Read(path);
            if (cached != null) return cached.Length > 0;
            return _settings().AutoOnIndex;
        }
    }
}
