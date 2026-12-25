using System;
using System.Collections.Generic;

namespace Scrinium.Search.Scan
{
    /// <summary>
    /// Evens out the paper of a page. A page that was photographed has more light in some places than in others, colder or warmer, the shade of the fold, and a strip of
    /// another colour at the edges where the picture was straightened; an old one is yellow. The colour of the paper is found at every place and each dot is divided by it,
    /// which takes all of that away at once and leaves the ink and the pictures as they would be under an even light.
    /// </summary>
    public static class PaperLight
    {
        public const int AsItIs = 0, Even = 1, White = 2;

        /// <summary>Of the light of the paper: over the first it is paper, stains and what shows through from the other side; under the second it is something written.</summary>
        const double Clean = 0.88, Written = 0.76;

        /// <summary>How much a cell may differ from the next one and be the same sheet: light changes little by little, the edge of a picture does not.</summary>
        const double Step = 0.10;

        /// <returns>Other pixels, or the same ones when there is nothing to do: no paper is to be seen, as in a cover.</returns>
        /// <param name="even">The colour the paper takes when it is only evened; null = its own.</param>
        /// <param name="clean">On white paper, the lone specks go as well.</param>
        public static byte[] Apply(byte[] rgb, int w, int h, double dpi, int mode, double[] even = null, bool clean = false)
        {
            if (mode != Even && mode != White || w < 40 || h < 40) return rgb;
            if (dpi < 100 || dpi > 1200) dpi = Math.Max(w, h) / 11.0;
            var cell = Math.Max(6, (int)Math.Round(dpi / 12));
            int cw = (w + cell - 1) / cell, ch = (h + cell - 1) / cell;
            var light = Cells(rgb, w, h, cell, cw, ch, out var level, out var rough);
            var paper = Paper(light, level, rough, cw, ch);
            if (Usual(light, paper) is not { } usual) return rgb;

            var white = mode == White && !Tinted(usual);
            var target = white ? new double[] { 255, 255, 255 } : even ?? usual;

            Spread(light, paper, cw, ch);
            Smooth(light, cw, ch);

            var result = new byte[rgb.Length];
            var bare = new byte[w * h]; // the light of each dot against its paper, 200 = the same
            for (var y = 0; y < h; y++)
            {
                double fy = Math.Max(0, Math.Min(ch - 1, (y + 0.5) / cell - 0.5)); int y0 = Math.Min(ch - 1, (int)fy), y1 = Math.Min(ch - 1, y0 + 1); fy -= y0;
                for (var x = 0; x < w; x++)
                {
                    double fx = Math.Max(0, Math.Min(cw - 1, (x + 0.5) / cell - 0.5)); int x0 = Math.Min(cw - 1, (int)fx), x1 = Math.Min(cw - 1, x0 + 1); fx -= x0;
                    double a = (1 - fx) * (1 - fy), b = fx * (1 - fy), c = (1 - fx) * fy, d = fx * fy;
                    int i00 = (y0 * cw + x0) * 3, i10 = (y0 * cw + x1) * 3, i01 = (y1 * cw + x0) * 3, i11 = (y1 * cw + x1) * 3, i = (y * w + x) * 3;
                    double r = Math.Min(1, rgb[i] / (light[i00] * a + light[i10] * b + light[i01] * c + light[i11] * d)),
                        g = Math.Min(1, rgb[i + 1] / (light[i00 + 1] * a + light[i10 + 1] * b + light[i01 + 1] * c + light[i11 + 1] * d)),
                        l = Math.Min(1, rgb[i + 2] / (light[i00 + 2] * a + light[i10 + 2] * b + light[i01 + 2] * c + light[i11 + 2] * d));
                    var seen = 0.299 * r + 0.587 * g + 0.114 * l;
                    bare[y * w + x] = (byte)(seen * 200);
                    if (white)
                    {
                        // Only where there is paper: the light parts of a photograph are not stains. And a clear colour is not one either
                        var there = (paper[y0 * cw + x0] ? a : 0) + (paper[y0 * cw + x1] ? b : 0) + (paper[y1 * cw + x0] ? c : 0) + (paper[y1 * cw + x1] ? d : 0);
                        var colour = Math.Max(r, Math.Max(g, l)) - Math.Min(r, Math.Min(g, l));
                        var lift = there * Math.Max(0, Math.Min(1, (seen - Written) / (Clean - Written))) * Math.Max(0, Math.Min(1, (0.22 - colour) / 0.10));
                        r += (1 - r) * lift; g += (1 - g) * lift; l += (1 - l) * lift;
                    }
                    result[i] = (byte)(r * target[0] + 0.5); result[i + 1] = (byte)(g * target[1] + 0.5); result[i + 2] = (byte)(l * target[2] + 0.5);
                }
            }
            ClearEdges(result, bare, w, h, dpi, target);
            if (white && clean) ClearSpecks(result, bare, w, h, dpi);
            return result;
        }

