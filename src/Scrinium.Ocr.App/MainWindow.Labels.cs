using Scrinium.Ocr;

namespace Scrinium.Ocr.App;

/// <summary>Title, author and index of the new PDF.</summary>
internal sealed partial class MainWindow
{
    void InitializeLabels()
    {
        TitleBox.TextChanged += (_, _) => Label(project => project.Title = TitleBox.Text ?? "", project => project.Title, TitleBox.Text);
        AuthorBox.TextChanged += (_, _) => Label(project => project.Author = AuthorBox.Text ?? "", project => project.Author, AuthorBox.Text);
        IndexButton.Click += async (_, _) => await OpenIndexAsync();
    }

    void Label(Action<OcrProject> set, Func<OcrProject, string> get, string text)
    {
        if (_process?.Project is not { } project || get(project) == (text ?? "")) return;
        set(project);
        _unsaved = true;
    }

    /// <summary>Those the PDF has; else what its name says.</summary>
    /// <param name="chosen">They were seen another day, and one that is empty was left so.</param>
    void FindLabels(OcrProject project, bool chosen)
    {
        var (title, author) = PdfLabels.FromName(DocumentName());
        if (!chosen && string.IsNullOrEmpty(project.Title)) (project.Title, project.Author) = (title, string.IsNullOrEmpty(project.Author) ? author : project.Author);
        project.Title ??= "";
        project.Author ??= "";
        (TitleBox.Text, AuthorBox.Text) = (project.Title, project.Author);
    }

    /// <summary>Of the file, or of the folder of the images.</summary>
    string DocumentName() => _archivePath != null ? Path.GetFileNameWithoutExtension(_archivePath) : _files.Count == 1 ? Path.GetFileNameWithoutExtension(_files[0]) : Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(_files[0])));

    void ShowIndex()
    {
        if (_process?.Project is not { } project) return;
        LabelsPanel.IsVisible = _scope == Scope.Document;
        IndexButton.IsEnabled = project.IsPrepared;
        IndexText.Text = project.Chapters switch
        {
            { Count: 1 } => "1 entrada.",
            { Count: > 1 } many => many.Count + " entradas.",
            { Count: 0 } when project.Bookmarks > 0 => "Sin los marcadores que tenía el PDF.",
            _ => project.Bookmarks > 0 ? "Se conservan los marcadores que tiene el PDF (" + project.Bookmarks + ")." : project.IsPrepared ? "Sin índice." : "Sin índice. Prepara el documento para buscar los capítulos.",
        };
    }

    async Task OpenIndexAsync()
    {
        if (_process is not { } process || _work != null) return;
        var project = process.Project;
        List<IndexRow> Found() => project.FindChapters().ConvertAll(RowOf);
        IndexRow RowOf(Chapter chapter) => new(project.WhereIs(chapter.Page), chapter.Title, chapter.Level);
        var window = new IndexWindow(project.Chapters is { Count: > 0 } had ? had.ConvertAll(RowOf) : Found(), Found, () => _current, _items.Count, project.Bookmarks, page => GoTo(project.PlaceOf(page)));
        if (await window.AskAsync(this) is not { } rows) return;
        project.Chapters = rows.Count == 0 && project.Bookmarks == 0 ? null : rows.ConvertAll(r => new Chapter(project.Unjoined(r.Page), r.Title, r.Level));
        _unsaved = true;
        ShowIndex();
    }
}
