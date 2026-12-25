using System;
using System.Collections.Generic;

namespace Scrinium.Core
{
    /// <summary>
    /// The icon, colour and description of each kind of file in the file lists of Windows and the Mac: one generic folder, one icon per common kind and a
    /// plain sheet for the rest. Each icon is a single path on a 24×24 box (Material Design Icons, Pictogrammers, Apache License 2.0, as shipped in
    /// MaterialDesignThemes 5.3.2), drawn in one go: Markdown has its own sheet with the «M↓» mark cut into it, not a badge drawn on top.
    /// </summary>
    public static class FileKinds
    {
        public sealed class Kind
        {
            internal Kind(string icon, int rgb, string description) { Icon = icon; Rgb = rgb; Description = description; }
            /// <summary>Name of the icon (the <c>PackIconKind</c> for Material ones).</summary>
            public string Icon { get; }
            /// <summary>Path data on a 24×24 box.</summary>
            public string Path => Paths[Icon];
            /// <summary>Colour, 0xRRGGBB.</summary>
            public int Rgb { get; }
            public string Description { get; }
        }

        static readonly Dictionary<string, string> Paths = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Folder"] = "M10,4H4C2.89,4 2,4.89 2,6V18A2,2 0 0,0 4,20H20A2,2 0 0,0 22,18V8C22,6.89 21.1,6 20,6H12L10,4Z",
            ["FileOutline"] = "M14,2H6A2,2 0 0,0 4,4V20A2,2 0 0,0 6,22H18A2,2 0 0,0 20,20V8L14,2M18,20H6V4H13V9H18V20Z",
            ["BookOpenPageVariant"] = "M19 2L14 6.5V17.5L19 13V2M6.5 5C4.55 5 2.45 5.4 1 6.5V21.16C1 21.41 1.25 21.66 1.5 21.66C1.6 21.66 1.65 21.59 1.75 21.59C3.1 20.94 5.05 20.5 6.5 20.5C8.45 20.5 10.55 20.9 12 22C13.35 21.15 15.8 20.5 17.5 20.5C19.15 20.5 20.85 20.81 22.25 21.56C22.35 21.61 22.4 21.59 22.5 21.59C22.75 21.59 23 21.34 23 21.09V6.5C22.4 6.05 21.75 5.75 21 5.5V19C19.9 18.65 18.7 18.5 17.5 18.5C15.8 18.5 13.35 19.15 12 20V6.5C10.55 5.4 8.45 5 6.5 5Z",
            ["CodeBraces"] = "M8,3A2,2 0 0,0 6,5V9A2,2 0 0,1 4,11H3V13H4A2,2 0 0,1 6,15V19A2,2 0 0,0 8,21H10V19H8V14A2,2 0 0,0 6,12A2,2 0 0,0 8,10V5H10V3M16,3A2,2 0 0,1 18,5V9A2,2 0 0,0 20,11H21V13H20A2,2 0 0,0 18,15V19A2,2 0 0,1 16,21H14V19H16V14A2,2 0 0,1 18,12A2,2 0 0,1 16,10V5H14V3H16Z",
            ["FileDelimited"] = "M14 2H6C4.9 2 4 2.9 4 4V20C4 21.1 4.9 22 6 22H18C19.1 22 20 21.1 20 20V8L14 2M15 16L13 20H10L12 16H9V11H15V16M13 9V3.5L18.5 9H13Z",
            ["FileDocumentOutline"] = "M6,2A2,2 0 0,0 4,4V20A2,2 0 0,0 6,22H18A2,2 0 0,0 20,20V8L14,2H6M6,4H13V9H18V20H6V4M8,12V14H16V12H8M8,16V18H13V16H8Z",
            ["FileExcelBox"] = "M16.2,17H14.2L12,13.2L9.8,17H7.8L11,12L7.8,7H9.8L12,10.8L14.2,7H16.2L13,12M19,3H5C3.89,3 3,3.89 3,5V19A2,2 0 0,0 5,21H19A2,2 0 0,0 21,19V5C21,3.89 20.1,3 19,3Z",
            ["FileImage"] = "M13,9H18.5L13,3.5V9M6,2H14L20,8V20A2,2 0 0,1 18,22H6C4.89,22 4,21.1 4,20V4C4,2.89 4.89,2 6,2M6,20H15L18,20V12L14,16L12,14L6,20M8,9A2,2 0 0,0 6,11A2,2 0 0,0 8,13A2,2 0 0,0 10,11A2,2 0 0,0 8,9Z",
            ["FileMarkdown"] = "M14,2H6A2,2 0 0,0 4,4V20A2,2 0 0,0 6,22H18A2,2 0 0,0 20,20V8L14,2M18,20H6V4H13V9H18V20ZM7.7 17.38V14.52L9.2 16.35L10.69 14.52V17.38H12.2V12.4H10.69L9.2 14.23L7.7 12.4H6.2V17.38H7.7M17.74 14.89H16.25V12.4H14.75V14.89H13.24L15.5 17.45L17.74 14.89Z",
            ["FileMusic"] = "M14,2H6A2,2 0 0,0 4,4V20A2,2 0 0,0 6,22H18A2,2 0 0,0 20,20V8L14,2M13,13H11V18A2,2 0 0,1 9,20A2,2 0 0,1 7,18A2,2 0 0,1 9,16C9.4,16 9.7,16.1 10,16.3V11H13V13M13,9V3.5L18.5,9H13Z",
            ["FilePdfBox"] = "M19 3H5C3.9 3 3 3.9 3 5V19C3 20.1 3.9 21 5 21H19C20.1 21 21 20.1 21 19V5C21 3.9 20.1 3 19 3M9.5 11.5C9.5 12.3 8.8 13 8 13H7V15H5.5V9H8C8.8 9 9.5 9.7 9.5 10.5V11.5M14.5 13.5C14.5 14.3 13.8 15 13 15H10.5V9H13C13.8 9 14.5 9.7 14.5 10.5V13.5M18.5 10.5H17V11.5H18.5V13H17V15H15.5V9H18.5V10.5M12 10.5H13V13.5H12V10.5M7 10.5H8V11.5H7V10.5Z",
            ["FilePowerpointBox"] = "M9.8,13.4H12.3C13.8,13.4 14.46,13.12 15.1,12.58C15.74,12.03 16,11.25 16,10.23C16,9.26 15.75,8.5 15.1,7.88C14.45,7.29 13.83,7 12.3,7H8V17H9.8V13.4M19,3A2,2 0 0,1 21,5V19A2,2 0 0,1 19,21H5A2,2 0 0,1 3,19V5C3,3.89 3.9,3 5,3H19M9.8,12V8.4H12.1C12.76,8.4 13.27,8.65 13.6,9C13.93,9.35 14.1,9.72 14.1,10.24C14.1,10.8 13.92,11.19 13.6,11.5C13.28,11.81 12.9,12 12.22,12H9.8Z",
            ["FileVideo"] = "M13,9H18.5L13,3.5V9M6,2H14L20,8V20A2,2 0 0,1 18,22H6C4.89,22 4,21.1 4,20V4C4,2.89 4.89,2 6,2M17,19V13L14,15.2V13H7V19H14V16.8L17,19Z",
            ["FileWordBox"] = "M15.5,17H14L12,9.5L10,17H8.5L6.1,7H7.8L9.34,14.5L11.3,7H12.7L14.67,14.5L16.2,7H17.9M19,3H5C3.89,3 3,3.89 3,5V19A2,2 0 0,0 5,21H19A2,2 0 0,0 21,19V5C21,3.89 20.1,3 19,3Z",
            ["LanguageHtml5"] = "M12,17.56L16.07,16.43L16.62,10.33H9.38L9.2,8.3H16.8L17,6.31H7L7.56,12.32H14.45L14.22,14.9L12,15.5L9.78,14.9L9.64,13.24H7.64L7.93,16.43L12,17.56M4.07,3H19.93L18.5,19.2L12,21L5.5,19.2L4.07,3Z",
            ["ZipBox"] = "M14,17H12V15H10V13H12V15H14M14,9H12V11H14V13H12V11H10V9H12V7H10V5H12V7H14M19,3H5C3.89,3 3,3.89 3,5V19A2,2 0 0,0 5,21H19A2,2 0 0,0 21,19V5C21,3.89 20.1,3 19,3Z",
        };

