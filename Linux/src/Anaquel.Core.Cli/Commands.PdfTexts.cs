using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Core;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;

namespace Anaquel.Core.Cli
{
    internal static partial class Commands
    {
        // ---- pdf-texts ----

        const int PdfPagesToCheck = 5;

        /// <summary>One PDF of the list, as the shell got it and gives it back. The ticks are text: a JSON number of Qt cannot hold them.</summary>
        sealed class PdfTextRef
        {
            public string Root { get; set; } = "";
            public string Relative { get; set; } = "";
            public long Size { get; set; }
            public string Ticks { get; set; } = "";

            public string FullPath => Path.Combine(Root, Relative);
        }

        /// <summary>The PDFs this program replaced, as they were.</summary>
        internal static OriginalsStore Originals(Env env) => new OriginalsStore(Path.Combine(env.DataDir, "Originales"));

        /// <summary>
        /// The PDFs with no text or a doubtful one, and what can be done with them (the window «Texto de los PDF» of Windows). With --json what takes long writes a line
        /// per file as it ends, so the window shows it and what was done is known if it is stopped; with --progress there are also «@progreso FRACCIÓN|TEXTO» lines.
        /// </summary>
        public static async Task<int> PdfTextsAsync(Env env, Options o, CancellationToken ct)
        {
            if (o.Has("originals")) return await PdfOriginalsAsync(env, o, ct);
            if (!new[] { "check", "accept", "unaccept", "reread", "replace" }.Any(o.Has)) return await ListPdfTextsAsync(env, o, ct);

            var files = PdfTextFiles(env, o, out var problem);
            if (files == null) { Console.Error.WriteLine(problem); return 2; }
            if (o.Has("accept") || o.Has("unaccept")) return AcceptPdfTexts(o, files, o.Has("accept"));
            if (o.Has("reread")) return await RereadPdfTextsAsync(env, o, files, ct);

            foreach (var tool in new[] { "tesseract", "pdftoppm", "pdfinfo" })
                if (!Tools.Exists(tool)) { Console.Error.WriteLine("Falta «" + tool + "» (Arch: pacman -S tesseract poppler)."); return 2; }
            var languages = await TesseractOcr.ResolveLanguagesAsync(ToTesseractLanguagesOr(o.Get("lang"), env), ct);
            if (languages.Length == 0) { Console.Error.WriteLine("Tesseract no tiene idiomas instalados (pacman -S tesseract-data-spa tesseract-data-eng)."); return 2; }
            var ocr = new PdfPagesOcr(languages);
            return o.Has("check") ? await CheckPdfTextsAsync(o, files, ocr, ct) : await ReplacePdfTextsAsync(env, o, files, ocr, ct);
        }

        // Several pages are read at once, and each says how it goes
        static readonly object PdfTextOutput = new object();

        static void PdfTextProgress(Options o, double fraction, string text)
        {
            lock (PdfTextOutput)
                if (o.Has("progress")) Console.WriteLine("@progreso " + fraction.ToString("0.000", CultureInfo.InvariantCulture) + "|" + text);
        }

        static void PdfTextLine(Options o, object json, string plain)
        {
            lock (PdfTextOutput)
                if (o.Has("json")) PrintJson(json); else if (plain != null) Console.WriteLine(plain);
        }

