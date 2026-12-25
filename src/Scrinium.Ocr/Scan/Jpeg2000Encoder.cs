using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace Scrinium.Search.Scan
{
    /// <summary>
    /// JPEG 2000 (T.800) encoder for the pictures of a page, as a PDF embeds them (/JPXDecode): 9/7 wavelet, one tile, one quality layer. For the same error it takes
    /// clearly less than JPEG, above all in a background that is almost even, and there are no 8x8 blocks to be seen.
    /// The quality is an error, not a size: every block of coefficients is cut where what is left would cost more bytes than the error it takes away.
    /// </summary>
    public static class Jpeg2000Encoder
    {
        const int MostLevels = 5, Block = 64, GuardBits = 2;

        // How much an error in a coefficient of each band weighs in the picture: levels from the finest
        static readonly double[] LowNorm = { 1.000, 1.965, 4.177, 8.403, 16.90, 33.84 };
        static readonly double[] SideNorm = { 2.022, 3.989, 8.355, 17.04, 34.27 };
        static readonly double[] DiagonalNorm = { 2.080, 3.865, 8.307, 17.18, 34.71 };
        static readonly double[] ColourNorm = { 1.732, 1.805, 1.573 };
        /// <summary>Less care with the colour than with the light, as JPEG does.</summary>
        const double ColourCare = 1.6;

        /// <param name="rgb">3 bytes per pixel, row after row.</param>
        /// <param name="quality">Like that of JPEG, 1 to 100: about the error that JPEG would leave.</param>
        public static byte[] Encode(byte[] rgb, int width, int height, bool gray, int quality)
        {
            var target = Step(quality);
            var levels = 0;
            while (levels < MostLevels && Math.Min(width, height) >> levels >= 16) levels++;

            var components = new List<Component>();
            foreach (var plane in Planes(rgb, width * height, gray))
            {
                var c = components.Count;
                var care = (gray ? 1 : ColourNorm[c]) / (c > 0 ? ColourCare : 1);
                components.Add(new Component(plane, width, height, levels, target / 4 / care)); // finer than asked: the cut decides
            }
            var blocks = new List<CodeBlock>();
            foreach (var c in components) foreach (var b in c.Bands) blocks.AddRange(b.Blocks);
            // An error of 1 weighs (step)^2 in any band, by the way the steps are chosen
            Parallel.ForEach(blocks, b => b.Encode(12.8));

            using (var f = new MemoryStream())
            {
                Codestream(f, components, width, height, levels);
                return Wrapped(f.ToArray(), width, height, gray);
            }
        }

        /// <summary>
        /// Error allowed, in levels of light, for a quality of JPEG. Chosen by looking at the photographs of a magazine, not by the error: about two thirds of the bytes, and much less in paper. With
        /// a higher figure the photographs lose their grain.
        /// </summary>
        static double Step(int quality)
        {
            quality = Math.Max(1, Math.Min(100, quality));
            var scale = quality < 50 ? 50.0 / quality : 2 - quality / 50.0; // that of the tables of JPEG
            return Math.Max(0.5, 42 * scale);
        }

        /// <summary>The light alone, or the light and how much blue and red it has.</summary>
        static IEnumerable<float[]> Planes(byte[] rgb, int n, bool gray)
        {
            var y = new float[n];
            for (int i = 0, j = 0; i < n; i++, j += 3) y[i] = (gray ? (299 * rgb[j] + 587 * rgb[j + 1] + 114 * rgb[j + 2]) / 1000 : 0.299f * rgb[j] + 0.587f * rgb[j + 1] + 0.114f * rgb[j + 2]) - 128f;
            if (gray) return new[] { y };
            float[] blue = new float[n], red = new float[n];
            for (int i = 0, j = 0; i < n; i++, j += 3)
            {
                blue[i] = -0.168736f * rgb[j] - 0.331264f * rgb[j + 1] + 0.5f * rgb[j + 2];
                red[i] = 0.5f * rgb[j] - 0.418688f * rgb[j + 1] - 0.081312f * rgb[j + 2];
            }
            return new[] { y, blue, red };
        }

        // ---- Wavelet and bands ----

        sealed class Component
        {
            public readonly List<Band> Bands = new List<Band>(); // the low one, then three per level from the coarsest

            public Component(float[] plane, int width, int height, int levels, double step)
            {
                int w = width, h = height;
                for (var level = 0; level < levels; level++)
                {
                    Forward(plane, width, w, h);
                    int lowW = (w + 1) / 2, lowH = (h + 1) / 2;
                    Bands.Insert(0, new Band(plane, width, lowW, lowH, w - lowW, h - lowH, 3, step / DiagonalNorm[level]));
                    Bands.Insert(0, new Band(plane, width, 0, lowH, lowW, h - lowH, 2, step / SideNorm[level]));
                    Bands.Insert(0, new Band(plane, width, lowW, 0, w - lowW, lowH, 1, step / SideNorm[level]));
                    w = lowW; h = lowH;
                }
                // The tone of the picture is here, in very few numbers: always exact (Windows.Data.Pdf rounds down what is missing, and white paper came out grey),
                // and all of a small picture, which may be only the colour of the ink
                Bands.Insert(0, new Band(plane, width, 0, 0, w, h, 0, Math.Min(step, 1) / LowNorm[levels]));
            }

            static void Forward(float[] p, int stride, int w, int h)
            {
                Parallel.For(0, (w + 15) / 16, part => // columns, 16 at a time
                {
                    var line = new float[h]; var spare = new float[h];
                    for (var x = part * 16; x < Math.Min(w, part * 16 + 16); x++)
                    {
                        for (var y = 0; y < h; y++) line[y] = p[y * stride + x];
                        Lift(line, spare, h);
                        for (var y = 0; y < h; y++) p[y * stride + x] = spare[y];
                    }
                });
                Parallel.For(0, (h + 15) / 16, part =>
                {
                    var line = new float[w]; var spare = new float[w];
                    for (var y = part * 16; y < Math.Min(h, part * 16 + 16); y++)
                    {
                        Array.Copy(p, y * stride, line, 0, w);
                        Lift(line, spare, w);
                        Array.Copy(spare, 0, p, y * stride, w);
                    }
                });
            }

            /// <summary>The low half of a line and then the high one.</summary>
            static void Lift(float[] a, float[] to, int n)
            {
                if (n == 1) { to[0] = a[0]; return; }
                Add(a, n, 1, -1.586134342f); Add(a, n, 0, -0.052980118f); Add(a, n, 1, 0.882911075f); Add(a, n, 0, 0.443506852f);
                const float K = 1.230174105f;
                var low = (n + 1) / 2;
                for (var i = 0; i < low; i++) to[i] = a[2 * i] / K;
                for (var i = 0; i < n / 2; i++) to[low + i] = a[2 * i + 1] * (K / 2);
            }

            static void Add(float[] a, int n, int from, float times)
            {
                for (var i = from; i < n; i += 2) a[i] += times * (a[i > 0 ? i - 1 : i + 1] + a[i + 1 < n ? i + 1 : i - 1]); // mirrored at both ends
            }
        }

        sealed class Band
        {
            public readonly int Exponent, Mantissa, Across, Down;
            public readonly List<CodeBlock> Blocks = new List<CodeBlock>();
            public int Planes { get { return GuardBits + Exponent - 1; } }

            public Band(float[] plane, int stride, int left, int top, int w, int h, int kind, double step)
            {
                var power = (int)Math.Floor(Math.Log(step, 2));
                Exponent = 8 - power;
                Mantissa = Math.Min(2047, (int)((step / Math.Pow(2, power) - 1) * 2048));
                var real = Math.Pow(2, power) * (1 + Mantissa / 2048.0);
                Across = (w + Block - 1) / Block; Down = (h + Block - 1) / Block;
                if (w == 0 || h == 0) { Across = Down = 0; return; }
                for (var y = 0; y < h; y += Block)
                    for (var x = 0; x < w; x += Block)
                        Blocks.Add(new CodeBlock(plane, stride, left + x, top + y, Math.Min(Block, w - x), Math.Min(Block, h - y), kind, (float)(1 / real)));
            }
        }

        // ---- Coefficients of a block, bit plane by bit plane (annex D) ----

        sealed class CodeBlock
        {
            const int RunContext = 17, EvenContext = 18;
            readonly int _w, _h, _kind, _line;
            readonly float[] _value; // magnitude in steps
            // With a border of one around, so that the neighbours need no care
            readonly int[] _size; readonly sbyte[] _sign; readonly byte[] _state;
            const byte Significant = 1, Visited = 2, Refined = 4;

            public byte[] Data; public int Length, Passes, Bits;

            public CodeBlock(float[] plane, int stride, int left, int top, int w, int h, int kind, float perStep)
            {
                _w = w; _h = h; _kind = kind; _line = w + 2;
                var n = _line * (h + 2);
                _value = new float[n]; _size = new int[n]; _sign = new sbyte[n]; _state = new byte[n];
                var most = 0; double energy = 0;
                for (var y = 0; y < h; y++)
                    for (var x = 0; x < w; x++)
                    {
                        var v = plane[(top + y) * stride + left + x] * perStep;
                        var i = (y + 1) * _line + x + 1;
                        _value[i] = Math.Abs(v); _size[i] = (int)_value[i]; _sign[i] = (sbyte)(v < 0 ? -1 : 1);
                        if (_size[i] > most) most = _size[i];
                        energy += v * v;
                    }
                while (most >> Bits != 0) Bits++;
                _care = kind == 0 ? 0 : Math.Max(Least, Math.Min(1.4, Math.Sqrt(energy / (w * h)) / Usual));
            }

            /// <summary>
            /// The grain of a dark floor is seen as much as that of a sky, but it is a small error: with the same price everywhere it was the first thing to go. A block with
            /// little contrast pays less for its bytes, and one with a lot pays more, where nobody sees the difference.
            /// </summary>
            readonly double _care;
            const double Least = 0.2, Usual = 4;

            MqEncoder _coder;
            double _gain; // error taken away by the current pass

            /// <param name="price">Squared steps of error that a byte must take away to be worth it.</param>
            public void Encode(double price)
            {
                if (Bits == 0) return;
                price *= _care;
                _coder = new MqEncoder(19);
                _coder.Start(0, 4); _coder.Start(RunContext, 3); _coder.Start(EvenContext, 46);
                var ends = new List<int>(); var gains = new List<double>();
                for (var plane = Bits - 1; plane >= 0; plane--)
                {
                    if (plane < Bits - 1)
                    {
                        _gain = 0; Neighbours(plane); ends.Add(_coder.Length); gains.Add(_gain);
                        _gain = 0; Refinement(plane); ends.Add(_coder.Length); gains.Add(_gain);
                    }
                    _gain = 0; Cleanup(plane); ends.Add(_coder.Length); gains.Add(_gain);
                    for (var i = 0; i < _state.Length; i++) _state[i] &= unchecked((byte)~Visited);
                }
                var all = _coder.Finish();
                _coder = null;

                // The best place to stop
                double best = 0, sum = 0;
                for (var p = 0; p < ends.Count; p++)
                {
                    sum += gains[p];
                    var length = p == ends.Count - 1 ? all.Length : Math.Min(all.Length, ends[p] + 4); // the bits of a pass are not all out when it ends
                    var worth = sum - price * length;
                    if (worth > best) { best = worth; Passes = p + 1; Length = length; }
                }
                while (Length > 0 && all[Length - 1] == 0xFF) Length--;
                if (Length == 0) Passes = 0;
                Data = all;
            }

            void Neighbours(int plane)
            {
                for (var top = 0; top < _h; top += 4)
                    for (var x = 0; x < _w; x++)
                        for (var y = top; y < Math.Min(_h, top + 4); y++)
                        {
                            var i = (y + 1) * _line + x + 1;
                            if ((_state[i] & Significant) != 0) continue;
                            var context = Around(i);
                            if (context == 0) continue;
                            Decide(i, context, plane);
                            _state[i] |= Visited;
                        }
            }

            void Refinement(int plane)
            {
                for (var top = 0; top < _h; top += 4)
                    for (var x = 0; x < _w; x++)
                        for (var y = top; y < Math.Min(_h, top + 4); y++)
                        {
                            var i = (y + 1) * _line + x + 1;
                            if ((_state[i] & (Significant | Visited)) != Significant) continue;
                            _coder.Encode((_state[i] & Refined) != 0 ? 16 : Around(i) != 0 ? 15 : 14, _size[i] >> plane & 1);
                            _state[i] |= Refined;
                            double before = _value[i] - ((_size[i] >> plane + 1) + 0.5) * (2 << plane), after = _value[i] - ((_size[i] >> plane) + 0.5) * (1 << plane);
                            _gain += before * before - after * after;
                        }
            }

            void Cleanup(int plane)
            {
                for (var top = 0; top < _h; top += 4)
                    for (var x = 0; x < _w; x++)
                    {
                        var y = top;
                        if (top + 4 <= _h && Quiet(x, top))
                        {
                            var run = 0;
                            while (run < 4 && _size[(top + run + 1) * _line + x + 1] >> plane == 0) run++;
                            _coder.Encode(RunContext, run < 4 ? 1 : 0);
                            if (run == 4) continue;
                            _coder.Encode(EvenContext, run >> 1); _coder.Encode(EvenContext, run & 1);
                            Appear((top + run + 1) * _line + x + 1, plane);
                            y = top + run + 1;
                        }
                        for (; y < Math.Min(_h, top + 4); y++)
                        {
                            var i = (y + 1) * _line + x + 1;
                            if ((_state[i] & (Significant | Visited)) == 0) Decide(i, Around(i), plane);
                        }
                    }
            }

            bool Quiet(int x, int top)
            {
                for (var y = top; y < top + 4; y++)
                {
                    var i = (y + 1) * _line + x + 1;
                    if ((_state[i] & (Significant | Visited)) != 0 || Around(i) != 0) return false;
                }
                return true;
            }

            void Decide(int i, int context, int plane)
            {
                var bit = _size[i] >> plane & 1;
                _coder.Encode(context, bit);
                if (bit != 0) Appear(i, plane);
            }

            /// <summary>Its first bit: from now on it counts, and its sign is written.</summary>
            void Appear(int i, int plane)
            {
                int across = Math.Max(-1, Math.Min(1, Signed(i - 1) + Signed(i + 1))), down = Math.Max(-1, Math.Min(1, Signed(i - _line) + Signed(i + _line)));
                var flip = across < 0 || across == 0 && down < 0;
                if (flip) { across = -across; down = -down; }
                var context = across == 1 ? 12 + down : 9 + down;
                _coder.Encode(context, (_sign[i] < 0) != flip ? 1 : 0);
                _state[i] |= Significant;
                double v = _value[i], left = v - 1.5 * (1 << plane);
                _gain += v * v - left * left;
            }

            int Signed(int i) { return (_state[i] & Significant) != 0 ? _sign[i] : 0; }

            int Around(int i)
            {
                int across = (_state[i - 1] & 1) + (_state[i + 1] & 1), down = (_state[i - _line] & 1) + (_state[i + _line] & 1);
                var corners = (_state[i - _line - 1] & 1) + (_state[i - _line + 1] & 1) + (_state[i + _line - 1] & 1) + (_state[i + _line + 1] & 1);
                if (_kind == 3)
                {
                    var sides = across + down;
                    if (corners >= 3) return 8;
                    if (corners == 2) return sides >= 1 ? 7 : 6;
                    if (corners == 1) return sides >= 2 ? 5 : sides == 1 ? 4 : 3;
                    return Math.Min(2, sides);
                }
                if (_kind == 1) { var t = across; across = down; down = t; }
                if (across == 2) return 8;
                if (across == 1) return down >= 1 ? 7 : corners >= 1 ? 6 : 5;
                if (down > 0) return down + 2;
                return Math.Min(2, corners);
            }
        }

        // ---- The file (annexes A and B) ----

        static void Codestream(MemoryStream f, List<Component> components, int width, int height, int levels)
        {
            Two(f, 0xFF4F);
            Two(f, 0xFF51); Two(f, 38 + 3 * components.Count); Two(f, 0); // size: one tile, 8 bits
            foreach (var v in new[] { width, height, 0, 0, width, height, 0, 0 }) Four(f, v);
            Two(f, components.Count);
            foreach (var c in components) { f.WriteByte(7); f.WriteByte(1); f.WriteByte(1); }
            Two(f, 0xFF52); Two(f, 12); f.WriteByte(0); f.WriteByte(0); Two(f, 1); f.WriteByte((byte)(components.Count == 3 ? 1 : 0)); // LRCP, one layer, light and colour apart
            f.WriteByte((byte)levels); f.WriteByte(4); f.WriteByte(4); f.WriteByte(0); f.WriteByte(0); // blocks of 64, wavelet 9/7
            for (var c = 0; c < components.Count; c++)
            {
                var bands = components[c].Bands;
                if (c == 0) { Two(f, 0xFF5C); Two(f, 3 + 2 * bands.Count); }
                else { Two(f, 0xFF5D); Two(f, 4 + 2 * bands.Count); f.WriteByte((byte)c); }
                f.WriteByte(GuardBits << 5 | 2);
                foreach (var b in bands) Two(f, b.Exponent << 11 | b.Mantissa);
            }

            using (var body = new MemoryStream())
            {
                for (var r = 0; r <= levels; r++)
                    foreach (var c in components) Packet(body, r == 0 ? c.Bands.GetRange(0, 1) : c.Bands.GetRange(3 * r - 2, 3));
                Two(f, 0xFF90); Two(f, 10); Two(f, 0); Four(f, 14 + (int)body.Length); f.WriteByte(0); f.WriteByte(1);
                Two(f, 0xFF93);
                body.WriteTo(f);
            }
            Two(f, 0xFFD9);
        }

        static void Packet(MemoryStream f, List<Band> bands)
        {
            var bits = new PacketBits(f);
            bits.Write(1, 1);
            foreach (var band in bands)
            {
                if (band.Blocks.Count == 0) continue;
                var left = new TagTree(band.Across, band.Down, i => band.Blocks[i].Passes > 0 ? 0 : 1);
                var empty = new TagTree(band.Across, band.Down, i => band.Planes - band.Blocks[i].Bits);
                for (var i = 0; i < band.Blocks.Count; i++)
                {
                    var b = band.Blocks[i];
                    left.Write(bits, i, 1);
                    if (b.Passes == 0) continue;
                    empty.Write(bits, i, int.MaxValue);
                    var n = b.Passes;
                    if (n == 1) bits.Write(0, 1);
                    else if (n == 2) bits.Write(2, 2);
                    else if (n <= 5) bits.Write(0xC | n - 3, 4);
                    else if (n <= 36) bits.Write(0x1E0 | n - 6, 9);
                    else bits.Write(0xFF80 | n - 37, 16);
                    int usual = 3 + Log2(n), more = Math.Max(0, Log2(b.Length) + 1 - usual);
                    for (var k = 0; k < more; k++) bits.Write(1, 1);
                    bits.Write(0, 1);
                    bits.Write(b.Length, usual + more);
                }
            }
            bits.Finish();
            foreach (var band in bands) foreach (var b in band.Blocks) if (b.Passes > 0) f.Write(b.Data, 0, b.Length);
        }

        static int Log2(int v) { var n = 0; while (v >> n + 1 != 0) n++; return n; }

        sealed class PacketBits
        {
            readonly Stream _f; int _now, _room = 8;
            public PacketBits(Stream f) { _f = f; }

            public void Write(int value, int count)
            {
                for (var i = count - 1; i >= 0; i--)
                {
                    _now = _now << 1 | value >> i & 1;
                    if (--_room == 0) { _f.WriteByte((byte)_now); _room = _now == 0xFF ? 7 : 8; _now = 0; } // a 0 comes after 0xFF
                }
            }

            public void Finish()
            {
                var started = _room < 8; // also when the last byte was 0xFF, which cannot end it
                if (started) _f.WriteByte((byte)(_now << _room));
            }
        }

        /// <summary>A number for each block, told by what it adds to the least of its surroundings.</summary>
        sealed class TagTree
        {
            sealed class Node { public Node Parent; public int Value = int.MaxValue, Told; public bool Known; }
            readonly List<Node> _leaves = new List<Node>();

            public TagTree(int across, int down, Func<int, int> value)
            {
                var level = _leaves; int w = across, h = down;
                for (var i = 0; i < w * h; i++) level.Add(new Node { Value = value(i) });
                while (level.Count > 1)
                {
                    int pw = (w + 1) / 2, ph = (h + 1) / 2;
                    var parents = new List<Node>();
                    for (var i = 0; i < pw * ph; i++) parents.Add(new Node());
                    for (var i = 0; i < level.Count; i++)
                    {
                        var p = level[i].Parent = parents[i / w / 2 * pw + i % w / 2];
                        p.Value = Math.Min(p.Value, level[i].Value);
                    }
                    level = parents; w = pw; h = ph;
                }
            }

            public void Write(PacketBits bits, int leaf, int below)
            {
                var path = new Stack<Node>();
                for (var n = _leaves[leaf]; n != null; n = n.Parent) path.Push(n);
                var least = 0;
                foreach (var n in path)
                {
                    if (n.Told > least) least = n.Told;
                    while (least < below)
                    {
                        if (least >= n.Value) { if (!n.Known) { bits.Write(1, 1); n.Known = true; } break; }
                        bits.Write(0, 1); least++;
                    }
                    n.Told = least;
                }
            }
        }

        /// <summary>The boxes of a .jp2 file around the data: some readers want them.</summary>
        static byte[] Wrapped(byte[] data, int width, int height, bool gray)
        {
            using (var f = new MemoryStream())
            {
                Four(f, 12); Name(f, "jP  "); Four(f, 0x0D0A870A);
                Four(f, 20); Name(f, "ftyp"); Name(f, "jp2 "); Four(f, 0); Name(f, "jp2 ");
                Four(f, 45); Name(f, "jp2h");
                Four(f, 22); Name(f, "ihdr"); Four(f, height); Four(f, width); Two(f, gray ? 1 : 3); f.WriteByte(7); f.WriteByte(7); f.WriteByte(0); f.WriteByte(0);
                Four(f, 15); Name(f, "colr"); f.WriteByte(1); f.WriteByte(0); f.WriteByte(0); Four(f, gray ? 17 : 16);
                Four(f, 8 + data.Length); Name(f, "jp2c");
                f.Write(data, 0, data.Length);
                return f.ToArray();
            }
        }

        static void Name(Stream f, string s) { foreach (var c in s) f.WriteByte((byte)c); }
        static void Two(Stream f, int v) { f.WriteByte((byte)(v >> 8)); f.WriteByte((byte)v); }
        static void Four(Stream f, int v) { Two(f, v >> 16); Two(f, v); }
    }
}
