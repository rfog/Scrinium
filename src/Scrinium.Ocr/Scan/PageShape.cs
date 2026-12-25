using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrinium.Search.Scan
{
    /// <summary>A rectangle in parts of the page, from 0 to 1.</summary>
    public readonly record struct PageBox(double Left, double Top, double Right, double Bottom)
    {
        public static readonly PageBox Whole = new(0, 0, 1, 1);
        public double Width => Right - Left;
        public double Height => Bottom - Top;
    }

    /// <summary>The same in dots.</summary>
    public readonly record struct PixelBox(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;

        /// <summary>One dot at least, inside the page.</summary>
        public static PixelBox Of(PageBox box, int width, int height)
        {
            int left = Math.Clamp((int)Math.Round(box.Left * width), 0, width - 1), top = Math.Clamp((int)Math.Round(box.Top * height), 0, height - 1);
            return new(left, top, Math.Clamp((int)Math.Round(box.Right * width), left + 1, width), Math.Clamp((int)Math.Round(box.Bottom * height), top + 1, height));
        }

        public PixelBox Within(PixelBox other)
        {
            int left = Math.Clamp(Left, other.Left, other.Right - 1), top = Math.Clamp(Top, other.Top, other.Bottom - 1);
            return new(left, top, Math.Clamp(Right, left + 1, other.Right), Math.Clamp(Bottom, top + 1, other.Bottom));
        }
    }

    /// <summary>
    /// How a page lies in its picture: how much its lines lean, where the sheet ends (around it there may be the black of the scanner, a white strip or the next page) and where what is
    /// printed is. The two boxes are those of the page once it is straightened about its middle, and keeps the size of the picture.
    /// </summary>
    public sealed class PageShape
    {
        /// <summary>Longest side the page is looked at with.</summary>
        public const int Side = 1400;

        /// <summary>Lines that lean more than this were laid so.</summary>
        public const double MostAngle = 8;

        /// <summary>Under this nobody sees it, and turning a page always blurs it a little.</summary>
        public const double LeastAngle = 0.15;

        /// <summary>Degrees the page has to be turned clockwise to be straight; 0 = it is, or there are not enough lines to know.</summary>
        public double Angle { get; init; }
        public PageBox Sheet { get; init; } = PageBox.Whole;

        /// <summary>Null = nothing is printed.</summary>
        public PageBox? Printed { get; init; }

        /// <param name="chosen">The angle it will be turned, when it is not the one to be found out.</param>
        public static PageShape Measure(ScanImage page, double? chosen = null)
        {
            var small = new Small(page);
            var pieces = small.Pieces();
            var angle = chosen ?? Lean(small, pieces);
            if (angle != 0)
            {
                small = new Small(PageCut.Apply(small.Image, angle, new PixelBox(0, 0, small.W, small.H)));
                pieces = small.Pieces();
            }
            var sheet = Edges(small, Printing(small, pieces, PageBox.Whole));
            var printed = Printing(small, pieces, sheet);
            return new PageShape { Angle = angle, Sheet = sheet, Printed = printed };
        }

        /// <summary>A run of dots of ink that touch.</summary>
        sealed class Piece
        {
            public int X0, Y0, X1, Y1, Count;
            public int Width => X1 - X0;
            public int Height => Y1 - Y0;
        }

        /// <summary>The page reduced, with the usual light around each place.</summary>
        sealed class Small
        {
            public readonly ScanImage Image;
            public readonly int W, H;
            readonly byte[] _gray;
            readonly bool[] _ink;
            /// <summary>The usual light of what is lighter in it.</summary>
            public readonly int Paper;

            /// <summary>A good part of it is light and even: it is not a photograph that fills the page, where dark things by the edge are its own.</summary>
            public readonly bool HasPaper;

            public Small(ScanImage page)
            {
                Image = new Scrinium.Ocr.RgbPicture(page).Turned(0, Side);
                (W, H) = (Image.Width, Image.Height);
                _gray = new byte[W * H];
                for (var i = 0; i < _gray.Length; i++) _gray[i] = (byte)((299 * Image.Rgb[i * 3] + 587 * Image.Rgb[i * 3 + 1] + 114 * Image.Rgb[i * 3 + 2]) / 1000);
                // The paper of a place is its lighter dots, also those of the places beside it, as one may be all ink
                var cell = Math.Max(8, Side / 50);
                int cw = (W + cell - 1) / cell, ch = (H + cell - 1) / cell;
                var light = new int[cw * ch];
                var hist = new int[256];
                for (var cy = 0; cy < ch; cy++)
                    for (var cx = 0; cx < cw; cx++)
                    {
                        Array.Clear(hist, 0, 256);
                        var n = 0;
                        for (var y = cy * cell; y < Math.Min(H, (cy + 1) * cell); y++) for (var x = cx * cell; x < Math.Min(W, (cx + 1) * cell); x++) { hist[_gray[y * W + x]]++; n++; }
                        int seen = 0, v = 255;
                        for (; v > 0; v--) if ((seen += hist[v]) >= n * 0.3) break;
                        light[cy * cw + cx] = v;
                    }
                Paper = light.Order().ElementAt(light.Length * 3 / 4);
                HasPaper = Paper > 120 && light.Count(l => Math.Abs(l - Paper) < Paper * 0.1) > light.Length * 0.4;
                _ink = new bool[W * H];
                var around = new List<int>();
                for (var cy = 0; cy < ch; cy++)
                    for (var cx = 0; cx < cw; cx++)
                    {
                        around.Clear();
                        for (var y = Math.Max(0, cy - 1); y <= Math.Min(ch - 1, cy + 1); y++) for (var x = Math.Max(0, cx - 1); x <= Math.Min(cw - 1, cx + 1); x++) around.Add(light[y * cw + x]);
                        around.Sort();
                        var limit = around[around.Count * 2 / 3] * 0.76;
                        for (var y = cy * cell; y < Math.Min(H, (cy + 1) * cell); y++) for (var x = cx * cell; x < Math.Min(W, (cx + 1) * cell); x++) _ink[y * W + x] = _gray[y * W + x] < limit;
                    }
            }

            /// <summary>
            /// At one side at least there is no paper between the piece and the edge. Of something wide and dark only its border is a piece, whole or in stretches,
            /// away from the edge, as further out all is as dark; what is printed on the page has paper at both sides.
            /// </summary>
            public bool DarkOutside(Piece p)
            {
                bool Dark(int x0, int y0, int x1, int y1)
                {
                    if (x1 <= x0 || y1 <= y0) return false;
                    int paper = 0, most = (x1 - x0) * (y1 - y0) / 30;
                    for (var y = y0; y < y1; y++) for (var x = x0; x < x1; x++) if (_gray[y * W + x] > Paper * 0.6 && ++paper > most) return false;
                    return true;
                }
                if (!HasPaper) return false;
                int y0 = p.Y0 + p.Height / 4, y1 = p.Y1 - p.Height / 4, x0 = p.X0 + p.Width / 4, x1 = p.X1 - p.Width / 4;
                return Dark(0, y0, p.X0, y1) || Dark(p.X1, y0, W, y1) || Dark(x0, 0, x1, p.Y0) || Dark(x0, p.Y1, x1, H);
            }

            public List<Piece> Pieces()
            {
                var found = new List<Piece>();
                var seen = new bool[_ink.Length];
                var left = new Stack<int>();
                for (var start = 0; start < _ink.Length; start++)
                {
                    if (!_ink[start] || seen[start]) continue;
                    var piece = new Piece { X0 = W, Y0 = H };
                    seen[start] = true;
                    left.Push(start);
                    while (left.Count > 0)
                    {
                        var at = left.Pop();
                        int x = at % W, y = at / W;
                        piece.Count++;
                        piece.X0 = Math.Min(piece.X0, x); piece.X1 = Math.Max(piece.X1, x + 1); piece.Y0 = Math.Min(piece.Y0, y); piece.Y1 = Math.Max(piece.Y1, y + 1);
                        for (var yy = Math.Max(0, y - 1); yy <= Math.Min(H - 1, y + 1); yy++)
                            for (var xx = Math.Max(0, x - 1); xx <= Math.Min(W - 1, x + 1); xx++)
                            {
                                var next = yy * W + xx;
                                if (_ink[next] && !seen[next]) { seen[next] = true; left.Push(next); }
                            }
                    }
                    if (piece.Count >= 4) found.Add(piece);
                }
                return found;
            }
        }

        // ---- How much it leans ----

        /// <summary>The feet of the letters fall in as few rows as possible when the lines are level.</summary>
        static double Lean(Small page, List<Piece> pieces)
        {
            int longest = Math.Max(page.W, page.H), most = longest / 22;
            var letters = pieces.Where(p => p.Height >= 5 && p.Height <= most && p.Width <= most * 5 && p.Count >= 8 && p.X0 > 2 && p.X1 < page.W - 2).ToList();
            if (letters.Count < 40) return 0;
            var feet = letters.Select(p => (X: (p.X0 + p.X1) / 2.0 - page.W / 2.0, Y: (double)p.Y1)).ToArray();
            const int Fine = 2; // rows of half a dot
            var rows = new double[(page.H + page.W) * Fine];
            double Score(double degrees)
            {
                Array.Clear(rows, 0, rows.Length);
                var slope = Math.Tan(degrees * Math.PI / 180);
                foreach (var (x, y) in feet)
                {
                    var row = (y + x * slope + page.W / 2.0) * Fine;
                    var at = Math.Clamp((int)row, 1, rows.Length - 3);
                    var part = row - at;
                    rows[at - 1] += 0.5 * (1 - part); rows[at] += 1 - part * 0.5; rows[at + 1] += 0.5 + part * 0.5; rows[at + 2] += part * 0.5;
                }
                double sum = 0; foreach (var r in rows) sum += r * r;
                return sum;
            }
            double best = 0, top = 0;
            var all = new List<double>();
            for (var a = -MostAngle; a <= MostAngle + 0.001; a += 0.1) { var s = Score(a); all.Add(s); if (s > top) (best, top) = (a, s); }
            all.Sort();
            // With no lines, as in a drawing, all the angles are about as good
            if (top < all[all.Count / 2] * 1.6 || Math.Abs(best) > MostAngle - 0.2) return 0;
            for (double a = best - 0.1, end = best + 0.1; a <= end; a += 0.02) { var s = Score(a); if (s > top) (best, top) = (a, s); }
            return Math.Abs(best) < LeastAngle ? 0 : Math.Round(best, 2);
        }

        // ---- What is printed ----

        static PageBox? Printing(Small page, List<Piece> pieces, PageBox sheet)
        {
            var longest = Math.Max(page.W, page.H);
            double close = longest / 25.0, rim = longest / 100.0;
            double left = sheet.Left * page.W, right = sheet.Right * page.W, top = sheet.Top * page.H, bottom = sheet.Bottom * page.H;
            // How far the middle and the nearest side of a piece are from the edge of the sheet
            double Middle(Piece p) { double x = (p.X0 + p.X1) / 2.0, y = (p.Y0 + p.Y1) / 2.0; return Math.Min(Math.Min(x - left, right - x), Math.Min(y - top, bottom - y)); }
            double Nearest(Piece p) => Math.Min(Math.Min(p.X0 - left, right - p.X1), Math.Min(p.Y0 - top, bottom - p.Y1));
            var solid = pieces.Where(p => p.Height >= 4 && p.Count >= 10 && Middle(p) > 0
                && !(Nearest(p) < rim && (Middle(p) < longest * 0.04 || p.Width < page.W / 5 || p.Height < page.H / 10))
                // What is seen around the sheet goes round its corners in one piece: large, and nearly all of it empty
                && !(Nearest(p) < rim && p.Count < 0.2 * p.Width * p.Height && p.Width > page.W / 2 && p.Height > page.H / 2)
                && !((p.Count < 0.2 * p.Width * p.Height || p.Width < page.W / 12 || p.Height < page.H / 12) && page.DarkOutside(p))
                // The shade of the fold or the edge of the sheet: long, thin and by the side
                && !(p.Height > page.H / 8 && p.Width < page.W / 12 && Middle(p) < page.W / 6.0)
                && !(p.Width > page.W / 4 && p.Height < page.H / 30 && Middle(p) < page.H / 16.0)).ToList();
            var usual = solid.Count == 0 ? 0 : solid.Select(p => p.Height).Order().ElementAt(solid.Count / 2);
            // A speck has nothing beside it, and by the edge there is more dirt than print; a page number of one figure is alone too, but it is as large as a letter
            var kept = solid.Where(p =>
            {
                var beside = solid.Count(o => o != p && o.Height >= usual * 0.7 && Math.Abs(o.X0 + o.X1 - p.X0 - p.X1) < 2 * close && Math.Abs(o.Y0 + o.Y1 - p.Y0 - p.Y1) < close);
                var letter = p.Height >= usual * 0.7 && p.Count >= usual;
                if (Middle(p) < longest * 0.02) return beside >= 4;
                if (Middle(p) < longest * 0.035) return beside >= 4 || letter && p.Height <= usual * 1.8 && p.Width <= usual * 2;
                return beside > 0 || letter;
            }).ToList();
            if (kept.Count == 0) return null;
            return new PageBox((double)kept.Min(p => p.X0) / page.W, (double)kept.Min(p => p.Y0) / page.H, (double)kept.Max(p => p.X1) / page.W, (double)kept.Max(p => p.Y1) / page.H);
        }

        // ---- Where the sheet ends ----

        /// <summary>As far from the edge as something that is not the page may reach.</summary>
        const double Deepest = 0.14;

        static PageBox Edges(Small page, PageBox? printed)
        {
            int w = page.W, h = page.H;
            var rgb = page.Image.Rgb;
            // side: 0 left, 1 top, 2 right, 3 bottom
            double Depth(int side)
            {
                bool across = side % 2 == 0;
                int length = across ? w : h, lines = across ? h : w, deepest = (int)(length * Deepest);
                (double R, double G, double B) At(int line, int depth)
                {
                    double r = 0, g = 0, b = 0;
                    for (var k = -1; k <= 1; k++)
                    {
                        int l = Math.Clamp(line + k, 0, lines - 1), d = side < 2 ? depth : length - 1 - depth;
                        var i = (across ? l * w + d : d * w + l) * 3;
                        r += rgb[i]; g += rgb[i + 1]; b += rgb[i + 2];
                    }
                    return (r / 3, g / 3, b / 3);
                }
                // The paper of each line, a little further in; where there is a picture or lettering, that of the lines near it
                var tries = Enumerable.Range(0, (lines * 48 / 50 + 5) / 6).Select(k => lines / 50 + k * 6).ToList();
                var own = tries.ConvertAll(line => Enumerable.Range(0, 24).Select(k => At(line, deepest + k * length / 200)).OrderBy(c => c.R + c.G + c.B).ElementAt(17));
                var near = Math.Max(1, tries.Count / 6);
                var usual = own.OrderBy(c => c.R + c.G + c.B).ElementAt(own.Count * 3 / 4);
                // It is a photograph when no paper is so dark, or has so much colour, or changes so much along the side; or when the rest of the page has paper, much lighter.
                // A sky that gets darker towards the edge is part of it, and so is the paper around it. What is not is dark and even, and ends all at once
                double most = Math.Max(usual.R, Math.Max(usual.G, usual.B)), least = Math.Min(usual.R, Math.Min(usual.G, usual.B)), sum = usual.R + usual.G + usual.B;
                var alike = own.Count(c => Math.Abs(c.R - usual.R) + Math.Abs(c.G - usual.G) + Math.Abs(c.B - usual.B) < sum * 0.15);
                var photograph = sum < 390 || most - least > most * 0.4 || usual.B > usual.R * 1.08 && most < 225 || alike < own.Count * 0.35 || sum < page.Paper * 3 * 0.75;
                int Strip(int line)
                {
                    var edge = At(line, 0);
                    double Far((double R, double G, double B) c) => Math.Abs(c.R - edge.R) + Math.Abs(c.G - edge.G) + Math.Abs(c.B - edge.B);
                    var d = 1;
                    while (d < deepest && Far(At(line, d)) < 45) d++;
                    var further = At(line, d + 3);
                    return d < deepest && Far(further) > 110 && edge.R + edge.G + edge.B < further.R + further.G + further.B ? d + 1 : 0;
                }
                var depths = new List<int>();
                int tried = 0, full = 0;
                for (var t = 0; t < tries.Count; t++)
                {
                    var line = tries[t];
                    int first = Math.Max(0, t - near), many = Math.Min(tries.Count, t + near + 1) - first;
                    var inside = own.GetRange(first, many).OrderBy(c => c.R + c.G + c.B).ElementAt(many * 3 / 4);
                    if (own[t].R + own[t].G + own[t].B > (inside.R + inside.G + inside.B) * 0.9) inside = own[t];
                    if (inside.R + inside.G + inside.B < 180) continue;
                    tried++;
                    if (photograph) { depths.Add(Strip(line)); continue; }
                    int? LastOf((double R, double G, double B) paper)
                    {
                        int last = 0, good = 0;
                        for (var d = 0; d < deepest && good < 9; d++)
                        {
                            var c = At(line, d);
                            double light = (c.R + c.G + c.B) / (paper.R + paper.G + paper.B), tinge = (c.B + 8) / (c.R + 8) / ((paper.B + 8) / (paper.R + 8));
                            if (light > 0.68 && light < 1.13 && tinge > 0.78 && tinge < 1.28) good++; else { last = d + 1; good = 0; }
                        }
                        return good < 9 ? null : last;
                    }
                    // Beside a wide picture that is close to the edge there is no paper further in: then, that of the rest of the side
                    if ((LastOf(inside) ?? (page.HasPaper ? LastOf(usual) : null)) is { } depthHere) depths.Add(depthHere); else full++;
                }
                // A picture that reaches the edge, not a strip along it
                if (tried == 0 || full > tried * 0.3 || depths.Count == 0) return 0;
                if (photograph && depths.Count(d => d > 0) < depths.Count * 0.8) return 0;
                depths.Sort();
                // The edge of a sheet is a straight line, that of the things in a picture is not; where lettering is close to it, it looks further in
                var straight = depths.FindAll(d => d <= depths[depths.Count / 2] + length * 0.03);
                if (straight.Count < depths.Count * 0.6 || straight[^1] - straight[straight.Count / 10] > length * 0.06) return 0;
                var depth = straight[Math.Min(straight.Count - 1, straight.Count * 93 / 100)];
                return depth <= 1 ? 0 : (depth + 2.0) / length;
            }
            double left = Depth(0), top = Depth(1), right = Depth(2), bottom = Depth(3);
            if (printed is { } box)
            {
                const double Air = 0.004;
                left = Math.Min(left, Math.Max(0, box.Left - Air)); top = Math.Min(top, Math.Max(0, box.Top - Air));
                right = Math.Min(right, Math.Max(0, 1 - box.Right - Air)); bottom = Math.Min(bottom, Math.Max(0, 1 - box.Bottom - Air));
            }
            return new PageBox(left, top, 1 - right, 1 - bottom);
        }
    }

    /// <summary>Takes a straight piece out of a page.</summary>
    public static class PageCut
    {
        /// <param name="angle">Degrees clockwise the page is turned about its middle; the box is of the page once turned. The corners that are left without dots take the nearest ones.</param>
        public static ScanImage Apply(ScanImage page, double angle, PixelBox box)
        {
            int w = page.Width, h = page.Height;
            int x0 = box.Left, y0 = box.Top, tw = box.Width, th = box.Height;
            if (angle == 0 && x0 == 0 && y0 == 0 && tw == w && th == h) return page;
            var from = page.Rgb;
            var rgb = new byte[tw * th * 3];
            double cos = Math.Cos(angle * Math.PI / 180), sin = Math.Sin(angle * Math.PI / 180), cx = (w - 1) / 2.0, cy = (h - 1) / 2.0;
            System.Threading.Tasks.Parallel.For(0, th, y =>
            {
                Span<double> across = stackalloc double[4], down = stackalloc double[4];
                for (var x = 0; x < tw; x++)
                {
                    var o = (y * tw + x) * 3;
                    double dx = x + x0 - cx, dy = y + y0 - cy;
                    double sx = angle == 0 ? x + x0 : cx + dx * cos + dy * sin, sy = angle == 0 ? y + y0 : cy - dx * sin + dy * cos;
                    int ix = (int)Math.Floor(sx), iy = (int)Math.Floor(sy);
                    double fx = sx - ix, fy = sy - iy;
                    if (fx == 0 && fy == 0)
                    {
                        var i = (Math.Clamp(iy, 0, h - 1) * w + Math.Clamp(ix, 0, w - 1)) * 3;
                        rgb[o] = from[i]; rgb[o + 1] = from[i + 1]; rgb[o + 2] = from[i + 2];
                        continue;
                    }
                    Weights(fx, across); Weights(fy, down);
                    double r = 0, g = 0, b = 0;
                    for (var k = 0; k < 4; k++)
                    {
                        var row = Math.Clamp(iy + k - 1, 0, h - 1) * w;
                        for (var j = 0; j < 4; j++)
                        {
                            var i = (row + Math.Clamp(ix + j - 1, 0, w - 1)) * 3;
                            var part = across[j] * down[k];
                            r += from[i] * part; g += from[i + 1] * part; b += from[i + 2] * part;
                        }
                    }
                    rgb[o] = (byte)Math.Clamp(r + 0.5, 0, 255); rgb[o + 1] = (byte)Math.Clamp(g + 0.5, 0, 255); rgb[o + 2] = (byte)Math.Clamp(b + 0.5, 0, 255);
                }
            });
            return new ScanImage { Rgb = rgb, Width = tw, Height = th, Dpi = page.Dpi };
        }

        /// <summary>Widens a page with paper like that it has at each edge, with its light and its shades, so that no line is seen where it ended.</summary>
        public static ScanImage Pad(ScanImage page, int left, int top, int right, int bottom)
        {
            if (left <= 0 && top <= 0 && right <= 0 && bottom <= 0) return page;
            int w = page.Width, h = page.Height, tw = w + left + right, th = h + top + bottom;
            var rgb = new byte[tw * th * 3];
            for (var y = 0; y < h; y++) Buffer.BlockCopy(page.Rgb, y * w * 3, rgb, ((y + top) * tw + left) * 3, w * 3);

            // The paper beside an edge, place by place: the lighter dots of a piece of it
            void Side(int count, int length, int depth, Func<int, int, int> at, Action<int, double[]> put)
            {
                if (count <= 0) return;
                var step = Math.Max(8, length / 60);
                var places = new double[(length + step - 1) / step + 1][];
                var dots = new List<(int Light, int At)>();
                for (var p = 0; p < places.Length; p++)
                {
                    dots.Clear();
                    for (var along = Math.Max(0, (p - 1) * step); along < Math.Min(length, (p + 1) * step); along += 2)
                        for (var d = Math.Min(2, depth - 1); d < Math.Min(depth, 2 + step); d += 2) { var i = at(along, d); dots.Add((rgb[i] + rgb[i + 1] + rgb[i + 2], i)); }
                    if (dots.Count == 0) { places[p] = places[p - 1]; continue; }
                    dots.Sort((a, b) => a.Light.CompareTo(b.Light));
                    int from = dots.Count / 2, to = Math.Max(from + 1, dots.Count * 9 / 10);
                    places[p] = Enumerable.Range(0, 3).Select(k => dots.Skip(from).Take(to - from).Average(d => (double)rgb[d.At + k])).ToArray();
                }
                for (var along = 0; along < length; along++)
                {
                    var p = along / step;
                    var part = (double)(along % step) / step;
                    put(along, Enumerable.Range(0, 3).Select(k => places[p][k] * (1 - part) + places[p + 1][k] * part + 0.5).ToArray());
                }
            }
            void Dot(int x, int y, double[] colour) { var o = (y * tw + x) * 3; rgb[o] = (byte)colour[0]; rgb[o + 1] = (byte)colour[1]; rgb[o + 2] = (byte)colour[2]; }
            Side(left, h, w, (y, d) => ((y + top) * tw + left + d) * 3, (y, c) => { for (var x = 0; x < left; x++) Dot(x, y + top, c); });
            Side(right, h, w, (y, d) => ((y + top) * tw + left + w - 1 - d) * 3, (y, c) => { for (var x = left + w; x < tw; x++) Dot(x, y + top, c); });
            Side(top, tw, h, (x, d) => ((top + d) * tw + x) * 3, (x, c) => { for (var y = 0; y < top; y++) Dot(x, y, c); });
            Side(bottom, tw, h, (x, d) => ((top + h - 1 - d) * tw + x) * 3, (x, c) => { for (var y = top + h; y < th; y++) Dot(x, y, c); });
            return new ScanImage { Rgb = rgb, Width = tw, Height = th, Dpi = page.Dpi };
        }

        /// <summary>Catmull-Rom: it keeps the edges of the letters, that a plain average would blur.</summary>
        static void Weights(double t, Span<double> into)
        {
            into[0] = ((-0.5 * t + 1) * t - 0.5) * t; into[1] = (1.5 * t - 2.5) * t * t + 1;
            into[2] = ((-1.5 * t + 2) * t + 0.5) * t; into[3] = (0.5 * t - 0.5) * t * t;
        }

        /// <summary>The words in the piece, where they are now. Those left outside go.</summary>
        /// <param name="scale">Dots of the page for each of those the words are measured in.</param>
        public static List<ScanWord> Words(IEnumerable<ScanWord> words, double scale, int width, int height, double angle, PixelBox box)
        {
            double cos = Math.Cos(angle * Math.PI / 180), sin = Math.Sin(angle * Math.PI / 180), cx = width / 2.0, cy = height / 2.0;
            double left = box.Left, top = box.Top, w = box.Width, h = box.Height;
            var result = new List<ScanWord>();
            foreach (var word in words)
            {
                double dx = (word.X + word.Width / 2) * scale - cx, dy = (word.Y + word.Height / 2) * scale - cy;
                double x = cx + dx * cos - dy * sin - left, y = cy + dx * sin + dy * cos - top;
                if (x < 0 || y < 0 || x > w || y > h) continue;
                // The box around a leaning word is larger than the word
                double wide = word.Width * scale, tall = word.Height * scale, tilt = Math.Abs(sin);
                double newTall = Math.Max(tall * 0.4, tall - wide * tilt), newWide = Math.Max(wide * 0.7, wide - newTall * tilt);
                result.Add(new ScanWord { Text = word.Text, X = x - newWide / 2, Y = y - newTall / 2, Width = newWide, Height = newTall });
            }
            return result;
        }
    }
}
