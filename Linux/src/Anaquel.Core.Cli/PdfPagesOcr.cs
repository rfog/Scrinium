using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Scrinium.Core;
using Scrinium.Ocr;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Scan;
using PdfPages = Scrinium.Search.PdfPages;

namespace Anaquel.Core.Cli
{
    /// <summary>What Tesseract read in one picture (its TSV output).</summary>
    internal sealed class TesseractPage
    {
        /// <summary>Words below this confidence are noise, not text for the invisible layer.</summary>
        const double MinimumWordConfidence = 20;

        /// <summary>In the pixels of the picture it read.</summary>
        public List<ScanWord> Words { get; } = new List<ScanWord>();

        /// <summary>The same words, a line of the page in each line.</summary>
        public string Text { get; private set; } = "";

        /// <summary>Words that were really read, not noise.</summary>
        public int Confident { get; private set; }

        public static TesseractPage Of(string tsv)
        {
            var page = new TesseractPage();
            var text = new StringBuilder();
            var lineWords = new List<ScanWord>();
            string last = null;
            foreach (var line in tsv.Split('\n').Skip(1))
            {
                var c = line.TrimEnd('\r').Split('\t'); // level page block par line word left top width height conf text
                if (c.Length < 12 || c[0] != "5" || string.IsNullOrWhiteSpace(c[11])) continue;
                if (!double.TryParse(c[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var confidence) || confidence < MinimumWordConfidence) continue;
                page.Words.Add(new ScanWord
                {
                    Text = c[11],
                    X = double.Parse(c[6], CultureInfo.InvariantCulture), Y = double.Parse(c[7], CultureInfo.InvariantCulture),
                    Width = double.Parse(c[8], CultureInfo.InvariantCulture), Height = double.Parse(c[9], CultureInfo.InvariantCulture),
                });
                if (confidence >= ScanPdfBuilder.ConfidentWordScore && ImageFolder.LooksLikeWord(c[11])) page.Confident++;
                var place = c[2] + "." + c[3] + "." + c[4];
                if (place != last) { Level(lineWords); lineWords.Clear(); }
                lineWords.Add(page.Words[^1]);
                if (last != null) text.Append(place == last ? ' ' : '\n');
                text.Append(c[11]);
                last = place;
            }
            Level(lineWords);
            page.Text = text.ToString();
            return page;
        }

        /// <summary>
        /// The words of a line get the same top and bottom. Tesseract fits each box to its letters, and with every word at its own height the readers that
        /// go by height (PdfPig, so our own index) mix the words of the line and no phrase is found. A line that climbs is left as it is.
        /// </summary>
        static void Level(List<ScanWord> line)
        {
            if (line.Count < 2) return;
            double top = line.Min(w => w.Y), height = line.Max(w => w.Y + w.Height) - top;
            if (height > line.Max(w => w.Height) * 1.6) return;
            foreach (var word in line) { word.Y = top; word.Height = height; }
        }
    }

    /// <summary>
    /// Single pages of a PDF read with Tesseract: to compare our text with the one it has, and to write a copy with ours where it is better. The counterpart of
    /// OcrService.Pages.cs and OcrService.Layer.cs of Windows; the rules and the checks are the common ones (<see cref="PdfNewLayer"/>).
    /// </summary>
    internal sealed class PdfPagesOcr
    {
        /// <summary>A page read with fewer good words than this may be lying on its side or upside down.</summary>
        const int FewWords = 10;

        static readonly IDictionary<string, string> SingleThread = new Dictionary<string, string> { ["OMP_THREAD_LIMIT"] = "1" };

        readonly string _languages;

        public PdfPagesOcr(string languages) { _languages = languages; }

        internal sealed class Reading
        {
            public TesseractPage Read;

            /// <summary>Quarter turns clockwise that make the displayed page read upright.</summary>
            public int Turns;

            /// <summary>Of the upright picture the words were found in.</summary>
            public int Width;
        }

        internal sealed class Compared
        {
            public PdfPageTexts Page;
            public string Picture;
            public int Turns;
        }

