using System;
using System.IO;
using System.Text;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Scrinium.Feeds;

namespace Anaquel.Core.Cli
{
    internal static partial class Commands
    {
        /// <summary>The user's own style for Markdown pages (config, shared like the Windows app's <c>MarkdownCss</c>); empty = the built-in one.</summary>
        internal static string MarkdownCssOf(Env env) => LoadConfigNode(env)["MarkdownCss"] is JsonValue v && v.TryGetValue<string>(out var css) && !string.IsNullOrWhiteSpace(css) ? css : null;

        /// <summary>«markdown-page FICHERO»: the note as a page (Markdig, sanitised, with its style and a contents list), printed as HTML for the preview.</summary>
        public static int MarkdownPageCommand(Env env, Options o)
        {
            if (o.Words.Count == 0) { Console.Error.WriteLine("Uso: markdown-page FICHERO.md"); return 2; }
            var path = Path.GetFullPath(o.Words[0]);
            if (!File.Exists(path)) { Console.Error.WriteLine("No existe " + path); return 2; }
            var text = File.ReadAllText(path, new UTF8Encoding(false));
            Console.Write(WithLocalPictures(MarkdownView.ToPage(text, Path.GetFileNameWithoutExtension(path), MarkdownCssOf(env), contents: true, reading: o.Get("reading")), Path.GetDirectoryName(path)));
            return 0;
        }

        const long LocalPicturesLimit = 64L << 20;

        /// <summary>
        /// The pictures beside the note, inside the page: Chromium shows a page either the pictures of the disk or those of the web, never both.
        /// Past the limit the rest stay as written.
        /// </summary>
        static string WithLocalPictures(string html, string folder)
        {
            var left = LocalPicturesLimit;
            return Regex.Replace(html, "(<img\\b[^>]*?\\ssrc=\")([^\"]+)(\")", m =>
            {
                var source = WebUtility.HtmlDecode(m.Groups[2].Value);
                if (Regex.IsMatch(source, "^([a-zA-Z][a-zA-Z0-9+.-]*:|/|#)")) return m.Value;
                try
                {
                    var file = new FileInfo(Path.Combine(folder, Uri.UnescapeDataString(source)));
                    var type = file.Extension.ToLowerInvariant() switch
                    {
                        ".png" => "png", ".jpg" or ".jpeg" => "jpeg", ".gif" => "gif", ".webp" => "webp", ".avif" => "avif", ".bmp" => "bmp", ".svg" => "svg+xml", _ => null
                    };
                    if (type == null || !file.Exists || file.Length > left) return m.Value;
                    left -= file.Length;
                    return m.Groups[1].Value + "data:image/" + type + ";base64," + Convert.ToBase64String(File.ReadAllBytes(file.FullName)) + m.Groups[3].Value;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return m.Value; }
            });
        }
    }
}