        static async Task<int> ListPdfTextsAsync(Env env, Options o, CancellationToken ct)
        {
            var timer = Stopwatch.StartNew();
            var sources = Selected(env, o, onlyWithIndex: true).Select(d => new NearDuplicateSource { Name = d.Name, BaseRoot = d.BaseRoot, IndexDirectory = env.DirectoryFor(d) }).ToList();
            if (sources.Count == 0) { Console.Error.WriteLine("Ninguna de esas bases tiene índice."); return 2; }

            var languages = Tools.Exists("tesseract") ? await TesseractOcr.ResolveLanguagesAsync(ConfiguredOcrLanguages(env), ct) : "";
            var own = new TesseractOcr(Path.Combine(env.DataDir, "ocr-cache"), false, languages, 0);
            var result = PdfTextReview.Find(sources, Path.Combine(env.DataDir, "pdftext-cache.bin"), own.IsIndexedText,
                (done, total) => PdfTextProgress(o, total == 0 ? 1 : done / (double)total, "Mirando el texto de los PDF: " + done.ToString("N0") + " de " + total.ToString("N0") + " documentos"), ct);

            if (o.Has("json"))
                return PrintJson(new
                {
                    pdfs = result.Pdfs, pending = result.Pending, seconds = Math.Round(timer.Elapsed.TotalSeconds),
                    suspects = result.Suspects.Select(s => new
                    {
                        index = s.IndexName, root = s.BaseRoot, relative = s.RelativePath, path = s.FullPath, size = s.Size, ticks = s.ModifiedTicks.ToString(CultureInfo.InvariantCulture),
                        kind = s.Kind.ToString(), words = s.Score.Words, wellFormed = s.Score.WellFormed, accepted = s.Accepted,
                    }).ToArray(),
                });

            string KindOf(PdfTextKind kind) => kind switch { PdfTextKind.NoText => "sin texto", PdfTextKind.Doubtful => "texto dudoso", PdfTextKind.Repeated => "letras repetidas", _ => "solo Scrinium" };
            foreach (var s in result.Suspects.Where(s => !s.Accepted)) Console.WriteLine(KindOf(s.Kind).PadRight(18) + "[" + s.IndexName + "] " + s.RelativePath + (s.Kind == PdfTextKind.Doubtful ? "   " + (s.Score.WellFormed * 100).ToString("0") + " % bien" : ""));
            int Of(PdfTextKind kind) => result.Suspects.Count(s => s.Kind == kind && !s.Accepted);
            Console.WriteLine(result.Pdfs + " PDF: " + Of(PdfTextKind.NoText) + " sin texto, " + Of(PdfTextKind.Doubtful) + " con texto dudoso, " + Of(PdfTextKind.OnlyInIndex) + " que solo lee Scrinium, "
                + Of(PdfTextKind.Repeated) + " con letras repetidas" + (result.Pending > 0 ? "; " + result.Pending + " aún sin indexar" : "") + ".");
            return 0;
        }

        /// <summary>The PDFs of --list or the ones written after the command; null when something is wrong with them.</summary>
        static List<PdfTextRef> PdfTextFiles(Env env, Options o, out string problem)
        {
            problem = null;
            // The rest of the program trusts the root, so only that of a base counts
            var bases = KnownBases(env).Select(d => d.BaseRoot).OrderByDescending(r => r.Length).ToList();
            var files = new List<PdfTextRef>();
            if (o.Has("list"))
            {
                if (!File.Exists(o.Get("list"))) { problem = "No existe la lista " + o.Get("list"); return null; }
                files = JsonSerializer.Deserialize<List<PdfTextRef>>(File.ReadAllText(o.Get("list")), JsonOut) ?? files;
            }
            foreach (var path in o.Words.Select(Path.GetFullPath))
            {
                var info = new FileInfo(path);
                if (!info.Exists) { problem = "No existe " + path; return null; }
                var root = bases.FirstOrDefault(b => FileOps.IsSameOrInside(path, b));
                if (root == null) { problem = "No está en ninguna base: " + path; return null; }
                files.Add(new PdfTextRef { Root = root, Relative = Path.GetRelativePath(root, path), Size = info.Length, Ticks = info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) });
            }
            var wrong = files.FirstOrDefault(f => !bases.Contains(f.Root) || !FileOps.IsSameOrInside(Path.GetFullPath(f.FullPath), f.Root));
            if (wrong != null) { problem = "No está en ninguna base: " + wrong.FullPath; return null; }
            if (files.Count == 0) { problem = "Faltan los PDF."; return null; }
            return files;
        }