        /// <summary>Reads some pages again and puts our text beside the one the PDF has, without changing anything.</summary>
        /// <param name="pictures">Folder for a JPEG of each page.</param>
        public async Task<List<Compared>> CompareAsync(string path, int wanted, string pictures, Action<double, string> progress, CancellationToken ct)
        {
            var about = PdfPages.Inspect(path);
            if (about.NeedsPassword) throw new InvalidOperationException("está protegido con contraseña");
            var result = PdfTextComparison.PickPages(about.PageCount, wanted).Select(p => new Compared { Page = new PdfPageTexts { Page = p } }).ToList();
            if (result.Count == 0) return result;
            PdfPageText.Read(path, result.Select(r => r.Page.Page).ToList(), (i, text, scanned) => { result[i].Page.Current = text; result[i].Page.Scanned = scanned; }, ct);

            progress(0, "«" + Path.GetFileName(path) + "»: leyendo " + result.Count + (result.Count == 1 ? " página…" : " páginas…"));
            var stem = Path.Combine(pictures, Guid.NewGuid().ToString("N"));
            await ReadPagesAsync(path, result.Select(r => r.Page.Page).ToList(), async (page, reading, token) =>
            {
                var one = result.First(r => r.Page.Page == page);
                one.Page.Ours = reading.Read.Text;
                one.Turns = reading.Turns;
                one.Picture = stem + "-" + page + ".jpg";
                await DrawAsync(path, page, stem + "-" + page, new[] { "-jpeg", "-scale-to", "1600" }, token);
            }, ct);
            return result;
        }

        /// <summary>
        /// Writes a copy of a scanned PDF where the text of the pages that our OCR reads better is ours. The other pages, the pictures, the bookmarks and the notes
        /// stay. The copy is checked against the original; if anything is off, it is deleted and this throws.
        /// </summary>
        public async Task<NewTextLayer> MakeNewTextLayerAsync(string source, string target, Action<double, string> progress, CancellationToken ct)
        {
            SystemFonts.Use();
            PdfNewLayer.EnsureCanChange(source);
            var hash = FileHash.Of(source);
            var done = false;
            try
            {
                var name = Path.GetFileName(source);
                progress(0, "«" + name + "»: leyendo el texto que tiene…");
                var pages = Enumerable.Range(1, PdfPages.Inspect(source).PageCount).Select(p => new PdfPageTexts { Page = p }).ToList();
                PdfPageText.Read(source, pages.Select(p => p.Page).ToList(), (i, text, scanned) => { pages[i].Current = text; pages[i].Scanned = scanned; }, ct);

                var readings = new Reading[pages.Count];
                var read = 0;
                progress(0, "«" + name + "»: 0 de " + pages.Count + " páginas leídas");
                await ReadPagesAsync(source, pages.Select(p => p.Page).ToList(), (page, reading, _) =>
                {
                    readings[page - 1] = reading;
                    pages[page - 1].Ours = reading.Read.Text;
                    var now = Interlocked.Increment(ref read);
                    progress(0.8 * now / pages.Count, "«" + name + "»: " + now + " de " + pages.Count + " páginas leídas");
                    return Task.CompletedTask;
                }, ct);

                progress(0.8, "«" + name + "»: escribiendo el PDF nuevo…");
                var changed = WriteLayer(source, target, pages, readings, out var extras, ct);

                progress(0.85, "«" + name + "»: comprobando el PDF nuevo…");
                PdfNewLayer.CheckContents(target, pages, changed, extras, ct);
                await CheckLookAsync(source, target, changed, ct);

                var result = NewTextLayer.Of(pages, changed);
                result.SourceHash = hash;
                done = true;
                return result;
            }
            finally { if (!done && File.Exists(target)) File.Delete(target); }
        }

        static HashSet<int> WriteLayer(string source, string target, List<PdfPageTexts> pages, Reading[] readings, out string extras, CancellationToken ct)
        {
            var changed = new HashSet<int>();
            var reasons = new HashSet<string>();
            PdfDocument document;
            try { document = PdfReader.Open(source, PdfDocumentOpenMode.Modify); }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { throw new InvalidOperationException("no se puede modificar (¿está dañado?): " + ex.Message); }
            using (document)
            {
                if (document.PageCount != pages.Count) throw new InvalidOperationException("no se leen bien todas sus páginas");
                extras = PdfNewLayer.Extras(document);
                foreach (var page in pages)
                {
                    ct.ThrowIfCancellationRequested();
                    var reading = readings[page.Page - 1];
                    if (reading.Read.Words.Count == 0 || !PdfNewLayer.TakeOurs(page)) continue;
                    var stored = document.Pages[page.Page - 1];
                    if (PdfNewLayer.RemoveOld(stored, page.Current) is string reason) { reasons.Add(reason); continue; }

                    // The page is not turned: only its text changes. The words go as they are read
                    var rotate = (((stored.Rotate + 90 * reading.Turns) % 360) + 360) % 360;
                    var seen = PdfNewLayer.SeenBox(stored);
                    double width = seen.Width, height = seen.Height;
                    using (var gfx = XGraphics.FromPdfPage(stored, XGraphicsPdfPageOptions.Prepend))
                        HiddenText.Draw(gfx, reading.Read.Words, (rotate == 90 || rotate == 270 ? height : width) / reading.Width, rotate, width, height, seen.X1, seen.Y2);
                    changed.Add(page.Page);
                }
                if (changed.Count == 0) throw new InvalidOperationException(PdfNewLayer.NothingChanged(reasons));
                PdfPages.DropOddInfoEntries(document);
                document.Save(target);
            }
            return changed;
        }

