using Scrinium.Core;
using Scrinium.Ocr;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr.App;

/// <summary>One of the values of a setting. A null <see cref="Value"/> is that of <see cref="OcrPageSettings"/>: as in the document, and there, as usual.</summary>
internal sealed record PageOption(string Label, object Value)
{
    /// <summary>What it says once chosen, beside the name of the setting; null = the label.</summary>
    public string Short { get; init; }
    public string Brief => Short ?? Label;
    public override string ToString() => Label;
}

/// <summary>Where a setting is shown.</summary>
internal enum ChoiceGroup { Turn, Place, Look, Text, File }

/// <summary>A setting of the pages as it is chosen in the window: the same list for the whole document and, with one more option, for some pages.</summary>
internal sealed class PageChoice
{
    readonly Func<OcrPageSettings, object> _get;
    readonly Action<OcrPageSettings, object> _set;
    readonly object _usual;

    public string Title { get; }
    public string Hint { get; }
    public ChoiceGroup Group { get; }

    /// <summary>Those of the document.</summary>
    public IReadOnlyList<PageOption> Options { get; }

    PageChoice(ChoiceGroup group, string title, string hint, object usual, Func<OcrPageSettings, object> get, Action<OcrPageSettings, object> set, params PageOption[] options)
    {
        Group = group; Title = title; Hint = hint; _usual = usual; _get = get; _set = set; Options = options;
    }

    /// <param name="ifWorthIt">It is only done when the whole PDF gets clearly smaller.</param>
    public static string Compressed(int? saved, bool ifWorthIt) =>
        (saved == null ? "comprimida" : saved > 0 ? $"comprimida un {saved} %" : "comprimida, pero sin ahorrar espacio") + (ifWorthIt ? ", si el PDF entero ahorra espacio" : "");

    public void Set(OcrPageSettings settings, PageOption option) => _set(settings, option.Value);

    public PageOption OfDocument(OcrPageSettings document) => Options.First(o => Equals(o.Value, _get(document) ?? _usual));

    /// <summary>Those of a type of page or of a page: the first one leaves it as the document. What is found out for each page (<see cref="PageOption.Value"/> null) cannot be told from that one, so it is not repeated.</summary>
    public IReadOnlyList<PageOption> ForPages(OcrPageSettings document) => After("Como el documento", OfDocument(document));

    /// <summary>Those of some pages, that before the document take after the others of their type.</summary>
    public IReadOnlyList<PageOption> ForPages(OcrProject project, IReadOnlyCollection<int> pages)
    {
        var types = pages.Select(p => project.Pages[p].Type).Distinct().Select(t => (Type: t, Said: t is { } type && _get(project.OfType(type)) != null)).ToList();
        if (types.All(t => !t.Said)) return ForPages(project.Document);
        return types.Count > 1 ? After("Como las de su tipo", null) : After("Como " + TheOnes(types[0].Type.Value), OfDocument(project.OfType(types[0].Type.Value)));
    }

    /// <param name="taken">What that comes to; null = not the same for all.</param>
    IReadOnlyList<PageOption> After(string first, PageOption taken) => new[] { new PageOption(taken == null ? first : $"{first} ({Lower(taken.Label)})", null) { Short = taken?.Label ?? "Según su tipo" } }.Concat(Options.Where(o => o.Value != null)).ToList();

    public static string TypeName(PageType type) => type switch { PageType.Blank => "En blanco", PageType.Text => "Texto", PageType.Mixed => "Mixta", _ => "Imagen" };
    public static string TypeNames(PageType type) => type switch { PageType.Blank => "En blanco", PageType.Text => "Texto", PageType.Mixed => "Mixtas", _ => "Imagen" };
    public static string TheOnes(PageType type) => type switch { PageType.Blank => "las que están en blanco", PageType.Text => "las de texto", PageType.Mixed => "las mixtas", _ => "las de imagen" };

