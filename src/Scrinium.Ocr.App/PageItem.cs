using System.ComponentModel;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Scrinium.Ocr;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr.App;

/// <summary>A page in the list of the left.</summary>
internal sealed class PageItem : INotifyPropertyChanged
{
    ScanImage _drawn, _large;
    Bitmap _largeBitmap;
    int _turns;

    public PageItem(int index, string name) { Index = index; Name = name; Label = Number.ToString(); }

    /// <summary>From 0.</summary>
    public int Index { get; }
    public int Number => Index + 1;

    /// <summary>«82», or «82-83» when it is made of several.</summary>
    public string Label { get; private set; }

    public string Title => (Label == Number.ToString() ? "Página " : "Páginas ") + Label;

    /// <summary>It is part of another one.</summary>
    public bool Gone { get; private set; }

    /// <summary>Marked in the review, to join it.</summary>
    public bool Picked { get => _picked; set { if (_picked == value) return; _picked = value; Changed(); } }
    bool _picked;
    public string PickName => "Marcar la página " + Label;

    /// <summary>Changes when there is another page in its place, so that a drawing of the earlier one that comes late is not put.</summary>
    public int Version { get; private set; }

    /// <summary>How many times wider than a page it is, before being turned.</summary>
    public int Across { get; private set; } = 1;

    /// <summary>The file of an image; null in a PDF.</summary>
    public string Name { get; private set; }
    public bool HasName => Name != null;

    /// <summary>It has been asked for, so it is not asked for again while the list is scrolled.</summary>
    public bool Asked { get; set; }

    /// <summary>Its drawing is of after knowing that the system draws the page badly.</summary>
    public bool Redrawn { get; set; }
    public Bitmap Thumbnail { get; private set; }

    /// <summary>For the review of the turns: the larger drawing, while it is on view there.</summary>
    public Bitmap Picture => _largeBitmap ?? Thumbnail;
    public bool OnView { get; set; }
    public bool HasLarge => _large != null;
    public bool TurnedByItself { get; private set; }
    public string TurnMark { get; private set; }

    /// <summary>Its turn was chosen for this very page, so it is never found out again.</summary>
    public bool Locked { get; private set; }
    public string LockHint => Locked ? "Giro fijado: el programa no lo cambia. Pulsa para que vuelva a detectarlo." : "Fijar el giro que tiene ahora";
    public string TurnName => Title + (Locked ? ", giro fijado" : TurnedByItself ? ", girada por el programa" : "");
    public string Notes { get; private set; } = "";
    public bool HasNotes => Notes.Length > 0;
    public bool HasOwn { get; private set; }
    public string Problem { get; private set; }
    public bool HasProblem => Problem != null;
    public double Opacity { get; private set; } = 1;

    public event PropertyChangedEventHandler PropertyChanged;

    public void SetDrawing(ScanImage drawn) { _drawn = drawn; Turn(); Changed(); }

    /// <param name="drawn">Null = it is no longer needed.</param>
    public void SetLarge(ScanImage drawn) { if (drawn == null && _large == null) return; _large = drawn; Turn(); Changed(); }

    /// <summary>There is another page in its place.</summary>
    public void Renew(OcrProject project)
    {
        var page = project.Pages[Index];
        Version++;
        (_drawn, _large, _largeBitmap, Thumbnail) = (null, null, null, null);
        (Asked, Redrawn, _turns) = (false, false, 0);
        Gone = page.PartOf != null;
        Label = project.NumberOf(Index);
        Across = page.Joined is { Layout.Stacked: false } joined ? joined.Parts.Count : 1;
        if (HasName) Name = string.Join(" + ", (page.Joined?.Parts ?? new[] { page }).Select(NameOf));
        Refresh(project);
    }

    /// <summary>A half has a file of its own, that nobody has seen.</summary>
    public static string NameOf(OcrProjectPage page) => page.Half is { } half ? Path.GetFileName(half.Whole.File) + (half.Second ? " (derecha)" : " (izquierda)") : Path.GetFileName(page.File);

    /// <summary>The page has another place in the list: its drawing is still good.</summary>
    public void Take(PageItem before)
    {
        (_drawn, Redrawn, Asked) = (before._drawn, before.Redrawn, before._drawn != null);
        Turn();
    }

    /// <summary>Another item has its page now: a drawing that comes late is not put.</summary>
    public void Retire() { Version++; OnView = false; }

    /// <summary>Takes the settings and what was read of the page.</summary>
    public void Refresh(OcrProject project)
    {
        var page = project.Pages[Index];
        var settings = project.SettingsOf(Index);
        var turns = project.TurnsOf(Index);
        if (turns != _turns) { _turns = turns; Turn(); }

        TurnedByItself = project.TurnedByItself(Index);
        TurnMark = project.GuessedTurns(Index) == null ? "Girada" : "Girada por su forma";
        Locked = page.Own.Turns != null;

        var notes = new List<string>();
        if (page.Joined != null) notes.Add("Unidas");
        if (page.Half is { } half) notes.Add(half.Second ? "Mitad derecha" : "Mitad izquierda");
        if (page.Type is { } type) notes.Add(PageChoice.TypeName(type));
        if (settings.Skip == true) notes.Add("Fuera");
        if (turns != 0) notes.Add("Girada");
        if (settings.Layers == false) notes.Add("Original");
        else if (page.Own.Angle != null || page.Own.Crop != null) notes.Add("Retocada");
        if (settings.Recognise == false) notes.Add("Sin reconocer");
        else if (page.ReadBadly) notes.Add(page.Doubts.Count + " dudosas");
        Notes = string.Join(" · ", notes);
        HasOwn = PageChoice.IsOwn(page.Own);
        Problem = page.Problem;
        Opacity = settings.Skip == true ? 0.4 : 1;
        Changed();
    }

    void Turn()
    {
        if (_drawn != null) Thumbnail = Upright(_drawn);
        _largeBitmap = _large == null ? null : Upright(_large);
    }

    Bitmap Upright(ScanImage image) => ToBitmap(_turns % 4 == 0 ? image : new RgbPicture(image).Turned(_turns, int.MaxValue));

    void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    public static Bitmap ToBitmap(ScanImage image)
    {
        var bitmap = new WriteableBitmap(new PixelSize(image.Width, image.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var locked = bitmap.Lock();
        var row = new byte[image.Width * 4];
        for (var y = 0; y < image.Height; y++)
        {
            for (int x = 0, from = y * image.Width * 3; x < row.Length; x += 4, from += 3)
                (row[x], row[x + 1], row[x + 2], row[x + 3]) = (image.Rgb[from + 2], image.Rgb[from + 1], image.Rgb[from], 255);
            System.Runtime.InteropServices.Marshal.Copy(row, 0, locked.Address + y * locked.RowBytes, row.Length);
        }
        return bitmap;
    }
}