        /// <summary>The usual colour of the paper of a page; null when hardly any is seen.</summary>
        public static double[] Colour(byte[] rgb, int w, int h)
        {
            if (w < 40 || h < 40) return null;
            var cell = Math.Max(6, Math.Max(w, h) / 132);
            int cw = (w + cell - 1) / cell, ch = (h + cell - 1) / cell;
            var light = Cells(rgb, w, h, cell, cw, ch, out var level, out var rough);
            return Usual(light, Paper(light, level, rough, cw, ch));
        }

        /// <summary>
        /// Paper that is blue or green was chosen so; old paper only goes yellow or brown. In a book that was photographed, the sheets with the coldest light have 4 % more blue
        /// than red, and a cover of a pale blue, 8 %.
        /// </summary>
        public static bool Tinted(double[] paper) => Math.Max(paper[1], paper[2]) > paper[0] * 1.06;

        static double[] Usual(double[] light, bool[] paper)
        {
            var share = 0; foreach (var p in paper) if (p) share++;
            if (share < paper.Length * 0.25) return null;
            // Two papers at once, as in a cover laid open: each is right as it is. The light alone makes the tinge vary by a quarter over a sheet, and those two are 2.9 times apart
            var tinge = new List<double>();
            for (var c = 0; c < paper.Length; c++) if (paper[c]) tinge.Add(light[c * 3 + 2] / light[c * 3]);
            tinge.Sort();
            if (tinge[tinge.Count * 19 / 20] > tinge[tinge.Count / 20] * 1.7) return null;
            var usual = new double[3];
            for (var c = 0; c < paper.Length; c++) if (paper[c]) for (var k = 0; k < 3; k++) usual[k] += light[c * 3 + k] / share;
            return usual;
        }

        /// <summary>The colour of the lighter dots of every cell (among ink they are the paper), how light they are, and how much they differ from one another.</summary>
        static double[] Cells(byte[] rgb, int w, int h, int cell, int cw, int ch, out double[] level, out double[] rough)
        {
            var light = new double[cw * ch * 3]; level = new double[cw * ch]; rough = new double[cw * ch];
            var hist = new int[256];
            for (var cy = 0; cy < ch; cy++)
                for (var cx = 0; cx < cw; cx++)
                {
                    Array.Clear(hist, 0, 256);
                    int x1 = Math.Min(w, (cx + 1) * cell), y1 = Math.Min(h, (cy + 1) * cell), total = 0;
                    for (var y = cy * cell; y < y1; y++) for (var x = cx * cell; x < x1; x++) { hist[Gray(rgb, (y * w + x) * 3)]++; total++; }
                    int At(double part) { var seen = 0; for (var v = 0; v < 256; v++) { seen += hist[v]; if (seen >= total * part) return v; } return 255; }
                    int from = At(0.65), to = At(0.95); long r = 0, g = 0, b = 0, n = 0;
                    for (var y = cy * cell; y < y1; y++)
                        for (var x = cx * cell; x < x1; x++)
                        {
                            var i = (y * w + x) * 3; var v = Gray(rgb, i);
                            if (v >= from && v <= to) { r += rgb[i]; g += rgb[i + 1]; b += rgb[i + 2]; n++; }
                        }
                    var at = cy * cw + cx;
                    light[at * 3] = Math.Max(1, r / (double)n); light[at * 3 + 1] = Math.Max(1, g / (double)n); light[at * 3 + 2] = Math.Max(1, b / (double)n);
                    level[at] = 0.299 * light[at * 3] + 0.587 * light[at * 3 + 1] + 0.114 * light[at * 3 + 2];
                    rough[at] = (to - At(0.5)) / Math.Max(1, level[at]);
                }
            return light;
        }

        static int Gray(byte[] rgb, int i) => (299 * rgb[i] + 587 * rgb[i + 1] + 114 * rgb[i + 2]) / 1000;