    /// <summary>In the order they are shown.</summary>
    public static readonly PageType[] Types = { PageType.Text, PageType.Mixed, PageType.Picture, PageType.Blank };

    /// <summary>The option all the pages have; null when they differ.</summary>
    public PageOption OfPages(IReadOnlyList<PageOption> options, IEnumerable<OcrPageSettings> pages)
    {
        var values = pages.Select(_get).Distinct().ToList();
        return values.Count == 1 ? options.FirstOrDefault(o => Equals(o.Value, values[0])) : null;
    }

    /// <summary>Not as the program brings it.</summary>
    public bool IsChanged(OcrPageSettings document) => !Equals(_get(document) ?? _usual, _usual);

    /// <summary>Chosen for a type or for a page.</summary>
    public bool IsSaid(OcrPageSettings own) => _get(own) != null;

    /// <summary>Where the text comes from.</summary>
    const string Read = "read", Before = "before", None = "none";

    public static string Lower(string label) => char.ToLowerInvariant(label[0]) + label[1..];

    /// <param name="languages">Key and name of those that can be read.</param>
    public static IReadOnlyList<PageChoice> All(IEnumerable<(string Key, string Name)> languages) => new[]
    {
        new PageChoice(ChoiceGroup.Text, "Idioma", "Si se detecta, cada página se lee con los idiomas marcados en el documento y se queda con el que mejor encaja.", OcrPageSettings.Detect, s => s.Language, (s, v) => s.Language = (string)v,
            new[] { new PageOption("Detectar", OcrPageSettings.Detect) }.Concat(languages.Select(l => new PageOption(l.Name, l.Key))).ToArray()),
        new PageChoice(ChoiceGroup.Turn, "Giro", "Si se detecta, las páginas de lado o boca abajo se ponen derechas solas.", null, s => s.Turns, (s, v) => s.Turns = (int?)v,
            new PageOption("Detectar", null), new PageOption("Sin girar", 0), new PageOption("90° a la derecha", 1), new PageOption("Media vuelta", 2), new PageOption("90° a la izquierda", 3)),
        new PageChoice(ChoiceGroup.Look, "Compresión", "Una página comprimida separa la letra del papel: ocupa mucho menos y se lee nítida. Automática: solo si es una imagen escaneada y se ahorra espacio.", null, s => s.Layers, (s, v) => s.Layers = (bool?)v,
            new PageOption("Automática", null), new PageOption("Comprimir", true), new PageOption("Dejar la original", false)),
        new PageChoice(ChoiceGroup.Look, "Grosor de la letra", "Solo en las páginas comprimidas.", 1, s => s.Thickness, (s, v) => s.Thickness = (int?)v,
            new PageOption("Fina", 0), new PageOption("Normal", 1), new PageOption("Gruesa", 2)),
        new PageChoice(ChoiceGroup.Look, "Negrura de la letra", "El color de la letra negra o gris de las páginas comprimidas. La letra de color no cambia.", 0, s => s.Blackness, (s, v) => s.Blackness = (int?)v,
            new PageOption("Como el original", 0), new PageOption("Más oscura", 1), new PageOption("Negra", 2)),
        new PageChoice(ChoiceGroup.Look, "Papel", "Igualar quita las sombras, los tonos y los bordes de una página fotografiada, y le deja el color de papel del documento. Blanquear además lo pone blanco. Las fotos y los dibujos se conservan. Solo en las páginas comprimidas.", 0, s => s.Paper, (s, v) => s.Paper = (int?)v,
            new PageOption("Como el original", 0), new PageOption("Igualar", 1), new PageOption("Blanquear", 2)),
        new PageChoice(ChoiceGroup.Place, "Inclinación", "Una página que se escaneó un poco torcida se endereza por sus líneas. Solo en las páginas comprimidas. Para hacerlo a mano, elige una página.", false, s => s.Straighten, (s, v) => s.Straighten = (bool?)v,
            new PageOption("Enderezar", true), new PageOption("Dejar como está", false)),
        new PageChoice(ChoiceGroup.Place, "Márgenes", "Quitar los bordes recorta lo que no es de la página: el negro del escáner, la mesa o un trozo de la de al lado. Igualar además deja todas las páginas del mismo tamaño y con el texto en el mismo sitio. Solo en las páginas comprimidas.", 0, s => s.Margins, (s, v) => s.Margins = (int?)v,
            new PageOption("Como están", 0), new PageOption("Quitar los bordes", 1), new PageOption("Quitar bordes e igualar", 2)),
        new PageChoice(ChoiceGroup.Look, "Calidad del fondo", "El papel y las fotos de las páginas comprimidas.", 1, s => s.Background, (s, v) => s.Background = (int?)v,
            new PageOption("Compacta", 0), new PageOption("Normal", 1), new PageOption("Alta", 2)),
        new PageChoice(ChoiceGroup.Look, "Motas y polvo", "Los puntos sueltos del escáner, en las páginas comprimidas.", true, s => s.RemoveSpecks, (s, v) => s.RemoveSpecks = (bool?)v,
            new PageOption("Quitar", true), new PageOption("Dejar", false)),
        new PageChoice(ChoiceGroup.Text, "Texto", "Conservar deja el texto de un OCR anterior, como el de Acrobat o ABBYY, aunque la página se comprima; las que no tengan se reconocen. Sin reconocer, la página no se podrá buscar ni copiar, salvo que ya tuviera texto y se deje la original. Tampoco se detecta su giro, salvo que el documento ya esté preparado.", Read,
            s => s.Recognise == false ? None : s.KeepText == true ? Before : s.Recognise == null && s.KeepText == null ? null : Read,
            (s, v) => (s.Recognise, s.KeepText) = v == null ? (null, null) : ((bool?)!Equals(v, None), (bool?)Equals(v, Before)),
            new PageOption("Reconocer", Read), new PageOption("Conservar el que tiene", Before), new PageOption("No reconocer", None)),
        new PageChoice(ChoiceGroup.File, "En el PDF nuevo", "Una página fuera no se borra del original.", false, s => s.Skip, (s, v) => s.Skip = (bool?)v,
            new PageOption("Incluir", false), new PageOption("Dejar fuera", true)),
    };

