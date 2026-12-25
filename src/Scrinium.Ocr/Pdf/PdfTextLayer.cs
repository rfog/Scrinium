using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;

namespace Scrinium.Search.Extraction
{
    /// <summary>
    /// The text of a scanned page that nobody sees (an earlier OCR): finds it and takes it out, leaving every other byte of the page as it was. Text counts as
    /// unseen when it has no ink (render mode 3, fully transparent) or an opaque picture is painted over it later. Nothing changes until <see cref="Remove"/>.
    /// </summary>
    public sealed partial class PdfTextLayer
    {
        /// <summary>Pieces of text that can be taken out.</summary>
        public int Hidden { get; private set; }

        /// <summary>Pieces of text that are seen on the page, and stay.</summary>
        public int Visible { get; private set; }

        /// <summary>The page cannot be changed safely: something in it was not understood, or seen and unseen text are mixed in one block.</summary>
        public bool Locked => Problem != null;
        public string Problem { get; private set; }

        readonly PdfPage _page;
        readonly Dictionary<PdfDictionary, Source> _sources = new Dictionary<PdfDictionary, Source>();
        readonly List<Show> _shows = new List<Show>();
        readonly List<Cover> _covers = new List<Cover>();
        Source _main;
        int _order;
        int _block;

        sealed class Source { public byte[] Bytes; public bool Busy; }
        sealed class Show { public Source In; public int Start, End, Order, Block; public bool NoInk; public double X, Y; public string Instead; public State At; public double[] Line; public bool Anchored, Unseen; }
        sealed class Cover { public int Order; public double Left, Bottom, Right, Top; }

        sealed class State
        {
            public double[] Ctm = { 1, 0, 0, 1, 0, 0 };
            public int Mode;
            public double Alpha = 1, Leading, Size, Stretch = 1;
            public bool Plain = true; // normal blend mode, no soft mask
            public State Copy() => (State)MemberwiseClone();
        }

        PdfTextLayer(PdfPage page) { _page = page; }

