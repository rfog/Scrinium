using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using Scrinium.Core;
using Scrinium.Search;
using PdfPages = Scrinium.Search.PdfPages;

namespace Scrinium.Ocr;

/// <summary>What a PDF says of itself: its title, its author and its bookmarks.</summary>
internal static class PdfLabels
{
    /// <returns>Empty, never null, what it does not have.</returns>
    public static (string Title, string Author, int Bookmarks) Read(PdfDocument document)
    {
        try
        {
            PdfPages.DropOddInfoEntries(document);
            return ((document.Info.Title ?? "").Trim(), (document.Info.Author ?? "").Trim(), Count(document.Internals.Catalog.Elements.GetDictionary("/Outlines")?.Elements.GetDictionary("/First"), 0));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return ("", "", 0); } // broken entries, which stop nothing else
    }

    static int Count(PdfDictionary first, int depth)
    {
        var count = 0;
        for (var item = first; item != null && count < 10_000; item = item.Elements.GetDictionary("/Next"))
            count += 1 + (depth > 8 ? 0 : Count(item.Elements.GetDictionary("/First"), depth + 1));
        return count;
    }

    /// <summary>Puts what the project says, if it says anything else than what the file already has.</summary>
    /// <param name="order">The page of the project in each one of the PDF.</param>
    public static void Write(string path, OcrProject project, IReadOnlyList<int> order)
    {
        if (project.Title == null && project.Author == null && project.Chapters == null) return;
        var made = path + ".labels";
        try
        {
            using (var document = PdfReader.Open(path, PdfDocumentOpenMode.Modify))
            {
                var (title, author, bookmarks) = Read(document);
                bool named = project.Title != null && project.Title.Trim() != title, signed = project.Author != null && project.Author.Trim() != author, listed = project.Chapters is { } wanted && (wanted.Count > 0 || bookmarks > 0);
                if (!named && !signed && !listed) return;
                if (named) document.Info.Title = project.Title.Trim();
                if (signed) document.Info.Author = project.Author.Trim();
                // It says them too, and many programs believe it before the others
                if (named || signed) document.Internals.Catalog.Elements.Remove("/Metadata");
                if (listed) PutBookmarks(document, Placed(project, order));
                document.Save(made);
            }
            File.Move(made, path, overwrite: true);
        }
        finally { try { if (File.Exists(made)) File.Delete(made); } catch (IOException) { } }
    }

    /// <summary>In the order of the pages. One whose page was left out leads to the next that is there.</summary>
    static List<(string Title, int Level, int Page)> Placed(OcrProject project, IReadOnlyList<int> order) =>
        project.Chapters.Where(c => !string.IsNullOrWhiteSpace(c.Title)).Select(c => (Title: c.Title.Trim(), c.Level, Place: project.WhereIs(c.Page))).Where(c => c.Place >= 0)
            .Select(c => (c.Title, c.Level, Page: order.Select((page, at) => (page, at)).Where(o => o.page >= c.Place).Select(o => o.at).DefaultIfEmpty(-1).First()))
            .Where(c => c.Page >= 0).OrderBy(c => c.Page).ToList();

    /// <summary>Built by hand: PdfDocument.Outlines fails with some documents (<see cref="Search.Scan.ScannedPdf"/>).</summary>
    static void PutBookmarks(PdfDocument document, List<(string Title, int Level, int Page)> chapters)
    {
        var catalog = document.Internals.Catalog.Elements;
        catalog.Remove("/Outlines");
        if (chapters.Count == 0) { catalog.Remove("/PageMode"); return; }
        PdfDictionary New() { var made = new PdfDictionary(document); document.Internals.AddObject(made); return made; }
        var root = New();
        root.Elements.SetName("/Type", "/Outlines");
        var inside = new Dictionary<PdfDictionary, List<PdfDictionary>> { [root] = new() };
        PdfDictionary parent = null;
        foreach (var (title, level, page) in chapters)
        {
            var item = New();
            var under = level > 0 && parent != null ? parent : root;
            item.Elements["/Title"] = new PdfString(title, PdfStringEncoding.Unicode);
            item.Elements["/Parent"] = under.Reference;
            item.Elements["/Dest"] = new PdfArray(document, document.Pages[page].Reference, new PdfName("/Fit"));
            inside[under].Add(item);
            inside[item] = new();
            if (level == 0) parent = item;
        }
        foreach (var (item, children) in inside)
        {
            if (children.Count == 0) continue;
            (item.Elements["/First"], item.Elements["/Last"]) = (children[0].Reference, children[^1].Reference);
            item.Elements.SetInteger("/Count", item == root ? chapters.Count : children.Count);
            for (var i = 1; i < children.Count; i++) (children[i].Elements["/Prev"], children[i - 1].Elements["/Next"]) = (children[i - 1].Reference, children[i].Reference);
        }
        catalog["/Outlines"] = root.Reference;
        catalog.SetName("/PageMode", "/UseOutlines"); // the reader opens with the index on view
    }

    /// <summary>«Rochet, Arantxa - Jaulas de aire» is author and title; what begins with a number is not an author.</summary>
    public static (string Title, string Author) FromName(string name)
    {
        name = name.Trim();
        if (name.EndsWith(" - OCR", StringComparison.OrdinalIgnoreCase)) name = name[..^6].Trim();
        var cut = name.IndexOf(" - ", StringComparison.Ordinal);
        if (cut <= 0) return (name, "");
        string first = name[..cut].Trim(), rest = name[(cut + 3)..].Trim();
        return char.IsDigit(first[0]) ? (rest, "") : (rest, first);
    }
}