        /// <summary>From the most usual light of the page, every cell that is reached without a jump.</summary>
        static bool[] Paper(double[] light, double[] level, double[] rough, int cw, int ch)
        {
            var hist = new int[256];
            foreach (var v in level) hist[(int)v]++;
            int usual = 255, best = 0;
            for (var v = 90; v < 255; v++) // 255 is what a program filled a corner with, not a sheet that was scanned
            {
                var sum = 0; for (var k = v - 5; k <= Math.Min(254, v + 5); k++) sum += hist[k];
                if (sum > best) { best = sum; usual = v; }
            }
            var paper = new bool[level.Length]; var queue = new Queue<int>();
            for (var c = 0; c < level.Length; c++) if (Math.Abs(level[c] - usual) <= 6 && rough[c] < 0.12) { paper[c] = true; queue.Enqueue(c); }
            while (queue.Count > 0)
            {
                int c = queue.Dequeue(), y = c / cw, x = c - y * cw;
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        int yy = y + dy, xx = x + dx, o = yy * cw + xx;
                        if (yy < 0 || yy >= ch || xx < 0 || xx >= cw || paper[o] || level[o] < usual * 0.45 || rough[o] > 0.2) continue;
                        var same = true;
                        for (var k = 0; k < 3; k++) same &= Math.Abs(light[o * 3 + k] - light[c * 3 + k]) <= Step * light[c * 3 + k];
                        // The tinge does not drift far: a pale sky that fades into the paper stays out
                        same &= Math.Abs(light[o * 3] / light[o * 3 + 2] - light[c * 3] / light[c * 3 + 2]) < 0.08;
                        if (same) { paper[o] = true; queue.Enqueue(o); }
                    }
            }
            return paper;
        }

        /// <summary>Where the paper is not seen it takes that of the nearest places where it is.</summary>
        static void Spread(double[] light, bool[] paper, int cw, int ch)
        {
            var known = (bool[])paper.Clone(); var edge = new List<int>();
            for (var c = 0; c < known.Length; c++) if (!known[c]) edge.Add(c);
            while (edge.Count > 0)
            {
                var left = new List<int>(); var found = new List<(int Cell, double R, double G, double B)>();
                foreach (var c in edge)
                {
                    int y = c / cw, x = c - y * cw, n = 0; double r = 0, g = 0, b = 0;
                    for (var yy = Math.Max(0, y - 1); yy <= Math.Min(ch - 1, y + 1); yy++)
                        for (var xx = Math.Max(0, x - 1); xx <= Math.Min(cw - 1, x + 1); xx++)
                        {
                            var o = yy * cw + xx;
                            if (known[o]) { r += light[o * 3]; g += light[o * 3 + 1]; b += light[o * 3 + 2]; n++; }
                        }
                    if (n == 0) left.Add(c); else found.Add((c, r / n, g / n, b / n));
                }
                if (found.Count == 0) return;
                foreach (var f in found) { known[f.Cell] = true; light[f.Cell * 3] = f.R; light[f.Cell * 3 + 1] = f.G; light[f.Cell * 3 + 2] = f.B; }
                edge = left;
            }
        }

        /// <summary>The average of each cell and those around it: what is in one cell alone is the grain of the paper or a letter, not the light.</summary>
        static void Smooth(double[] light, int cw, int ch)
        {
            for (var pass = 0; pass < 2; pass++)
            {
                var from = (double[])light.Clone();
                for (var y = 0; y < ch; y++)
                    for (var x = 0; x < cw; x++)
                        for (var k = 0; k < 3; k++)
                        {
                            double sum = 0; var n = 0;
                            for (var yy = Math.Max(0, y - 1); yy <= Math.Min(ch - 1, y + 1); yy++)
                                for (var xx = Math.Max(0, x - 1); xx <= Math.Min(cw - 1, x + 1); xx++) { sum += from[(yy * cw + xx) * 3 + k]; n++; }
                            light[(y * cw + x) * 3 + k] = sum / n;
                        }
            }
        }

