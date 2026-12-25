using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Anaquel
{
    /// <summary>
    /// The Recycle Bin without any dialog (for work done in the background, as the paired folders): SHFileOperation with FOF_ALLOWUNDO. Refuses outside a
    /// fixed local disk, where the shell would delete for good without saying so.
    /// </summary>
    internal static class WindowsTrash
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

        const uint FO_DELETE = 3;
        const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;

        public static bool HasRecycleBin(string path)
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(path));
                return !string.IsNullOrEmpty(root) && !root.StartsWith(@"\\", StringComparison.Ordinal) && new DriveInfo(root).DriveType == DriveType.Fixed;
            }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException) { return false; }
        }

        /// <summary>Throws when the item cannot go to the Recycle Bin; never deletes it for good.</summary>
        public static Task SendAsync(string path) => Task.Run(() =>
        {
            if (!HasRecycleBin(path)) throw new InvalidOperationException("está en una unidad de red o extraíble, donde Windows no tiene Papelera: no se borra.");
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = Path.GetFullPath(path) + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT,
            };
            var code = SHFileOperation(ref op);
            if (code != 0 || op.fAnyOperationsAborted || File.Exists(path) || Directory.Exists(path))
                throw new IOException("Windows no pudo enviarlo a la Papelera (código " + code + ").");
        });
    }
}
