using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Scrinium.Search
{
    public enum PdfPagesProblem
    {
        NotFound, Unreadable, PasswordRequired, WrongPassword, Signed, ReadOnly, NoSuchPage, NothingSelected, TargetExists, WriteFailed
    }

    /// <summary>A page operation that was refused or failed; the original file is untouched whenever this is thrown.</summary>
    public sealed class PdfPagesException : Exception
    {
        public PdfPagesProblem Problem { get; private set; }
        public PdfPagesException(PdfPagesProblem problem, string message, Exception inner = null) : base(message, inner) { Problem = problem; }
    }

    public sealed class PdfPagesInfo
    {
        public int PageCount;
        public bool IsEncrypted;
        /// <summary>Opens only with a password (user password); an owner-only restriction opens without one and is not reported here.</summary>
        public bool NeedsPassword;
        /// <summary>Carries a digital signature: any rewrite of the file invalidates it, so only «save as» is safe.</summary>
        public bool Signed;
        public bool ReadOnly;
    }

    /// <summary>A PDF to combine; the password is held only for this operation.</summary>
    public sealed class PdfPageSource
    {
        public string Path { get; }
        public string Password { get; }

        public PdfPageSource(string path, string password = null)
        {
            Path = path;
            Password = password;
        }
    }

    /// <summary>One page of one PDF (1-based).</summary>
    public sealed class PdfPagePick
    {
        public PdfPageSource Source { get; }
        public int Page { get; }

        public PdfPagePick(PdfPageSource source, int page)
        {
            Source = source;
            Page = page;
        }
    }

    /// <summary>
    /// The pages an «Organizar páginas» window can show, each with a number of its own: the document's keep theirs (1 to its page count) and those added
    /// from other PDFs come after, so an order is always a list of numbers, wherever the pages come from.
    /// </summary>
    public sealed class PdfPageTable
    {
        readonly List<PdfPagePick> _pages;
        readonly int _own;

        public PdfPageTable(string path, int pageCount)
        {
            var source = new PdfPageSource(path);
            _own = pageCount;
            _pages = Enumerable.Range(1, pageCount).Select(page => new PdfPagePick(source, page)).ToList();
        }

        public PdfPagePick this[int number] => _pages[number - 1];
        public bool IsAdded(int number) => number > _own;

        /// <summary>The numbers given to the pages of another PDF.</summary>
        public List<int> Add(string path, int pageCount)
        {
            var source = new PdfPageSource(path);
            var first = _pages.Count + 1;
            for (var page = 1; page <= pageCount; page++) _pages.Add(new PdfPagePick(source, page));
            return Enumerable.Range(first, pageCount).ToList();
        }

        /// <param name="password">Of the document; the added PDFs have none.</param>
        public List<PdfPagePick> Picks(IEnumerable<int> order, string password) =>
            order.Select(number => IsAdded(number) ? this[number] : new PdfPagePick(new PdfPageSource(this[number].Source.Path, password), number)).ToList();
    }

    /// <summary>
    /// Lossless page operations on PDF files: turn pages (the page's /Rotate entry changes; its content, and so the OCR text layer, is never touched) and
    /// extract pages into a new file (pages are copied as objects: same images, same fonts, same text). The same source is compiled for the Windows app
    /// (PDFsharp-GDI) and the Linux core (PDFsharp), so both behave the same. Files are written to a temporary file next to the target and moved into
    /// place, so a failure half-way leaves the original as it was.
    /// </summary>
    public static class PdfPages
    {
        /// <summary>Page count and the things that decide whether a page operation is safe, without changing anything.</summary>
        public static PdfPagesInfo Inspect(string path, string password = null)
        {
            RequireFile(path);
            var info = new PdfPagesInfo { Signed = HasSignature(path), ReadOnly = IsReadOnly(path) };
            try
            {
                using (var document = Open(path, password, PdfDocumentOpenMode.Import))
                {
                    info.PageCount = document.PageCount;
                    info.IsEncrypted = document.SecuritySettings.IsEncrypted || !string.IsNullOrEmpty(password);
                }
            }
            catch (PdfPagesException ex) when (ex.Problem == PdfPagesProblem.PasswordRequired || ex.Problem == PdfPagesProblem.WrongPassword)
            {
                info.NeedsPassword = true;
            }
            return info;
        }

        /// <summary>
        /// Turns pages clockwise by <paramref name="degrees"/> (a multiple of 90, negative = counter-clockwise), relative to how they are turned now.
        /// With <paramref name="output"/> null the file is replaced; a signed or read-only file is refused then, and only a copy can be made.
        /// </summary>
        public static void Rotate(string path, IEnumerable<int> pages, int degrees, string password = null, string output = null)
        {
            RequireFile(path);
            if (degrees % 90 != 0) throw new ArgumentException("El giro ha de ser múltiplo de 90°.", "degrees");
            var turn = ((degrees % 360) + 360) % 360;
            if (turn == 0) return;

            var inPlace = output == null;
            if (inPlace && HasSignature(path)) throw new PdfPagesException(PdfPagesProblem.Signed, "El PDF está firmado digitalmente: girarlo invalidaría la firma. Guarda una copia con otro nombre.");
            if (inPlace && IsReadOnly(path)) throw new PdfPagesException(PdfPagesProblem.ReadOnly, "El fichero es de solo lectura: guarda una copia con otro nombre.");

            var target = inPlace ? path : output;
            var temp = TempNextTo(target);
            try
            {
                PdfDocument document;
                try { document = Open(path, password, PdfDocumentOpenMode.Modify); }
                catch (PdfPagesException ex) when (ex.Problem == PdfPagesProblem.Unreadable && ex.InnerException is InvalidOperationException)
                {
                    // PDFsharp cannot open some files for modification (e.g. a trailer whose /Info is already in the object table) yet imports their
                    // pages fine: rebuild the document from its pages, which keeps them as they are (annotations, scans, text layer) but not outlines
                    document = null;
                }

                var rebuild = document == null;
                if (!rebuild)
                {
                    using (document)
                    {
                        var chosen = Normalise(pages, document.PageCount);
                        foreach (var number in chosen)
                        {
                            var page = document.Pages[number - 1];
                            page.Rotate = (page.Rotate + turn) % 360;
                        }
                        DropOddInfoEntries(document);
                        // Opening is not the only place where PDFsharp trips on a strange file: when even saving fails, the pages are rebuilt as below
                        try { Save(document, temp, password); }
                        catch (Exception ex) when (ex is InvalidCastException || ex is InvalidOperationException || ex is NullReferenceException) { rebuild = true; Discard(temp); }
                    }
                }
                if (rebuild)
                {
                    using (var source = Open(path, password, PdfDocumentOpenMode.Import))
                    using (var rebuilt = new PdfDocument())
                    {
                        var chosen = Normalise(pages, source.PageCount);
                        for (var i = 0; i < source.PageCount; i++) rebuilt.AddPage(source.Pages[i]);
                        foreach (var number in chosen) rebuilt.Pages[number - 1].Rotate = (rebuilt.Pages[number - 1].Rotate + turn) % 360;
                        CopyTitle(source, rebuilt);
                        Save(rebuilt, temp, password);
                    }
                }
                Commit(temp, target, replaceExisting: inPlace);
            }
            finally { Discard(temp); }
        }

        /// <summary>Copies the pages (in document order, each once) into a new PDF. The source is not modified. Returns how many pages were written.</summary>
        public static int Extract(string path, IEnumerable<int> pages, string output, string password = null)
        {
            RequireFile(path);
            if (File.Exists(output)) throw new PdfPagesException(PdfPagesProblem.TargetExists, "Ya existe " + output + ".");

            var temp = TempNextTo(output);
            try
            {
                int written;
                using (var source = Open(path, password, PdfDocumentOpenMode.Import))
                using (var result = new PdfDocument())
                {
                    var chosen = Normalise(pages, source.PageCount);
                    foreach (var number in chosen) result.AddPage(source.Pages[number - 1]);
                    CopyTitle(source, result);
                    written = chosen.Count;
                    Save(result, temp, password);
                }
                Commit(temp, output, replaceExisting: false);
                return written;
            }
            finally { Discard(temp); }
        }

        /// <summary>Copies pages from multiple PDFs in the supplied order. Sources are not changed; encryption is retained with the requested output password.</summary>
        public static int Combine(IEnumerable<PdfPageSource> inputs, string output, string outputPassword = null)
        {
            var sources = (inputs ?? Enumerable.Empty<PdfPageSource>()).ToList();
            if (sources.Count < 2) throw new PdfPagesException(PdfPagesProblem.NothingSelected, "Selecciona al menos dos PDF.");
            if (File.Exists(output) || Directory.Exists(output)) throw new PdfPagesException(PdfPagesProblem.TargetExists, "Ya existe " + output + ".");
            foreach (var input in sources)
            {
                if (input == null) throw new ArgumentException("La lista contiene un PDF no válido.", "inputs");
                RequireFile(input.Path);
            }

            var temp = TempNextTo(output);
            var opened = new List<PdfDocument>();
            var pagesCopied = 0;
            try
            {
                using (var result = new PdfDocument())
                {
                    foreach (var input in sources)
                    {
                        var source = Open(input.Path, input.Password, PdfDocumentOpenMode.Import);
                        opened.Add(source);
                        if ((source.SecuritySettings.IsEncrypted || !string.IsNullOrEmpty(input.Password)) && string.IsNullOrEmpty(outputPassword))
                            throw new PdfPagesException(PdfPagesProblem.PasswordRequired, "El resultado debe llevar una contraseña porque al menos uno de los PDF de origen está protegido.");
                        foreach (var page in source.Pages) result.AddPage(page);
                        pagesCopied += source.PageCount;
                    }
                    if (result.PageCount == 0) throw new PdfPagesException(PdfPagesProblem.NothingSelected, "Los PDF no contienen páginas.");
                    result.Info.Title = "PDF combinado";
                    Save(result, temp, outputPassword);
                }
                Commit(temp, output, replaceExisting: false);
                return pagesCopied;
            }
            finally
            {
                foreach (var source in opened) source.Dispose();
                Discard(temp);
            }
        }

        /// <summary>
        /// PDFsharp rewrites /Info when it saves and reads its text entries as strings: one of another type (a number, a list, a dictionary: invalid, but
        /// seen in real files) makes the save fail with InvalidCastException. Such entries are dropped before saving a document opened to be modified;
        /// a name is kept (PDFsharp reads it as text). Better than rebuilding from the pages, which loses the outlines.
        /// </summary>
        public static void DropOddInfoEntries(PdfDocument document)
        {
            try
            {
                var info = document.Info.Elements;
                foreach (var key in new[] { "/Title", "/Author", "/Subject", "/Keywords", "/Creator", "/Producer" })
                {
                    var value = info[key];
                    if (value is PdfSharp.Pdf.Advanced.PdfReference reference) value = reference.Value;
                    if (value != null && !(value is PdfString) && !(value is PdfName)) info.Remove(key);
                }
            }
            catch (Exception) { } // an /Info that cannot even be read is the rebuild path's business
        }

        /// <summary>
        /// The title is cosmetic: some PDFs have a broken /Info entry (PDFsharp throws "Object already in table" just by reading it), and that must not
        /// stop a page operation that does not need it.
        /// </summary>
        static void CopyTitle(PdfDocument source, PdfDocument result)
        {
            try
            {
                var title = source.Info.Title;
                if (!string.IsNullOrEmpty(title)) result.Info.Title = title;
            }
            catch (Exception) { }
        }

        /// <summary>
        /// A new PDF with the pages of <paramref name="path"/> in exactly the order given (1-based numbers; a page may be left out or appear twice).
        /// The source is not modified. Used to reorder pages. Returns how many pages were written.
        /// </summary>
        public static int Arrange(string path, IList<int> order, string output, string password = null)
        {
            var source = new PdfPageSource(path, password);
            return Assemble((order ?? new int[0]).Select(number => new PdfPagePick(source, number)).ToList(), output, password);
        }

        /// <summary>
        /// A new PDF with pages of one or more PDFs, in the order given. The sources are not modified. The title is that of <paramref name="main"/> (or of
        /// the first page's PDF), and <paramref name="password"/> protects the result. A protected PDF needs one, so its protection is never lost in silence.
        /// </summary>
        public static int Assemble(IList<PdfPagePick> pages, string output, string password = null, string main = null)
        {
            if (pages == null || pages.Count == 0) throw new PdfPagesException(PdfPagesProblem.NothingSelected, "No hay ninguna página elegida.");
            foreach (var path in pages.Select(p => p.Source.Path).Distinct()) RequireFile(path);
            if (File.Exists(output)) throw new PdfPagesException(PdfPagesProblem.TargetExists, "Ya existe " + output + ".");

            var temp = TempNextTo(output);
            var opened = new Dictionary<string, PdfDocument>(StringComparer.Ordinal);
            main = main ?? pages[0].Source.Path;
            try
            {
                using (var result = new PdfDocument())
                {
                    foreach (var pick in pages)
                    {
                        if (!opened.TryGetValue(pick.Source.Path, out var source))
                        {
                            try { source = Open(pick.Source.Path, pick.Source.Password, PdfDocumentOpenMode.Import); }
                            catch (PdfPagesException ex) when (pick.Source.Path != main)
                            {
                                // Never a password problem: the caller would ask for that of the main document, again and again
                                throw new PdfPagesException(ex.Problem == PdfPagesProblem.NotFound ? ex.Problem : PdfPagesProblem.Unreadable, "«" + Path.GetFileName(pick.Source.Path) + "»: " + ex.Message, ex);
                            }
                            opened[pick.Source.Path] = source;
                            if (!string.IsNullOrEmpty(pick.Source.Password) && string.IsNullOrEmpty(password))
                                throw new PdfPagesException(PdfPagesProblem.PasswordRequired, "El resultado debe llevar una contraseña porque uno de los PDF está protegido.");
                        }
                        if (pick.Page < 1 || pick.Page > source.PageCount) throw new PdfPagesException(PdfPagesProblem.NoSuchPage, "La página " + pick.Page + " no existe (el documento tiene " + source.PageCount + ").");
                        result.AddPage(source.Pages[pick.Page - 1]);
                    }
                    if (opened.TryGetValue(main, out var titled)) CopyTitle(titled, result);
                    Save(result, temp, password);
                }
                Commit(temp, output, replaceExisting: false);
                return pages.Count;
            }
            finally
            {
                foreach (var source in opened.Values) source.Dispose();
                Discard(temp);
            }
        }

        /// <summary>
        /// Joins the PDFs, in the order given, into one new file (annotations travel with their pages). The sources are not modified. A PDF that needs a
        /// password is refused with its name. Returns the total number of pages.
        /// </summary>
        public static int Merge(IList<string> paths, string output)
        {
            if (paths == null || paths.Count < 2) throw new PdfPagesException(PdfPagesProblem.NothingSelected, "Hacen falta al menos dos PDF para unirlos.");
            foreach (var path in paths) RequireFile(path);
            if (File.Exists(output)) throw new PdfPagesException(PdfPagesProblem.TargetExists, "Ya existe " + output + ".");

            var temp = TempNextTo(output);
            try
            {
                var total = 0;
                using (var result = new PdfDocument())
                {
                    foreach (var path in paths)
                    {
                        try
                        {
                            using (var source = Open(path, null, PdfDocumentOpenMode.Import))
                            {
                                for (var i = 0; i < source.PageCount; i++) result.AddPage(source.Pages[i]);
                                total += source.PageCount;
                            }
                        }
                        catch (PdfPagesException ex) when (ex.Problem == PdfPagesProblem.PasswordRequired || ex.Problem == PdfPagesProblem.WrongPassword)
                        {
                            throw new PdfPagesException(ex.Problem, "«" + Path.GetFileName(path) + "» está protegido con contraseña: quítasela antes de unirlo.");
                        }
                    }
                    Save(result, temp, null);
                }
                Commit(temp, output, replaceExisting: false);
                return total;
            }
            finally { Discard(temp); }
        }

        /// <summary>«3-7,12», «5-» (to the end), «-3» (from the start) and single pages; separated by commas or semicolons. Sorted, each page once.</summary>
        public static List<int> ParseRange(string text, int pageCount)
        {
            var result = new SortedSet<int>();
            foreach (var part in (text ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var item = part.Trim();
                if (item.Length == 0) continue;
                int first, last;
                var dash = item.IndexOf('-');
                if (dash < 0) { if (!int.TryParse(item, out first)) throw new FormatException("«" + item + "» no es un número de página."); last = first; }
                else
                {
                    var a = item.Substring(0, dash).Trim(); var b = item.Substring(dash + 1).Trim();
                    first = a.Length == 0 ? 1 : int.TryParse(a, out var x) ? x : throw new FormatException("«" + item + "» no es un intervalo válido.");
                    last = b.Length == 0 ? pageCount : int.TryParse(b, out var y) ? y : throw new FormatException("«" + item + "» no es un intervalo válido.");
                }
                if (first < 1 || last < first || last > pageCount) throw new PdfPagesException(PdfPagesProblem.NoSuchPage, "«" + item + "» no cabe en un documento de " + pageCount + " páginas.");
                for (var p = first; p <= last; p++) result.Add(p);
            }
            if (result.Count == 0) throw new PdfPagesException(PdfPagesProblem.NothingSelected, "No hay ninguna página elegida.");
            return result.ToList();
        }

        /// <summary>The pages as short ranges for a file name: [3,4,5,6,7,12] gives «3-7,12».</summary>
        public static string DescribePages(IEnumerable<int> pages)
        {
            var sorted = pages.Distinct().OrderBy(p => p).ToList();
            var sb = new StringBuilder();
            for (var i = 0; i < sorted.Count;)
            {
                var j = i;
                while (j + 1 < sorted.Count && sorted[j + 1] == sorted[j] + 1) j++;
                if (sb.Length > 0) sb.Append(',');
                sb.Append(sorted[i]);
                if (j > i) sb.Append('-').Append(sorted[j]);
                i = j + 1;
            }
            return sb.ToString();
        }

        // ---- internals ----

        static List<int> Normalise(IEnumerable<int> pages, int pageCount)
        {
            var chosen = (pages ?? Enumerable.Empty<int>()).Distinct().OrderBy(p => p).ToList();
            if (chosen.Count == 0) throw new PdfPagesException(PdfPagesProblem.NothingSelected, "No hay ninguna página elegida.");
            foreach (var number in chosen)
                if (number < 1 || number > pageCount) throw new PdfPagesException(PdfPagesProblem.NoSuchPage, "La página " + number + " no existe (el documento tiene " + pageCount + ").");
            return chosen;
        }

        static void RequireFile(string path)
        {
            if (!File.Exists(path)) throw new PdfPagesException(PdfPagesProblem.NotFound, "No existe " + path + ".");
        }

        static PdfDocument Open(string path, string password, PdfDocumentOpenMode mode)
        {
            try { return string.IsNullOrEmpty(password) ? PdfReader.Open(path, mode) : PdfReader.Open(path, password, mode); }
            catch (PdfReaderException ex)
            {
                if (ex.Message.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0)
                    throw new PdfPagesException(string.IsNullOrEmpty(password) ? PdfPagesProblem.PasswordRequired : PdfPagesProblem.WrongPassword,
                        string.IsNullOrEmpty(password) ? "El PDF está protegido con contraseña." : "La contraseña no es correcta.", ex);
                throw new PdfPagesException(PdfPagesProblem.Unreadable, "No se puede leer el PDF: " + ex.Message, ex);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is NotImplementedException || ex is ArgumentException || ex is IndexOutOfRangeException || ex is NullReferenceException)
            {
                throw new PdfPagesException(PdfPagesProblem.Unreadable, "No se puede leer el PDF (¿está dañado?): " + ex.Message, ex);
            }
        }

        /// <summary>A file protected with a password is written protected with the same one: rewriting must never silently strip the protection.</summary>
        static void Save(PdfDocument document, string temp, string password)
        {
            if (!string.IsNullOrEmpty(password))
            {
                document.SecuritySettings.UserPassword = password; // also switches the encryption on when the document had none (a fresh extract)
                document.SecuritySettings.OwnerPassword = password;
            }
            try { document.Save(temp); }
            catch (PdfSharp.PdfSharpException ex)
            {
                // A document opened without its owner password cannot be rewritten
                var password_ = ex.Message.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0;
                throw new PdfPagesException(password_ ? PdfPagesProblem.PasswordRequired : PdfPagesProblem.WriteFailed, password_ ? "El PDF no permite modificarse sin su contraseña." : "No se pudo escribir el PDF: " + ex.Message, ex);
            }
            catch (IOException ex) { throw new PdfPagesException(PdfPagesProblem.WriteFailed, "No se pudo escribir: " + ex.Message, ex); }
            catch (UnauthorizedAccessException ex) { throw new PdfPagesException(PdfPagesProblem.ReadOnly, "No hay permiso para escribir en esa carpeta.", ex); }
        }

        /// <summary>Temporary file next to the target (same volume, so the move is atomic), named like the rest of the app's staging files so sync clients ignore it.</summary>
        static string TempNextTo(string target)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(target));
            return Path.Combine(directory, "~" + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        }

        static void Commit(string temp, string target, bool replaceExisting)
        {
            try
            {
                if (replaceExisting) File.Replace(temp, target, null);
                else File.Move(temp, target);
            }
            catch (UnauthorizedAccessException ex) { throw new PdfPagesException(PdfPagesProblem.ReadOnly, "No hay permiso para escribir en " + target + ".", ex); }
            catch (IOException ex) { throw new PdfPagesException(PdfPagesProblem.WriteFailed, "No se pudo dejar el fichero en su sitio: " + ex.Message, ex); }
        }

        static void Discard(string temp)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        static bool IsReadOnly(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0; }
            catch (IOException) { return false; }
        }

        /// <summary>
        /// A signature dictionary carries a /ByteRange, and it cannot live in a compressed object stream (the range points at raw file bytes), so a plain scan
        /// of the file finds every signed document without parsing it.
        /// </summary>
        static bool HasSignature(string path)
        {
            var needle = Encoding.ASCII.GetBytes("/ByteRange");
            var buffer = new byte[1 << 20];
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var carried = 0;
                int read;
                while ((read = stream.Read(buffer, carried, buffer.Length - carried)) > 0)
                {
                    var length = carried + read;
                    for (var i = 0; i + needle.Length <= length; i++)
                    {
                        var j = 0;
                        while (j < needle.Length && buffer[i + j] == needle[j]) j++;
                        if (j == needle.Length) return true;
                    }
                    // Keep the tail so a match split between two reads is not missed
                    carried = Math.Min(needle.Length - 1, length);
                    Buffer.BlockCopy(buffer, length - carried, buffer, 0, carried);
                }
            }
            return false;
        }
    }
}