        public static PdfTextLayer Of(PdfPage page)
        {
            var layer = new PdfTextLayer(page);
            try
            {
                layer._main = new Source { Bytes = PageContent(page) };
                layer.Walk(layer._main, page.Elements.GetDictionary("/Resources"), new State(), 0);
                layer._all.AddRange(layer._shows);
                layer._read = true;
                layer.Judge();
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { layer.Problem = ex.Message; }
            return layer;
        }

        /// <summary>Takes the unseen text out of the page and of the forms it uses.</summary>
        public void Remove()
        {
            if (Locked) throw new InvalidOperationException(Problem);
            if (Hidden == 0) return;
            foreach (var group in _shows.GroupBy(s => s.In))
            {
                Write(group.Key, Without(group.Key.Bytes, group));
            }
        }

        void Write(Source source, byte[] clean)
        {
            if (source == _main)
            {
                // A stream of its own, as the old ones may be shared with other pages; and through the page, that would go on with the old one if something had asked it for its content
                _page.Contents.Elements.Clear();
                var content = _page.Contents.AppendContent();
                content.CreateStream(clean);
                content.Stream.Zip();
            }
            else
            {
                var form = _sources.First(s => s.Value == source).Key;
                form.Elements.Remove("/Filter");
                form.Elements.Remove("/DecodeParms");
                form.Stream.Value = clean;
                form.Elements.SetInteger("/Length", clean.Length);
                form.Stream.Zip();
            }
        }

        static byte[] Without(byte[] bytes, IEnumerable<Show> shows)
        {
            var result = new MemoryStream(bytes.Length);
            var at = 0;
            foreach (var show in shows.GroupBy(s => s.Start).Select(g => g.First()).OrderBy(s => s.Start))
            {
                result.Write(bytes, at, show.Start - at);
                var instead = Encoding.ASCII.GetBytes(show.Instead + " ");
                result.Write(instead, 0, instead.Length);
                at = show.End;
            }
            result.Write(bytes, at, bytes.Length - at);
            return result.ToArray();
        }

        void Judge()
        {
            var unseen = _shows.ToDictionary(s => s, s => s.NoInk || _covers.Any(c => c.Order > s.Order && s.X >= c.Left && s.X <= c.Right && s.Y >= c.Bottom && s.Y <= c.Top));
            foreach (var (show, hidden) in unseen) show.Unseen = hidden;
            Hidden = unseen.Count(s => s.Value);
            Visible = unseen.Count - Hidden;
            // Taking a piece out moves what follows it in its block; and a form used twice has one content
            var mixed = unseen.GroupBy(s => s.Key.Block).Any(g => g.Any(s => s.Value) && g.Any(s => !s.Value))
                || unseen.GroupBy(s => (s.Key.In, s.Key.Start)).Any(g => g.Select(s => s.Value).Distinct().Count() > 1);
            if (mixed) Problem = "texto visible e invisible mezclados";
            _shows.RemoveAll(s => !unseen[s]);
        }

        // ---- Content ----

        static byte[] PageContent(PdfPage page)
        {
            // Not page.Contents: PDFsharp keeps what that returns, and the new stream would be ignored
            var value = Target(page.Elements["/Contents"]);
            var all = new MemoryStream();
            if (value is PdfArray several)
                foreach (var item in several.Elements) { if (Target(item) is PdfDictionary part) { var bytes = Decoded(part); all.Write(bytes, 0, bytes.Length); all.WriteByte((byte)'\n'); } }
            else if (value is PdfDictionary one) { var bytes = Decoded(one); all.Write(bytes, 0, bytes.Length); }
            return all.ToArray();
        }

        static PdfItem Target(PdfItem item) => item is PdfReference reference ? reference.Value : item;

        static readonly HashSet<string> Readable = new HashSet<string> { "/FlateDecode", "/Fl", "/LZWDecode", "/LZW", "/ASCII85Decode", "/A85", "/ASCIIHexDecode", "/AHx" };

        static byte[] Decoded(PdfDictionary source)
        {
            if (source.Stream == null) return Array.Empty<byte>();
            var filter = Target(source.Elements["/Filter"]);
            var names = filter is PdfArray several ? several.Elements.Select(f => Target(f)?.ToString()) : filter == null ? Enumerable.Empty<string>() : new[] { filter.ToString() };
            if (names.Any(n => !Readable.Contains(n))) throw new InvalidDataException("contenido comprimido de una forma que no se conoce");
            return source.Stream.UnfilteredValue;
        }

        static readonly HashSet<string> Known = new HashSet<string>((
            "q Q cm w J j M d ri i gs m l c v y h re S s f F f* B B* b b* n W W* BT ET Tc Tw Tz TL Tf Tr Ts Td TD Tm T* Tj TJ ' \" d0 d1 "
            + "CS cs SC SCN sc scn G g RG rg K k sh BI Do MP DP BMC BDC EMC BX EX").Split(' '));

        void Walk(Source source, PdfDictionary resources, State state, int depth)
        {
            if (depth > 8) throw new InvalidDataException("página demasiado anidada");
            var bytes = source.Bytes;
            var stack = new Stack<State>();
            var operands = new List<(int Start, int End)>();
            double[] line = { 1, 0, 0, 1, 0, 0 };
            bool inText = false, anchored = false;
            var at = 0;

            string Text(int i) => Encoding.Latin1.GetString(bytes, operands[i].Start, operands[i].End - operands[i].Start);
            double Number(int i) => i < operands.Count && double.TryParse(Text(i), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : 0;
            void Next(double x, double y) { line = Multiply(new[] { 1, 0, 0, 1, x, y }, line); anchored = true; }
            PdfDictionary Resource(string kind) => operands.Count == 0 ? null : resources?.Elements.GetDictionary(kind)?.Elements.GetDictionary(Name(Text(operands.Count - 1)));

            while (Token(bytes, ref at, out var start, out var isOperator))
            {
                if (!isOperator) { operands.Add((start, at)); continue; }
                var op = Encoding.Latin1.GetString(bytes, start, at - start);
                if (!Known.Contains(op)) throw new InvalidDataException("instrucción desconocida en la página");
                switch (op)
                {
                    case "q": stack.Push(state.Copy()); break;
                    case "Q": if (stack.Count > 0) state = stack.Pop(); else if (source == _main) _closedTwice++; break;
                    case "cm": state.Ctm = Multiply(new[] { Number(0), Number(1), Number(2), Number(3), Number(4), Number(5) }, state.Ctm); break;
                    case "gs": Apply(Resource("/ExtGState"), state); break;
                    case "BT": inText = true; _block++; line = new double[] { 1, 0, 0, 1, 0, 0 }; anchored = true; break;
                    case "ET": inText = false; break;
                    case "Tr": state.Mode = (int)Number(0); break;
                    case "Tf": state.Size = Number(1); break;
                    case "Tz": state.Stretch = Number(0) / 100; break;
                    case "TL": state.Leading = Number(0); break;
                    case "Td": Next(Number(0), Number(1)); break;
                    case "TD": state.Leading = -Number(1); Next(Number(0), Number(1)); break;
                    case "Tm": line = new[] { Number(0), Number(1), Number(2), Number(3), Number(4), Number(5) }; anchored = true; break;
                    case "T*": Next(0, -state.Leading); break;
                    case "Tj":
                    case "TJ":
                    case "'":
                    case "\"":
                        if (!inText || operands.Count == 0) throw new InvalidDataException("texto mal escrito en la página");
                        if (op == "'" || op == "\"") Next(0, -state.Leading);
                        var place = Multiply(line, state.Ctm);
                        _shows.Add(new Show
                        {
                            In = source, Start = operands[0].Start, End = at, Order = _order++, Block = _block, X = place[4], Y = place[5],
                            At = state.Copy(), Line = place, Anchored = anchored,
                            NoInk = state.Mode == 3 || state.Mode == 0 && state.Alpha < 0.01,
                            Instead = op == "'" ? "T*" : op == "\"" && operands.Count == 3 ? Text(0) + " Tw " + Text(1) + " Tc T*" : "",
                        });
                        anchored = false;
                        break;
                    case "BI": SkipInlineImage(bytes, ref at); break; // painted in pieces, seldom a whole page: never taken as covering anything
                    case "Do":
                        var painted = Resource("/XObject");
                        if (painted == null) break;
                        if (painted.Elements.GetName("/Subtype") == "/Image") Paint(painted, state);
                        else if (painted.Elements.GetName("/Subtype") == "/Form")
                        {
                            if (!_sources.TryGetValue(painted, out var form)) _sources[painted] = form = new Source { Bytes = Decoded(painted) };
                            if (form.Busy) throw new InvalidDataException("página que se contiene a sí misma");
                            form.Busy = true;
                            var inner = state.Copy();
                            if (Target(painted.Elements["/Matrix"]) is PdfArray matrix && matrix.Elements.Count == 6)
                                inner.Ctm = Multiply(Enumerable.Range(0, 6).Select(i => matrix.Elements.GetReal(i)).ToArray(), inner.Ctm);
                            Walk(form, painted.Elements.GetDictionary("/Resources") ?? resources, inner, depth + 1);
                            form.Busy = false;
                        }
                        break;
                }
                operands.Clear();
            }
            if (inText) throw new InvalidDataException("texto sin cerrar en la página");
            if (source == _main) _leftOpen = stack.Count;
        }

        static void Apply(PdfDictionary settings, State state)
        {
            if (settings == null) return;
            if (settings.Elements.ContainsKey("/ca")) state.Alpha = settings.Elements.GetReal("/ca");
            var blend = Target(settings.Elements["/BM"]);
            var mask = Target(settings.Elements["/SMask"]);
            if (blend != null) state.Plain = blend.ToString() == "/Normal" || blend.ToString() == "/Compatible";
            if (mask != null && mask.ToString() != "/None") state.Plain = false;
        }

        void Paint(PdfDictionary image, State state)
        {
            var order = _order++;
            if (image.Elements.GetBoolean("/ImageMask") || image.Elements.ContainsKey("/Mask") || image.Elements.ContainsKey("/SMask") || image.Elements.ContainsKey("/SMaskInData")
                || state.Alpha < 0.99 || !state.Plain) return;
            var m = state.Ctm;
            double[] x = { m[4], m[4] + m[0], m[4] + m[2], m[4] + m[0] + m[2] }, y = { m[5], m[5] + m[1], m[5] + m[3], m[5] + m[1] + m[3] };
            _covers.Add(new Cover { Order = order, Left = x.Min(), Right = x.Max(), Bottom = y.Min(), Top = y.Max() });
        }

        static double[] Multiply(double[] a, double[] b) => new[]
        {
            a[0] * b[0] + a[1] * b[2], a[0] * b[1] + a[1] * b[3], a[2] * b[0] + a[3] * b[2], a[2] * b[1] + a[3] * b[3],
            a[4] * b[0] + a[5] * b[2] + b[4], a[4] * b[1] + a[5] * b[3] + b[5],
        };

        /// <summary>A name as PDFsharp keeps it, with its #xx escapes resolved.</summary>
        static string Name(string raw)
        {
            if (raw.IndexOf('#') < 0) return raw;
            var result = new StringBuilder();
            for (var i = 0; i < raw.Length; i++)
                if (raw[i] == '#' && i + 2 < raw.Length && int.TryParse(raw.Substring(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)) { result.Append((char)code); i += 2; }
                else result.Append(raw[i]);
            return result.ToString();
        }

        // ---- Tokens ----

        static bool Space(byte b) => b == 32 || b == 10 || b == 13 || b == 9 || b == 12 || b == 0;
        static bool Delimiter(byte b) => b == '(' || b == ')' || b == '<' || b == '>' || b == '[' || b == ']' || b == '{' || b == '}' || b == '/' || b == '%';

        /// <summary>The next operand (an array or a dictionary is one) or operator; false at the end.</summary>
        static bool Token(byte[] s, ref int at, out int start, out bool isOperator)
        {
            isOperator = false;
            while (at < s.Length && (Space(s[at]) || s[at] == '%'))
                if (s[at] == '%') while (at < s.Length && s[at] != 10 && s[at] != 13) at++; else at++;
            start = at;
            if (at >= s.Length) return false;

            var c = s[at];
            if (c == '(') { SkipString(s, ref at); return true; }
            if (c == '[' || c == '<' && at + 1 < s.Length && s[at + 1] == '<')
            {
                var dictionary = c == '<';
                at += dictionary ? 2 : 1;
                while (true)
                {
                    while (at < s.Length && Space(s[at])) at++;
                    if (at >= s.Length) throw new InvalidDataException("lista sin cerrar en la página");
                    if (dictionary ? s[at] == '>' && at + 1 < s.Length && s[at + 1] == '>' : s[at] == ']') { at += dictionary ? 2 : 1; return true; }
                    if (!Token(s, ref at, out _, out _)) throw new InvalidDataException("lista sin cerrar en la página");
                }
            }
            if (c == '<') { while (at < s.Length && s[at] != '>') at++; at = Math.Min(s.Length, at + 1); return true; }
            if (c == ')' || c == '>' || c == ']' || c == '{' || c == '}') throw new InvalidDataException("signo suelto en la página");
            at++;
            while (at < s.Length && !Space(s[at]) && !Delimiter(s[at])) at++;
            if (c == '/') return true;
            isOperator = !(c >= '0' && c <= '9' || c == '-' || c == '+' || c == '.') && !Word(s, start, at);
            return true;
        }

        static bool Word(byte[] s, int start, int end)
        {
            var word = Encoding.Latin1.GetString(s, start, end - start);
            return word == "true" || word == "false" || word == "null";
        }

        static void SkipString(byte[] s, ref int at)
        {
            var depth = 0;
            for (; at < s.Length; at++)
            {
                if (s[at] == '\\') at++;
                else if (s[at] == '(') depth++;
                else if (s[at] == ')' && --depth == 0) { at++; return; }
            }
            throw new InvalidDataException("texto sin cerrar en la página");
        }

        /// <summary>From after BI to after its EI. The picture is raw bytes, so an EI counts only between spaces and followed by something that reads as content.</summary>
        static void SkipInlineImage(byte[] s, ref int at)
        {
            while (Token(s, ref at, out var start, out var isOperator))
            {
                if (!isOperator || at - start != 2 || s[start] != 'I' || s[start + 1] != 'D') continue;
                for (var i = at + 1; i + 1 < s.Length; i++)
                {
                    if (s[i] != 'E' || s[i + 1] != 'I' || !Space(s[i - 1]) || i + 2 < s.Length && !Space(s[i + 2])) continue;
                    var text = true;
                    for (var k = i + 2; k < Math.Min(s.Length, i + 22); k++) text &= s[k] < 127 && (s[k] >= 32 || Space(s[k]));
                    if (!text) continue;
                    at = i + 2;
                    return;
                }
                break;
            }
            throw new InvalidDataException("imagen sin cerrar en la página");
        }
    }
}
