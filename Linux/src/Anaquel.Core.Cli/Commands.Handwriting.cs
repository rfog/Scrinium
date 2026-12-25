using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Ai;
using Scrinium.Search;
using Scrinium.Search.Extraction;

namespace Anaquel.Core.Cli
{
    internal static partial class Commands
    {
        /// <summary>
        /// «handwriting FICHERO… [--yes] | --check FICHERO…»: transcribes PDFs or images written by hand (see <see cref="HandwritingReader"/>) to a note in the Inbox, and the
        /// document is then found by what it says. --check says which model would do it, and what to ask before pages leave for the cloud; without --yes they do not.
        /// </summary>
        public static async Task<int> HandwritingAsync(Env env, Options o, CancellationToken ct)
        {
            var files = o.Words.Select(Path.GetFullPath).ToList();
            if (files.Count == 0) { Console.Error.WriteLine("Uso: handwriting FICHERO… [--yes] (PDF o imágenes escritos a mano)"); return 2; }
            foreach (var file in files)
                if (!File.Exists(file) || !IsPdfFile(file) && !TesseractOcr.IsImage(file)) { Console.Error.WriteLine("No es un PDF ni una imagen: " + file); return 2; }

            var own = AiSettings.Load(env);
            var settings = new Scrinium.Core.AiSettings
            {
                Provider = own.Provider, LmStudioUrl = own.LmStudioUrl, LmStudioModel = own.LmStudioModel, GeminiModel = own.GeminiModel, ClaudeModel = own.ClaudeModel,
                TaskModels = own.TaskModels, LmStudioNativeApi = own.LmStudioNativeApi, LmStudioProfiles = own.LmStudioProfiles,
            };
            var secrets = new SecretStore(env);
            var keys = new Dictionary<string, string>();
            foreach (var provider in new[] { LlmClientFactory.LmStudio, LlmClientFactory.Gemini, LlmClientFactory.Claude }) keys[provider] = await secrets.GetAsync(SecretStore.NameFor(provider), ct);
            var problems = new List<string>();
            var model = HandwritingReader.ModelFor(settings, provider => keys[provider], problems);
            if (model == null)
            {
                if (o.Has("check")) return PrintJson(new { ok = false, error = string.Join(" ", problems) });
                Console.Error.WriteLine(string.Join(" ", problems));
                return 1;
            }

            if (files.Any(IsPdfFile) && !Tools.Exists("pdftoppm"))
            {
                const string missing = "Falta «pdftoppm» (Arch: pacman -S poppler).";
                if (o.Has("check")) return PrintJson(new { ok = false, error = missing });
                Console.Error.WriteLine(missing);
                return 2;
            }
            var pages = files.ToDictionary(f => f, f => IsPdfFile(f) ? PdfPages.Inspect(f).PageCount : 1);
            var question = model.IsCloud ? HandwritingReader.CloudQuestion(model, files.Count, pages.Values.Sum()) : "";
            if (o.Has("check")) return PrintJson(new { ok = true, model = model.Label, question });
            if (model.IsCloud && !o.Has("yes")) { Console.Error.WriteLine(question + "\nRepite la orden con --yes para enviarlas."); return 2; }

            var failed = 0;
            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                try
                {
                    var hash = HandwritingStore.HashOf(file);
                    var result = await HandwritingReader.ReadAsync(model, pages[file], (page, token) => DrawPageAsync(file, page, token),
                        new Progress<string>(m => Console.Error.WriteLine("«" + name + "» con " + model.Label + ": " + m)), ct);
                    if (result.PlainText.Length == 0) throw new InvalidOperationException("no se ha leído nada");

                    // A reading cut short does not take the place of a whole one
                    if (result.Read == result.Total || ExtractionServices.Handwriting.TextFor(hash) == null) ExtractionServices.Handwriting.Write(hash, result.PlainText);

                    Directory.CreateDirectory(env.InboxPath);
                    var title = Path.GetFileNameWithoutExtension(file);
                    var target = UniquePath(env.InboxPath, FileNames.Sanitize(title) + " - manuscrito", ".md");
                    var id = Relations.IdOf(env, file);
                    await File.WriteAllTextAsync(target, HandwritingReader.Note(title, result, model, page => id == null ? "" : DocLinks.Compose(id, page), DateTime.Now), new UTF8Encoding(false), ct);
                    Relate(env, target, file, "manuscrito");
                    Console.WriteLine("Guardado en el Inbox: " + target);
                    if (result.Read < result.Total) { failed++; Console.Error.WriteLine(name + ": faltan " + (result.Total - result.Read) + " página(s) (" + result.Problem + ")"); }
                    await ReindexAfterTransferAsync(env, new[] { new TransferItem { From = file, To = file } }, false, ct, Say);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException)) { failed++; Console.Error.WriteLine(name + ": " + ex.Message); }
            }
            return failed > 0 ? 1 : 0;
        }

        static bool IsPdfFile(string path) => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

        /// <summary>A page as JPEG: poppler for a PDF, ImageMagick for a picture (without it, the picture goes as it is, if it is one the models take).</summary>
        static async Task<byte[]> DrawPageAsync(string file, int page, CancellationToken ct)
        {
            var side = HandwritingReader.PageSide.ToString();
            var output = Path.Combine(Path.GetTempPath(), "scrinium-" + Guid.NewGuid().ToString("N"));
            try
            {
                if (IsPdfFile(file))
                {
                    var drawn = await Tools.RunAsync("pdftoppm", new List<string> { "-jpeg", "-f", page.ToString(), "-l", page.ToString(), "-scale-to", side, "-singlefile", file, output }, TimeSpan.FromMinutes(2), ct);
                    if (!drawn.Ok) throw new InvalidOperationException("pdftoppm: " + FirstLineOf(drawn.Error));
                }
                else if (Tools.Exists("magick"))
                {
                    var shrunk = await Tools.RunAsync("magick", new List<string> { file + "[0]", "-auto-orient", "-background", "white", "-flatten", "-resize", side + "x" + side + ">", "-quality", "88", output + ".jpg" }, TimeSpan.FromMinutes(2), ct);
                    if (!shrunk.Ok) throw new InvalidOperationException("magick: " + FirstLineOf(shrunk.Error));
                }
                else if (new[] { ".jpg", ".jpeg", ".png" }.Contains(Path.GetExtension(file).ToLowerInvariant()) && new FileInfo(file).Length < 4_000_000) return await File.ReadAllBytesAsync(file, ct);
                else throw new InvalidOperationException("hace falta ImageMagick («magick») para esta imagen");
                return await File.ReadAllBytesAsync(output + ".jpg", ct);
            }
            finally { if (File.Exists(output + ".jpg")) File.Delete(output + ".jpg"); }
        }
    }
}