    /// <summary>Something was chosen for the page itself.</summary>
    public static bool IsOwn(OcrPageSettings own) => own.Angle != null || own.Crop != null || All(Array.Empty<(string, string)>()).Any(choice => choice._get(own) != null);

    /// <summary>Those the engine can read, the ones every application of Scrinium offers first.</summary>
    public static List<(string Key, string Name)> Languages(IReadOnlyList<string> installed) =>
        OcrLanguages.Known.Where(k => installed.Contains(k.Key))
            .Concat(installed.Where(key => OcrLanguages.Known.All(k => k.Key != key)).Distinct().Select(key => (key, NameOf(key)))).ToList();

    static string NameOf(string key)
    {
        try { var name = System.Globalization.CultureInfo.GetCultureInfo(key).NativeName; return char.ToUpper(name[0]) + name[1..]; }
        catch (System.Globalization.CultureNotFoundException) { return key; }
    }

    /// <summary>«1-3, 8»: what <see cref="OcrProject.ParsePages"/> reads. Pages from 0.</summary>
    public static string Describe(IEnumerable<int> pages)
    {
        var parts = new List<string>();
        int first = -2, last = -2;
        void Close() { if (first >= 0) parts.Add(first == last ? $"{first + 1}" : $"{first + 1}-{last + 1}"); }
        foreach (var page in pages.Distinct().OrderBy(p => p))
        {
            if (page == last + 1) { last = page; continue; }
            Close();
            first = last = page;
        }
        Close();
        return string.Join(", ", parts);
    }
}