        static int AcceptPdfTexts(Options o, List<PdfTextRef> files, bool accept)
        {
            foreach (var group in files.GroupBy(f => f.Root))
            {
                var accepted = PdfTextAccepted.Load(group.Key);
                foreach (var f in group) accepted.Set(new PdfTextSuspect { BaseRoot = f.Root, RelativePath = f.Relative, Size = f.Size, ModifiedTicks = long.Parse(f.Ticks, CultureInfo.InvariantCulture) }, accept);
                accepted.Save();
            }
            PdfTextLine(o, new { accepted = accept, count = files.Count }, files.Count + (accept ? " PDF aceptado(s): no volverán a salir mientras no cambien." : " PDF vuelven a la lista."));
            return 0;
        }

        static async Task<int> RereadPdfTextsAsync(Env env, Options o, List<PdfTextRef> files, CancellationToken ct)
        {
            await SetUpOcrAsync(env, new Options(), ct); // text recognised earlier counts, as in every update
            var indexer = new FolderIndexer(LinuxExtractors.Create());
            int read = 0, failed = 0, before = 0;
            foreach (var group in files.GroupBy(f => f.Root))
            {
                var definition = KnownBases(env).First(d => d.BaseRoot == group.Key);
                var start = before;
                var progress = new Progress<IndexProgress>(p => PdfTextProgress(o, (start + p.Processed) / (double)files.Count, "Leyendo de nuevo: " + (start + p.Processed) + " de " + files.Count));
                var result = await indexer.RereadAsync(definition.BaseRoot, env.DirectoryFor(definition), group.Select(f => f.Relative).ToList(), progress, ct);
                read += result.Updated;
                failed += result.Failures.Count;
                before += group.Count();
                foreach (var failure in result.Failures) Console.Error.WriteLine("Sin leer: " + failure);
            }
            PdfTextLine(o, new { read, failed }, read + " PDF leído(s) de nuevo" + (failed > 0 ? "; " + failed + " no se pudieron leer" : "") + ".");
            return 0;
        }