        static readonly Kind Folder = new Kind("Folder", 0xE0A020, "Carpeta de archivos");
        const int GenericRgb = 0x808A94;
        static readonly Dictionary<string, Kind> ByExtension = Build();

        static Dictionary<string, Kind> Build()
        {
            var map = new Dictionary<string, Kind>(StringComparer.OrdinalIgnoreCase);
            void Add(string[] extensions, string icon, int rgb, string description)
            {
                var kind = new Kind(icon, rgb, description);
                foreach (var extension in extensions) map[extension] = kind;
            }
            Add(new[] { ".pdf" }, "FilePdfBox", 0xD32F2F, "Documento PDF");
            Add(new[] { ".doc", ".docx", ".docm", ".dot", ".dotx", ".odt", ".rtf" }, "FileWordBox", 0x2B6CB0, "Documento de texto");
            Add(new[] { ".xls", ".xlsx", ".xlsm", ".ods" }, "FileExcelBox", 0x218A4A, "Hoja de cálculo");
            Add(new[] { ".csv", ".tsv" }, "FileDelimited", 0x218A4A, "Datos separados por comas");
            Add(new[] { ".ppt", ".pptx", ".pptm", ".odp" }, "FilePowerpointBox", 0xD2691E, "Presentación");
            Add(new[] { ".txt", ".log" }, "FileDocumentOutline", 0x6B7782, "Documento de texto sin formato");
            Add(new[] { ".md", ".markdown" }, "FileMarkdown", 0x5C6BC0, "Documento Markdown");
            Add(new[] { ".html", ".htm", ".mhtml" }, "LanguageHtml5", 0xE44D26, "Página web");
            Add(new[] { ".xml", ".json", ".yaml", ".yml", ".cs", ".js", ".ts", ".py", ".css", ".sql", ".ps1", ".sh", ".bat" }, "CodeBraces", 0x6B7782, "Fichero de código o datos");
            Add(new[] { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".svg", ".heic", ".ico" }, "FileImage", 0x8E4CA8, "Imagen");
            Add(new[] { ".mp3", ".m4a", ".wav", ".flac", ".ogg", ".opus", ".aac", ".wma", ".m4b", ".aiff", ".amr" }, "FileMusic", 0x17968C, "Audio");
            Add(new[] { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v" }, "FileVideo", 0x3F6FD0, "Vídeo");
            Add(new[] { ".zip", ".7z", ".rar", ".tar", ".gz", ".bz2", ".xz" }, "ZipBox", 0xB08A1E, "Archivo comprimido");
            Add(new[] { ".epub", ".mobi", ".azw3" }, "BookOpenPageVariant", 0x9A5B2E, "Libro electrónico");
            return map;
        }

        /// <summary>The kind of a folder, or of a file by its extension (with the dot).</summary>
        public static Kind Of(bool isDirectory, string extension)
        {
            if (isDirectory) return Folder;
            return ByExtension.TryGetValue(extension ?? "", out var kind)
                ? kind
                : new Kind("FileOutline", GenericRgb, extension != null && extension.Length > 1 ? "Fichero " + extension.Substring(1).ToUpperInvariant() : "Fichero");
        }
    }
}