        static async Task CheckLookAsync(string source, string target, ICollection<int> changed, CancellationToken ct)
        {
            await InWorkFolderAsync(work => Parallel.ForEachAsync(changed, Several(ct), async (page, token) =>
            {
                var how = new[] { "-scale-to-x", "700", "-scale-to-y", "-1" };
                string a = Path.Combine(work, "a" + page), b = Path.Combine(work, "b" + page);
                await DrawAsync(source, page, a, how, token);
                await DrawAsync(target, page, b, how, token);
                Pixmap was = Pixmap.Load(a + ".ppm"), now = Pixmap.Load(b + ".ppm");
                File.Delete(a + ".ppm");
                File.Delete(b + ".ppm");
                var different = was.Width == now.Width && was.Height == now.Height ? PdfNewLayer.Different(was.Data, now.Data, was.Width, was.Height) : 1;
                if (different <= PdfNewLayer.SameLook) return;
                PlatformServices.Log.Info("Capa de texto: página " + page + " de " + source + ", distinta en un " + (different * 100).ToString("0.000") + " %");
                throw new InvalidOperationException("la página " + page + " no se veía igual");
            }));
        }

        // ---- Reading ----

        // Half of the cores, as the OCR of a whole file: each Tesseract uses one
        static ParallelOptions Several(CancellationToken ct) => new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2), CancellationToken = ct };

        async Task ReadPagesAsync(string path, IReadOnlyList<int> pages, Func<int, Reading, CancellationToken, Task> read, CancellationToken ct)
        {
            var sides = await SidesAsync(path, pages.Max(), ct);
            await InWorkFolderAsync(work => Parallel.ForEachAsync(pages, Several(ct), async (page, token) =>
            {
                var picture = Path.Combine(work, "p" + page);
                await DrawAsync(path, page, picture, new[] { "-gray", "-scale-to", sides[page - 1].ToString(CultureInfo.InvariantCulture) }, token);
                Reading reading;
                try { reading = await ReadUprightAsync(picture + ".pgm", token); }
                finally { File.Delete(picture + ".pgm"); }
                await read(page, reading, token);
            }));
        }