        static async Task<int> CheckPdfTextsAsync(Options o, List<PdfTextRef> files, PdfPagesOcr ocr, CancellationToken ct)
        {
            // The window gives a folder of its own and deletes it when it closes
            var pictures = o.Has("pictures") ? Path.GetFullPath(o.Get("pictures")) : Path.Combine(Path.GetTempPath(), "scrinium-pictures-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(pictures);
            var done = 0;
            try
            {
                foreach (var f in files)
                {
                    try
                    {
                        if (!File.Exists(f.FullPath)) throw new FileNotFoundException("ya no está en su sitio");
                        var pages = await ocr.CompareAsync(f.FullPath, PdfPagesToCheck, pictures, (part, m) => PdfTextProgress(o, (done + part) / files.Count, m), ct);
                        var verdict = PdfTextComparison.Of(pages.Select(p => p.Page).ToList());
                        PdfTextLine(o, new
                        {
                            path = f.FullPath, verdict = PdfTextComparison.Describe(verdict), better = verdict == PdfTextVerdict.OursBetter,
                            pages = pages.Select(p => new
                            {
                                page = p.Page.Page, verdict = p.Page.Verdict == null ? "casi sin texto, no cuenta" : PdfTextComparison.Describe(p.Page.Verdict.Value).ToLowerInvariant(),
                                current = p.Page.Current, currentTitle = TitleOf("El texto del PDF", p.Page.Current), ours = p.Page.Ours, oursTitle = TitleOf("Nuestro OCR", p.Page.Ours),
                                picture = p.Picture, turns = p.Turns,
                            }).ToArray(),
                        }, PdfTextComparison.Describe(verdict).PadRight(22) + f.FullPath + string.Concat(pages.Select(p => "\n    página " + p.Page.Page + ": " + TitleOf("PDF", p.Page.Current) + " | " + TitleOf("nuestro", p.Page.Ours))));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { PdfTextLine(o, new { path = f.FullPath, problem = ex.Message }, "No se pudo leer         " + f.FullPath + ": " + ex.Message); }
                    done++;
                }
            }
            finally { if (!o.Has("pictures")) Directory.Delete(pictures, true); }
            return 0;
        }

        static string CountOf(int n, string one, string many) => n.ToString("N0") + " " + (n == 1 ? one : many);
        static string QualityOf(TextScore score) => (score.WellFormed * 100).ToString("0") + " % bien";

        static string TitleOf(string title, string text)
        {
            var score = TextScore.Of(text);
            return title + (score.Words == 0 ? "" : " · " + CountOf(score.Words, "palabra", "palabras") + ", " + QualityOf(score));
        }

        static async Task<int> ReplacePdfTextsAsync(Env env, Options o, List<PdfTextRef> files, PdfPagesOcr ocr, CancellationToken ct)
        {
            var replaced = new List<string>();
            var done = 0;
            try
            {
                foreach (var f in files)
                {
                    try
                    {
                        var note = await ReplacePdfTextAsync(env, f, ocr, (part, m) => PdfTextProgress(o, (done + part) / files.Count, (files.Count > 1 ? "(" + (done + 1) + " de " + files.Count + ") " : "") + m), ct);
                        replaced.Add(f.FullPath);
                        PdfTextLine(o, new { path = f.FullPath, replaced = true, note }, "Reemplazado " + f.FullPath + ": " + note);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { PdfTextLine(o, new { path = f.FullPath, problem = ex.Message }, "Sin cambiar " + f.FullPath + ": " + ex.Message); }
                    done++;
                }
            }
            finally { await PdfsChangedAsync(env, o, replaced); }
            return 0;
        }

        static async Task<string> ReplacePdfTextAsync(Env env, PdfTextRef f, PdfPagesOcr ocr, Action<double, string> progress, CancellationToken ct)
        {
            var path = f.FullPath;
            if (!File.Exists(path)) throw new FileNotFoundException("ya no está en su sitio");
            // The new file would take the place of the link and leave the one it points to as it was
            if (new FileInfo(path).LinkTarget != null) throw new InvalidOperationException("es un enlace a otro fichero");
            // Beside the target, so that taking its place is one step; the name is one that sync clients and the Inbox leave alone
            var fresh = Path.Combine(Path.GetDirectoryName(path), "~" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                var layer = await ocr.MakeNewTextLayerAsync(path, fresh, progress, ct);
                ct.ThrowIfCancellationRequested();
                string Of(TextScore s) => s.Words == 0 ? "sin texto" : QualityOf(s) + ", " + CountOf(s.Words, "palabra", "palabras");
                var note = CountOf(layer.Changed, "página", "páginas") + " de " + layer.Pages + "; antes " + Of(layer.Before) + "; ahora " + Of(layer.After);
                ExtractionServices.Handwriting?.Carry(path, fresh);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(fresh, File.GetUnixFileMode(path));
                await KeepTagsAsync(path, fresh);
                Originals(env).Replace(path, fresh, layer.SourceHash, note);

                // Our text can be doubtful too (formulas, tables), but there is nothing better to offer: it does not come back to the list
                try
                {
                    var info = new FileInfo(path);
                    var accepted = PdfTextAccepted.Load(f.Root);
                    accepted.Set(new PdfTextSuspect { BaseRoot = f.Root, RelativePath = f.Relative, Size = info.Length, ModifiedTicks = info.LastWriteTimeUtc.Ticks }, true);
                    accepted.Save();
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Console.Error.WriteLine("No se pudo dar por aceptado «" + path + "»: " + ex.Message); }
                return note;
            }
            finally { if (File.Exists(fresh)) File.Delete(fresh); }
        }

        /// <summary>The tags, the rating and the comments of Dolphin live in extended attributes, which a new file would lose.</summary>
        static async Task KeepTagsAsync(string from, string to)
        {
            var run = await Tools.RunAsync("cp", new[] { "--attributes-only", "--preserve=xattr", "--", from, to }, TimeSpan.FromSeconds(30), CancellationToken.None);
            if (!run.Ok) Console.Error.WriteLine("No se copiaron las etiquetas de «" + from + "»: " + FirstLineOf(run.Error));
        }

        /// <summary>Changed in place by this program: «verify» must know, and the indexes read them again. It is finished although the command was stopped.</summary>
        static async Task PdfsChangedAsync(Env env, Options o, List<string> paths)
        {
            if (paths.Count == 0) return;
            PdfTextProgress(o, 1, "Actualizando el índice…");
            env.Journal.Note(paths.Select(p => new KeyValuePair<string, string>(p, p)), moved: false);
            await ReindexAfterTransferAsync(env, paths.Select(p => new TransferItem { From = p, To = p }), moved: false, CancellationToken.None, m => { if (!o.Has("json")) Say(m); });
        }

        // ---- the originals ----

        static async Task<int> PdfOriginalsAsync(Env env, Options o, CancellationToken ct)
        {
            var store = Originals(env);
            var all = store.List();
            var acting = o.Has("states") || o.Has("recover") || o.Has("delete");
            if (!acting)
            {
                if (o.Has("json"))
                    return PrintJson(new
                    {
                        folder = store.Folder,
                        originals = all.Select(f => new { file = f.File, original = store.FullPath(f), path = f.Path, replaced = f.Replaced.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture), size = f.Size, note = f.Note }).ToArray(),
                    });
                foreach (var f in all) Console.WriteLine(f.Replaced.ToString("g") + "  " + Size(f.Size).PadLeft(10) + "  " + f.File + "\n    " + (f.Path.Length == 0 ? "(no se sabe dónde estaba)" : f.Path) + (f.Note.Length > 0 ? "\n    " + f.Note : ""));
                Console.WriteLine(all.Count + " original(es), " + Size(all.Sum(f => f.Size)) + ", en " + store.Folder);
                return 0;
            }

            var names = o.Words.ToList();
            if (o.Has("list")) names.AddRange(JsonSerializer.Deserialize<List<string>>(File.ReadAllText(o.Get("list"))) ?? new List<string>());
            var chosen = all.Where(f => names.Contains(f.File)).ToList();
            if (chosen.Count == 0 || chosen.Count != names.Distinct().Count()) { Console.Error.WriteLine("Alguno de esos originales no está en " + store.Folder + "."); return 2; }

            if (o.Has("states"))
            {
                foreach (var f in chosen)
                {
                    ct.ThrowIfCancellationRequested();
                    var state = OriginalsStore.StateOf(f);
                    PdfTextLine(o, new { file = f.File, state = state.ToString() }, f.File + ": " + (state == OriginalState.Same ? "el actual es el que dejó Scrinium" : state == OriginalState.Changed ? "el actual se ha cambiado después" : "ya no hay ninguno en su sitio"));
                }
                return 0;
            }
            if (o.Has("delete"))
            {
                store.Delete(chosen);
                PdfTextLine(o, new { deleted = chosen.Count, freed = chosen.Sum(f => f.Size) }, chosen.Count + " original(es) eliminado(s): " + Size(chosen.Sum(f => f.Size)) + " libres.");
                return 0;
            }

            var recovered = new List<string>();
            try
            {
                foreach (var f in chosen)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        string left = null;
                        store.Recover(f, aside =>
                        {
                            KeepTagsAsync(aside, f.Path).GetAwaiter().GetResult();
                            if (!TrashQuietlyAsync(aside, CancellationToken.None).GetAwaiter().GetResult()) left = aside;
                        });
                        recovered.Add(f.Path);
                        var warning = left == null ? "" : "el que había queda al lado, como «" + Path.GetFileName(left) + "»";
                        PdfTextLine(o, new { file = f.File, path = f.Path, recovered = true, warning }, "Recuperado " + f.Path + (left == null ? "" : "; " + warning));
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException)
                    { PdfTextLine(o, new { file = f.File, path = f.Path, problem = ex.Message }, "No se recuperó " + f.File + ": " + ex.Message); }
                }
            }
            finally { await PdfsChangedAsync(env, o, recovered); }
            return 0;
        }
    }
}
