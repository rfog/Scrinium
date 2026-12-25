using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Anaquel.Mac;

/// <summary>
/// A search box for the document in view (port of Anaquel 1.22–1.23.2): text, Markdown, texts extracted from Office files and ePub, indexed text of a
/// result, safe HTML pages, and the text being edited. In a text box the matches are selected one by one; in a page every match is marked (the pages have
/// no scripts of their own, so the marking is injected from here). Case and accents are ignored. PDFs have the search of their own viewer.
/// </summary>
internal sealed class PreviewFindBar
{
    /// <summary>Marks every match of <c>term</c> and moves to the next (1), previous (-1) or current (0) one; returns «n/total». Styles go inline (CSSOM) because the pages forbid style elements.</summary>
    const string PageScript = @"
(function (term, step) {
  var hit = 'aq-hit', normal = '#ffe066', current = '#ff9f1a';
  function fold(s) { var o = ''; for (var i = 0; i < s.length; i++) { o += s[i].normalize('NFD')[0].toLowerCase(); } return o; }
  function paint(m, on) { m.style.background = on ? current : normal; m.style.color = '#000'; m.style.outline = on ? '2px solid ' + current : 'none'; }
  if (window.__aqFindTerm !== term) {
    document.querySelectorAll('mark.' + hit).forEach(function (m) { var p = m.parentNode; p.replaceChild(document.createTextNode(m.textContent), m); p.normalize(); });
    window.__aqFindTerm = term; window.__aqFindIdx = -1;
    var needle = fold(term);
    if (needle.length > 0) {
      var walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT), nodes = [], n;
      while ((n = walker.nextNode())) { var tag = n.parentNode && n.parentNode.nodeName; if (tag !== 'SCRIPT' && tag !== 'STYLE') nodes.push(n); }
      nodes.forEach(function (node) {
        var text = node.nodeValue, hay = fold(text), at = hay.indexOf(needle);
        if (at < 0) return;
        var frag = document.createDocumentFragment(), last = 0;
        while (at >= 0) {
          frag.appendChild(document.createTextNode(text.substring(last, at)));
          var mark = document.createElement('mark'); mark.className = hit; mark.textContent = text.substring(at, at + needle.length); paint(mark, false); frag.appendChild(mark);
          last = at + needle.length; at = hay.indexOf(needle, last);
        }
        frag.appendChild(document.createTextNode(text.substring(last)));
        node.parentNode.replaceChild(frag, node);
      });
    }
  }
  var marks = document.querySelectorAll('mark.' + hit);
  if (marks.length === 0) return '0/0';
  if (window.__aqFindIdx >= 0 && window.__aqFindIdx < marks.length) paint(marks[window.__aqFindIdx], false);
  window.__aqFindIdx = step === 0 ? Math.max(0, window.__aqFindIdx) : (window.__aqFindIdx + step + marks.length) % marks.length;
  var m = marks[window.__aqFindIdx]; paint(m, true); m.scrollIntoView({ block: 'center' });
  return (window.__aqFindIdx + 1) + '/' + marks.length;
})";

    readonly Func<object?> _target;
    readonly TextBox _box = new() { PlaceholderText = "Buscar en el documento", MinWidth = 180 };
    readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Avalonia.Thickness(4, 0, 0, 0) };
    readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(300) };
    bool _open;

    /// <summary>The «Buscar» button: drops the box down and, pressed again, puts it away.</summary>
    public Button ToggleButton { get; } = new() { Content = "Buscar", IsEnabled = false };

    /// <summary>The box with its buttons; it only takes room while it is open.</summary>
    public Control Row { get; }

    public bool IsOpen => _open && ToggleButton.IsEnabled;

    /// <param name="target">What is in view now: a <see cref="TextBox"/>, a <see cref="NativeWebView"/>, or anything else (not searchable).</param>
    public PreviewFindBar(Func<object?> target)
    {
        _target = target;
        ToggleButton.Click += (_, _) => SetOpen(!_open);
        var previous = new Button { Content = "Anterior" };
        var next = new Button { Content = "Siguiente" };
        previous.Click += async (_, _) => await FindAsync(-1);
        next.Click += async (_, _) => await FindAsync(1);
        _typing.Tick += async (_, _) => { _typing.Stop(); await FindAsync(0); };
        _box.TextChanged += (_, _) => { _typing.Stop(); _typing.Start(); };
        _box.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _typing.Stop();
                await FindAsync(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (!string.IsNullOrEmpty(_box.Text)) _box.Text = ""; else SetOpen(false); // first Esc clears, the next one puts the box away
            }
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Avalonia.Thickness(0, 0, 0, 6), IsVisible = false };
        row.Children.Add(_box);
        row.Children.Add(previous);
        row.Children.Add(next);
        row.Children.Add(_count);
        Row = row;
        ToolTip.SetTip(ToggleButton, "Buscar dentro del documento (⌘F con el foco en la vista previa; ⌘G y ⇧⌘G para recorrer). Púlsalo otra vez para ocultar el cuadro");
    }

    /// <summary>Call when what is in view changed: enables the button for searchable documents and, with the box open, marks the term in the new one.</summary>
    public void DocumentChanged()
    {
        var target = _target();
        var findable = target is TextBox or NativeWebView;
        if (target is TextBox text) ClearSelection(text); // a match of the previous document must not stay marked in this one
        ToggleButton.IsEnabled = findable;
        Row.IsVisible = findable && _open;
        _count.Text = "";
        if (findable && _open && !string.IsNullOrWhiteSpace(_box.Text)) _ = FindAsync(0);
    }

    /// <summary>Drops the box down (and puts the cursor in it), or puts it away; putting it away also clears what was marked.</summary>
    public void SetOpen(bool open)
    {
        if (open && !ToggleButton.IsEnabled) return;
        _open = open;
        Row.IsVisible = open && ToggleButton.IsEnabled;
        if (open) { _box.Focus(); _box.SelectAll(); }
        else if (!string.IsNullOrEmpty(_box.Text)) _box.Text = ""; // an empty term removes the marks
        _count.Text = "";
    }

    /// <summary>⌘G / ⇧⌘G and F3 / ⇧F3 step through the matches while the box is open. Returns whether the key was used.</summary>
    public bool HandleStepKey(KeyEventArgs e)
    {
        if (!IsOpen || string.IsNullOrWhiteSpace(_box.Text)) return false;
        var shifted = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var step = (e.Key == Key.G && e.KeyModifiers.HasFlag(KeyModifiers.Meta)) ||
                   (e.Key == Key.F3 && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None);
        if (!step) return false;
        e.Handled = true;
        _typing.Stop();
        _ = FindAsync(shifted ? -1 : 1);
        return true;
    }

    async Task FindAsync(int step)
    {
        var term = _open ? (_box.Text ?? "").Trim() : ""; // empty while the box is away: that clears the marks
        try
        {
            switch (_target())
            {
                case TextBox text:
                    _count.Text = term.Length == 0 ? "" : FindInText(text, term, step);
                    break;
                case NativeWebView page:
                    var answer = (await page.InvokeScript(PageScript + "(" + JsonSerializer.Serialize(term) + "," + step + ")") ?? "").Trim('"');
                    _count.Text = term.Length == 0 ? "" : answer == "0/0" ? "Sin coincidencias" : answer.Replace("/", " de ");
                    break;
            }
        }
        catch (Exception ex) { MacAppLog.Warn("Búsqueda en la vista previa: " + ex.Message); }
    }

    /// <summary>Selects the next, previous or current match (ignoring case and accents) after the selection; returns «n de total».</summary>
    static string FindInText(TextBox box, string term, int step)
    {
        var text = box.Text ?? "";
        var matches = FindAll(text, term);
        if (matches.Count == 0) { ClearSelection(box); return "Sin coincidencias"; }

        var selectionStart = Math.Min(box.SelectionStart, box.SelectionEnd);
        var selectionEnd = Math.Max(box.SelectionStart, box.SelectionEnd);
        int index;
        if (step < 0) { index = matches.FindLastIndex(m => m.Start < selectionStart); if (index < 0) index = matches.Count - 1; }
        else { index = matches.FindIndex(m => m.Start >= (step > 0 ? selectionEnd : selectionStart)); if (index < 0) index = 0; }

        var (start, length) = matches[index];
        box.SelectionStart = start;
        box.SelectionEnd = start + length;
        ScrollToOffset(box, start);
        return (index + 1) + " de " + matches.Count;
    }

    static void ClearSelection(TextBox box) => box.SelectionStart = box.SelectionEnd = Math.Min(box.CaretIndex, (box.Text ?? "").Length);

    internal static List<(int Start, int Length)> FindAll(string text, string term)
    {
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        var found = new List<(int Start, int Length)>();
        var at = 0;
        while (at < text.Length)
        {
            var offset = compare.IndexOf(text.AsSpan(at), term.AsSpan(), options, out var length);
            if (offset < 0 || length == 0) break;
            found.Add((at + offset, length));
            at += offset + length;
        }
        return found;
    }

    /// <summary>
    /// Scrolls a wrapped text box so that <paramref name="offset"/> is in view. Call before selecting: <see cref="TextBox.ScrollToLine"/> moves the caret.
    /// Its index is a line of the laid-out text, not a '\n' line: with the long paragraphs of an HTML or ePub text, counting '\n' fell thousands of lines short.
    /// </summary>
    internal static void ScrollToOffset(TextBox box, int offset)
    {
        var text = box.Text ?? "";
        offset = Math.Clamp(offset, 0, text.Length);
        var presenter = box.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        if (presenter is not null)
        {
            presenter.UpdateLayout(); // the layout of a text just set may not be built yet
            var lines = presenter.TextLayout.TextLines.Count;
            if (lines > 0) { box.ScrollToLine(Math.Clamp(presenter.TextLayout.GetLineIndexFromCharacterIndex(offset, false), 0, lines - 1)); return; }
        }
        var line = 0;
        for (var i = 0; i < offset; i++) if (text[i] == '\n') line++;
        try { box.ScrollToLine(line); } catch (ArgumentOutOfRangeException) { } // not laid out yet
    }
}