        /// <summary>
        /// A speck with nothing around it. On old paper they pass for its grain; on white they are all that is seen. A full stop or an accent has its letter near.
        /// </summary>
        static void ClearSpecks(byte[] rgb, byte[] bare, int w, int h, double dpi)
        {
            int most = Math.Max(2, (int)(dpi * 0.03)), near = Math.Max(3, (int)(dpi * 0.12));
            var count = new int[(w + 1) * (h + 1)];
            for (var y = 0; y < h; y++)
                for (int x = 0, row = 0; x < w; x++) { if (bare[y * w + x] < 176) row++; count[(y + 1) * (w + 1) + x + 1] = count[y * (w + 1) + x + 1] + row; }
            int In(int x0, int y0, int x1, int y1)
            {
                x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(w, x1); y1 = Math.Min(h, y1);
                return count[y1 * (w + 1) + x1] - count[y0 * (w + 1) + x1] - count[y1 * (w + 1) + x0] + count[y0 * (w + 1) + x0];
            }
            var seen = new bool[w * h]; var blob = new List<int>();
            for (var start = 0; start < bare.Length; start++)
            {
                if (bare[start] >= 176 || seen[start]) continue;
                blob.Clear(); blob.Add(start); seen[start] = true;
                int left = w, right = 0, top = h, bottom = 0;
                for (var k = 0; k < blob.Count; k++)
                {
                    int i = blob[k], y = i / w, x = i - y * w;
                    left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                    for (var yy = Math.Max(0, y - 1); yy <= Math.Min(h - 1, y + 1); yy++)
                        for (var xx = Math.Max(0, x - 1); xx <= Math.Min(w - 1, x + 1); xx++)
                        {
                            var o = yy * w + xx;
                            if (bare[o] < 176 && !seen[o]) { seen[o] = true; blob.Add(o); }
                        }
                }
                if (right - left >= most || bottom - top >= most) continue;
                // Other specks around do not save it: that much ink would be a letter
                if (In(left - near, top - near, right + near + 1, bottom + near + 1) - blob.Count > most * most) continue;
                for (var y = Math.Max(0, top - 2); y <= Math.Min(h - 1, bottom + 2); y++)
                    for (var x = Math.Max(0, left - 2); x <= Math.Min(w - 1, right + 2); x++) { var o = (y * w + x) * 3; rgb[o] = rgb[o + 1] = rgb[o + 2] = 255; }
            }
        }

        /// <summary>
        /// The table, the black of the scanner or the next page seen at the edge of the sheet: something darker than the paper, stuck to the edge, long and narrow.
        /// A letter cut by the edge is short, and a picture that reaches it is deep; both stay.
        /// </summary>
        static void ClearEdges(byte[] rgb, byte[] bare, int w, int h, double dpi, double[] paper)
        {
            int deep = (int)(dpi * 0.3), least = (int)(dpi * 0.5), margin = Math.Max(1, (int)(dpi * 0.02));
            var seen = new bool[w * h]; var area = new List<int>();
            void From(int start)
            {
                if (seen[start] || bare[start] >= 170) return;
                area.Clear(); area.Add(start); seen[start] = true;
                int left = w, right = 0, top = h, bottom = 0;
                for (var k = 0; k < area.Count; k++)
                {
                    int i = area[k], y = i / w, x = i - y * w;
                    left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                    if (x > 0 && !seen[i - 1] && bare[i - 1] < 170) { seen[i - 1] = true; area.Add(i - 1); }
                    if (x < w - 1 && !seen[i + 1] && bare[i + 1] < 170) { seen[i + 1] = true; area.Add(i + 1); }
                    if (y > 0 && !seen[i - w] && bare[i - w] < 170) { seen[i - w] = true; area.Add(i - w); }
                    if (y < h - 1 && !seen[i + w] && bare[i + w] < 170) { seen[i + w] = true; area.Add(i + w); }
                }
                int across = right - left + 1, down = bottom - top + 1;
                // Every part of it near an edge, so a frame of the scanner around the whole sheet counts too
                var inside = 0;
                foreach (var i in area) { int y = i / w, x = i - y * w; if (x >= deep && x < w - deep && y >= deep && y < h - deep) inside++; }
                if (Math.Max(across, down) < least || inside > area.Count * 0.01) return;
                foreach (var i in area)
                {
                    int y = i / w, x = i - y * w;
                    for (var yy = Math.Max(0, y - margin); yy <= Math.Min(h - 1, y + margin); yy++)
                        for (var xx = Math.Max(0, x - margin); xx <= Math.Min(w - 1, x + margin); xx++)
                        {
                            var o = (yy * w + xx) * 3;
                            rgb[o] = (byte)paper[0]; rgb[o + 1] = (byte)paper[1]; rgb[o + 2] = (byte)paper[2];
                        }
                }
            }
            for (var x = 0; x < w; x++) { From(x); From((h - 1) * w + x); }
            for (var y = 0; y < h; y++) { From(y * w); From(y * w + w - 1); }
        }
    }
}
