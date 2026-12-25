using System;
using System.IO;

namespace Scrinium.Search
{
    /// <summary>
    /// Files of work in progress (minutes, and hundreds of MB, in a long «OCR a PDF»): in the temporary folder of the system, never next to the result.
    /// The Inbox is on view and is synchronised, so anything half made there is seen by the user and copied to the cloud.
    /// </summary>
    public static class WorkFile
    {
        internal static string Folder => Path.Combine(WithoutLinks(Path.GetTempPath()), "Scrinium-work");

        /// <summary>
        /// On macOS the temporary folder is under /var, a link to /private/var, and the reader of the Mac opens nothing that goes through a link.
        /// </summary>
        internal static string WithoutLinks(string folder)
        {
            if (OperatingSystem.IsWindows()) return folder;
            var real = "/";
            foreach (var part in Path.GetFullPath(folder).Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                real = Path.Combine(real, part);
                if (new DirectoryInfo(real).ResolveLinkTarget(returnFinalTarget: true) is { } target) real = target.FullName;
            }
            return real;
        }

        /// <param name="extension">With its dot.</param>
        public static string NewPath(string extension)
        {
            Directory.CreateDirectory(Folder);
            RemoveOld();
            return Path.Combine(Folder, Guid.NewGuid().ToString("N") + extension);
        }

        /// <summary>
        /// Puts a finished file in its place. From another disk it is copied first under a name that the lists and the synchronisation leave out,
        /// so <paramref name="target"/> is never seen half written.
        /// </summary>
        public static void Publish(string work, string target)
        {
            var beside = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target)), "~" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.Move(work, beside);
                File.Move(beside, target, overwrite: true);
            }
            finally { if (File.Exists(beside)) File.Delete(beside); }
        }

        /// <summary>What a crash left behind.</summary>
        static void RemoveOld()
        {
            foreach (var file in Directory.GetFiles(Folder))
                try { if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-2)) File.Delete(file); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }
    }
}