        /// <summary>The longest side to draw each page with: 300 dpi, within what Tesseract reads well and fast.</summary>
        static async Task<int[]> SidesAsync(string path, int count, CancellationToken ct)
        {
            const int usual = 3500, least = 2500, most = 5000, narrowest = 1000;
            var run = await Tools.RunAsync("pdfinfo", new[] { "-f", "1", "-l", count.ToString(CultureInfo.InvariantCulture), path }, TimeSpan.FromMinutes(2), ct);
            var sides = Enumerable.Repeat(usual, count).ToArray();
            foreach (Match m in Regex.Matches(run.Output ?? "", @"^Page\s+(\d+) size:\s+([\d.]+) x ([\d.]+) pts", RegexOptions.Multiline))
            {
                var page = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                double x = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), y = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                if (page < 1 || page > count || x <= 0 || y <= 0) continue;
                double longest = Math.Max(x, y), side = Math.Clamp(longest / 72 * 300, least, most);
                sides[page - 1] = (int)Math.Min(12000, Math.Max(side, narrowest * longest / Math.Min(x, y))); // a till receipt is long and narrow
            }
            return sides;
        }

        async Task<Reading> ReadUprightAsync(string picture, CancellationToken ct)
        {
            var map = Pixmap.Load(picture);
            var first = new Reading { Read = await ReadAsync(picture, ct), Width = map.Width };
            if (first.Read.Confident >= FewWords && first.Read.Confident * 2 >= first.Read.Words.Count) return first;

            var osd = await Tools.RunAsync("tesseract", new[] { picture, "stdout", "--psm", "0" }, TimeSpan.FromMinutes(2), ct, SingleThread);
            var rotate = Regex.Match(osd.Output ?? "", @"Rotate:\s*(\d+)");
            var confidence = Regex.Match(osd.Output ?? "", @"Orientation confidence:\s*([\d.]+)");
            if (!osd.Ok || !rotate.Success || !confidence.Success || double.Parse(confidence.Groups[1].Value, CultureInfo.InvariantCulture) < ScanPdfBuilder.OsdConfidence) return first;
            var turns = int.Parse(rotate.Groups[1].Value, CultureInfo.InvariantCulture) / 90 % 4;
            if (turns == 0) return first;

            var turned = map.Turned(turns);
            var file = picture + ".turned.pgm";
            turned.Save(file);
            try
            {
                var again = new Reading { Read = await ReadAsync(file, ct), Width = turned.Width, Turns = turns };
                return again.Read.Confident > first.Read.Confident ? again : first;
            }
            finally { File.Delete(file); }
        }

        async Task<TesseractPage> ReadAsync(string picture, CancellationToken ct)
        {
            var run = await Tools.RunAsync("tesseract", new[] { picture, "stdout", "-l", _languages, "tsv" }, TimeSpan.FromMinutes(5), ct, SingleThread);
            if (!run.Ok) throw new InvalidOperationException("tesseract: " + FirstLine(run.Error));
            return TesseractPage.Of(run.Output);
        }

        /// <summary>One page as it is displayed, in the file <paramref name="output"/> plus the extension of its format.</summary>
        static async Task DrawAsync(string pdf, int page, string output, IEnumerable<string> how, CancellationToken ct)
        {
            var number = page.ToString(CultureInfo.InvariantCulture);
            var run = await Tools.RunAsync("pdftoppm", new[] { "-f", number, "-l", number, "-singlefile", "-cropbox" }.Concat(how).Append(pdf).Append(output), TimeSpan.FromMinutes(3), ct);
            if (!run.Ok) throw new InvalidOperationException("no se pudo dibujar la página " + page + ": " + FirstLine(run.Error));
        }

        static async Task InWorkFolderAsync(Func<string, Task> work)
        {
            var folder = Path.Combine(Path.GetTempPath(), "scrinium-pages-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try { await work(folder); }
            finally { try { Directory.Delete(folder, true); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { } }
        }

        static string FirstLine(string text) => (text ?? "").Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "falló sin mensaje";

        /// <summary>The binary PGM and PPM that pdftoppm writes and Tesseract reads.</summary>
        internal sealed class Pixmap
        {
            public int Width, Height, Channels;
            public byte[] Data;

            public static Pixmap Load(string file)
            {
                var bytes = File.ReadAllBytes(file);
                var at = 0;
                string Word()
                {
                    while (bytes[at] <= ' ') at++;
                    var start = at;
                    while (bytes[at] > ' ') at++;
                    return Encoding.ASCII.GetString(bytes, start, at - start);
                }
                var kind = Word();
                if (kind != "P5" && kind != "P6") throw new InvalidDataException("imagen de página desconocida");
                var map = new Pixmap { Channels = kind == "P6" ? 3 : 1, Width = int.Parse(Word(), CultureInfo.InvariantCulture), Height = int.Parse(Word(), CultureInfo.InvariantCulture) };
                Word(); // 255
                map.Data = bytes.AsSpan(at + 1, map.Width * map.Height * map.Channels).ToArray();
                return map;
            }

            /// <summary>A grey picture turned clockwise.</summary>
            public Pixmap Turned(int quarters)
            {
                var result = quarters == 2 ? new Pixmap { Width = Width, Height = Height, Channels = 1 } : new Pixmap { Width = Height, Height = Width, Channels = 1 };
                result.Data = new byte[Data.Length];
                for (int y = 0, i = 0; y < Height; y++)
                    for (var x = 0; x < Width; x++, i++)
                    {
                        var (column, row) = quarters switch { 1 => (Height - 1 - y, x), 2 => (Width - 1 - x, Height - 1 - y), _ => (y, Width - 1 - x) };
                        result.Data[row * result.Width + column] = Data[i];
                    }
                return result;
            }

            public void Save(string file)
            {
                using var stream = File.Create(file);
                stream.Write(Encoding.ASCII.GetBytes("P5\n" + Width + " " + Height + "\n255\n"));
                stream.Write(Data);
            }
        }
    }
}
