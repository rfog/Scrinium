using System.Text.RegularExpressions;
using Scrinium.Ai;
using Scrinium.Search.Extraction;

namespace Scrinium.Feeds;

public sealed class PdfTranslationOutcome
{
    /// <summary>The translated PDF is in its place.</summary>
    public bool Done { get; set; }
    /// <summary>This PDF cannot be rewritten (a scan without OCR, protected, damaged): its text can still be translated apart. <see cref="Status"/> says why.</summary>
    public bool NotRewritable { get; set; }
    public string Status { get; set; }
}

/// <summary>
/// Translates a PDF, also a scanned one with the hidden text of an OCR, to Spanish keeping its pages: pictures, columns, colours, bold and italics (<see cref="PdfRewriter"/>). Each paragraph is a segment;
/// where the letter changes inside one it carries marks ⟦n⟧, and one whose marks the model loses is asked again without them.
/// </summary>
public static class PdfTranslator
{
    static readonly Regex Marks = new(@"⟦\d+⟧", RegexOptions.Compiled);
    static readonly Regex Words = new(@"\p{L}{2,}", RegexOptions.Compiled);
    static readonly Regex Address = new(@"^\S*(?:@|://|www\.)\S*$", RegexOptions.Compiled);

    public static bool Handles(string path) => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    /// <param name="target">Written only when it is finished.</param>
    public static async Task<PdfTranslationOutcome> TranslateAsync(
        ILlmClient client, string model, string template, double temperature, string source, string target, CancellationToken ct,
        Action<string> progress = null, Action<string> log = null, string resumeFolder = null)
    {
        PdfRewriter pdf;
        try
        {
            progress?.Invoke("Leyendo las páginas…");
            pdf = await Task.Run(() => PdfRewriter.Read(source, ct, page => progress?.Invoke("Buscando el texto en la imagen de la página " + page + "…")), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            // PDFsharp and PdfPig have an exception for each kind of damage and of protection
            return Unfit("no se puede reescribir este PDF (" + ex.Message + ")", log);
        }
        if (!pdf.CanChange) return Unfit(pdf.HiddenLetters > 0 ? "sus páginas son imágenes y no se ha podido encontrar en ellas el texto del OCR" : "sus páginas son imágenes sin texto; pasa antes «OCR a PDF»", log);
        if (pdf.LockedPages * 2 > pdf.Pages) return Unfit("no se entiende cómo está escrito el texto de " + pdf.LockedPages + " de sus " + pdf.Pages + " páginas", log);
        log?.Invoke("Traducir PDF: " + pdf.Pages + " páginas, " + pdf.Segments.Count + " párrafos" + (pdf.ScannedPages > 0 ? ", " + pdf.ScannedPages + " páginas escaneadas" : "") + (pdf.LockedPages > 0 ? ", " + pdf.LockedPages + " páginas que no se pueden cambiar." : "."));

        // A running head is the same in every page: once is enough
        var texts = pdf.Segments.Where(ToTranslate).Distinct().ToList();
        if (texts.Sum(t => t.Length) < 80) return new PdfTranslationOutcome { Status = "Hay muy poco texto para traducir." };
        var run = await FeedTranslator.TranslateSegmentsAsync(client, model, template, temperature, texts, ct, progress, log, resumeFolder).ConfigureAwait(false);
        if (run.Translated == null) return new PdfTranslationOutcome { Status = run.Failure };

        var known = new Dictionary<string, string>();
        for (var i = 0; i < texts.Count; i++) if (!string.IsNullOrWhiteSpace(run.Translated[i])) known[texts[i]] = Tidy(run.Translated[i]);

        var untranslated = run.Untranslated;
        var lost = texts.Where(t => !known.ContainsKey(t) && Marks.IsMatch(t)).ToList();
        if (lost.Count > 0)
        {
            log?.Invoke("Traducir PDF: " + lost.Count + " párrafos sin sus negritas o cursivas; se piden otra vez sin ellas.");
            var plain = lost.ConvertAll(t => Marks.Replace(t, ""));
            var again = await FeedTranslator.TranslateSegmentsAsync(client, model, template, temperature, plain, ct, progress, log, resumeFolder, run.Language).ConfigureAwait(false);
            for (var i = 0; again.Translated != null && i < lost.Count; i++)
                if (!string.IsNullOrWhiteSpace(again.Translated[i])) { known[lost[i]] = Tidy(again.Translated[i]); untranslated--; }
        }

        progress?.Invoke("Escribiendo el PDF…");
        var partial = target + ".tmp";
        PdfRewriter.Outcome written;
        try
        {
            var note = "Traducido del " + run.Language.Trim().ToLowerInvariant() + " con " + run.Provider;
            written = await Task.Run(() => pdf.Write(partial, pdf.Segments.Select(s => known.GetValueOrDefault(s)).ToList(), note, ct), ct).ConfigureAwait(false);
            if (written.Changed == 0) return Unfit("no se ha podido cambiar el texto de ninguna página", log);
            File.Move(partial, target);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { return Unfit("no se pudo escribir el PDF (" + ex.Message + ")", log); }
        finally { try { File.Delete(partial); } catch (IOException) { } }

        var status = "Traducido del " + run.Language + " con " + run.Provider + ", con su formato.";
        if (untranslated > 0) status += " " + untranslated + " fragmento(s) se han quedado sin traducir del todo.";
        if (written.Kept > 0) status += " " + written.Kept + " no se pudieron cambiar.";
        if (pdf.LockedPages > 0) status += " " + pdf.LockedPages + " página(s) se han dejado como estaban.";
        if (written.Small > 0) log?.Invoke("Traducir PDF: " + written.Small + " textos con la letra a menos de tres cuartos de la original.");
        return new PdfTranslationOutcome { Done = true, Status = status };
    }

    static PdfTranslationOutcome Unfit(string why, Action<string> log)
    {
        log?.Invoke("Traducir PDF con su formato: " + why + ".");
        return new PdfTranslationOutcome { NotRewritable = true, Status = why };
    }

    static bool ToTranslate(string segment) { var text = Marks.Replace(segment, "").Trim(); return Words.IsMatch(text) && !Address.IsMatch(text); }

    static readonly Regex AfterOpening = new(@"(?<=[«¿¡(])[\s\u00A0\u202F]+", RegexOptions.Compiled);
    static readonly Regex BeforeClosing = new(@"[\s\u00A0\u202F]+(?=[»;:!?,.)](?:\W|$))", RegexOptions.Compiled);

    /// <summary>French sets those signs apart, and a line could begin with one.</summary>
    internal static string Tidy(string text) => BeforeClosing.Replace(AfterOpening.Replace(text.Trim(), ""), "");
}
