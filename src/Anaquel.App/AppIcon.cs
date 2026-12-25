using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Color = System.Drawing.Color;
using PixelFormat = System.Drawing.Imaging.PixelFormat;
using System.Windows.Media.Imaging;

namespace Anaquel
{
    /// <summary>The app icon, drawn at the size asked for (no .ico file to ship): a teal rounded square with a 2x2 grid of tiles.</summary>
    internal static class AppIcon
    {
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);

        static Bitmap Draw(int size)
        {
            var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                var radius = size * 0.22f;
                using (var path = new GraphicsPath())
                {
                    path.AddArc(0, 0, radius * 2, radius * 2, 180, 90);
                    path.AddArc(size - radius * 2 - 1, 0, radius * 2, radius * 2, 270, 90);
                    path.AddArc(size - radius * 2 - 1, size - radius * 2 - 1, radius * 2, radius * 2, 0, 90);
                    path.AddArc(0, size - radius * 2 - 1, radius * 2, radius * 2, 90, 90);
                    path.CloseFigure();
                    using (var fill = new SolidBrush(Color.FromArgb(31, 122, 140))) g.FillPath(fill, path);
                }

                var margin = size * 0.2f;
                var gap = size * 0.08f;
                var tile = (size - 2 * margin - gap) / 2;
                for (var row = 0; row < 2; row++)
                for (var col = 0; col < 2; col++)
                {
                    var highlighted = row == 1 && col == 1;
                    // The grid is dimmed so the book on top reads first
                    using (var brush = new SolidBrush(highlighted ? Color.FromArgb(150, 255, 205, 64) : Color.FromArgb(95, 255, 255, 255)))
                        g.FillRectangle(brush, margin + col * (tile + gap), margin + row * (tile + gap), tile, tile);
                }

                DrawBook(g, size);
            }
            return bitmap;
        }


        /// <summary>An open book centred over the grid: two white pages on an amber cover, with text lines when there is room.</summary>
        static void DrawBook(Graphics g, int size)
        {
            float cx = size * 0.5f, top = size * 0.30f, w = size * 0.74f, h = size * 0.46f;
            float left = cx - w / 2, right = cx + w / 2, bottom = top + h, dip = h * 0.10f;

            using (var cover = new SolidBrush(Color.FromArgb(255, 193, 7)))
                g.FillPolygon(cover, new[]
                {
                    new PointF(left - size * 0.03f, top + dip * 0.4f), new PointF(cx, top + dip * 1.6f), new PointF(right + size * 0.03f, top + dip * 0.4f),
                    new PointF(right + size * 0.03f, bottom + size * 0.04f), new PointF(cx, bottom + dip + size * 0.04f), new PointF(left - size * 0.03f, bottom + size * 0.04f),
                });

            using (var page = new SolidBrush(Color.White))
            {
                g.FillPolygon(page, new[] { new PointF(left, top), new PointF(cx - size * 0.01f, top + dip), new PointF(cx - size * 0.01f, bottom + dip), new PointF(left, bottom) });
                g.FillPolygon(page, new[] { new PointF(right, top), new PointF(cx + size * 0.01f, top + dip), new PointF(cx + size * 0.01f, bottom + dip), new PointF(right, bottom) });
            }

            if (size < 32) return;
            using (var pen = new System.Drawing.Pen(Color.FromArgb(150, 31, 122, 140), Math.Max(1f, size * 0.02f)))
            {
                for (var i = 0; i < 3; i++)
                {
                    var y = top + h * (0.28f + i * 0.22f);
                    g.DrawLine(pen, left + w * 0.07f, y, cx - w * 0.07f, y + dip * 0.6f);
                    g.DrawLine(pen, cx + w * 0.07f, y + dip * 0.6f, right - w * 0.07f, y);
                }
            }
        }

        static ImageSource _image;

        /// <summary>Shared 64 px image for window title bars (set from the window style).</summary>
        public static ImageSource Image => _image ?? (_image = CreateImageSource(64));

        /// <summary>Writes a multi-size .ico (PNG entries) so the exe and the Start menu can carry the same drawing.</summary>
        public static void ExportIco(string path) => WriteIco(path, Draw);

        static void WriteIco(string path, Func<int, Bitmap> draw)
        {
            var sizes = new[] { 16, 24, 32, 48, 64, 128, 256 };
            var images = new System.Collections.Generic.List<byte[]>();
            foreach (var size in sizes)
                using (var bitmap = draw(size))
                using (var stream = new System.IO.MemoryStream())
                {
                    bitmap.Save(stream, ImageFormat.Png);
                    images.Add(stream.ToArray());
                }

            using (var file = new System.IO.BinaryWriter(System.IO.File.Create(path)))
            {
                file.Write((short)0); file.Write((short)1); file.Write((short)sizes.Length);
                var offset = 6 + 16 * sizes.Length;
                for (var i = 0; i < sizes.Length; i++)
                {
                    file.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); file.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    file.Write((byte)0); file.Write((byte)0); file.Write((short)1); file.Write((short)32);
                    file.Write(images[i].Length); file.Write(offset);
                    offset += images[i].Length;
                }
                foreach (var image in images) file.Write(image);
            }
        }

        /// <summary>
        /// The icons of the web interface installed as an app (Anaquel.Exe --export-web-icons FOLDER; they live in Scrinium.Remote\wwwroot): 192 and 512 px as
        /// drawn, a «maskable» 512 whose teal background fills the square and whose drawing stays in the middle 80 % (Android crops it to a circle or
        /// a drop), and a 180 px one for the iPhone's home screen, also filled (iOS turns transparent corners black and rounds them itself).
        /// </summary>
        public static void ExportWebIcons(string folder)
        {
            System.IO.Directory.CreateDirectory(folder);
            void Save(Bitmap bitmap, string name) { using (bitmap) bitmap.Save(System.IO.Path.Combine(folder, name), ImageFormat.Png); }
            Save(Draw(192), "icon-192.png");
            Save(Draw(512), "icon-512.png");
            Save(Filled(512, 0.80f), "icon-maskable-512.png");
            Save(Filled(180, 0.92f), "apple-touch-icon.png");
            // The reader installs as an app of its own: on a desktop, two identical icons could not be told apart
            Save(DrawReader(192), "lector-icon-192.png");
            Save(DrawReader(512), "lector-icon-512.png");
            Save(Filled(512, 0.80f, DrawReader), "lector-icon-maskable-512.png");
            Save(Filled(180, 0.92f, DrawReader), "lector-touch-icon.png");
            WriteIco(System.IO.Path.Combine(folder, "lector.ico"), DrawReader);
            // And so do the podcasts (in iOS; Chrome for Android installs one app per server)
            Save(DrawPodcasts(192), "podcasts-icon-192.png");
            Save(DrawPodcasts(512), "podcasts-icon-512.png");
            Save(Filled(512, 0.80f, DrawPodcasts), "podcasts-icon-maskable-512.png");
            Save(Filled(180, 0.92f, DrawPodcasts), "podcasts-touch-icon.png");
        }

        /// <summary>The drawing at <paramref name="scale"/> of the size, centred on a square filled with its own teal.</summary>
        static Bitmap Filled(int size, float scale, Func<int, Bitmap> draw = null)
        {
            var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            var inner = (int)Math.Round(size * scale);
            using (var g = Graphics.FromImage(bitmap))
            using (var drawing = (draw ?? Draw)(inner))
            {
                g.Clear(Color.FromArgb(31, 122, 140));
                g.DrawImage(drawing, (size - inner) / 2, (size - inner) / 2, inner, inner);
            }
            return bitmap;
        }

        /// <summary>The app's icon with the feed sign on a corner: the server's reader, installed as a web app or opened in its window.</summary>
        static Bitmap DrawReader(int size) => DrawBadged(size, Color.FromArgb(242, 101, 34), (g, x, y, side) =>
        {
            // The usual sign: a dot in the lower left corner and two quarter circles around it
            var left = x + side * 0.22f;
            var bottom = y + side * 0.78f;
            var dot = side * 0.17f;
            using (var white = new SolidBrush(Color.White)) g.FillEllipse(white, left - dot / 2, bottom - dot / 2, dot, dot);
            using (var arc = new System.Drawing.Pen(Color.White, side * 0.11f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                foreach (var r in new[] { side * 0.30f, side * 0.53f })
                    g.DrawArc(arc, left - r, bottom - r, r * 2, r * 2, 270, 90);
            }
        });

        /// <summary>The app's icon with a microphone on a purple corner (the colour of Podcasts in the reader): the server's podcasts, installed as a web app.</summary>
        static Bitmap DrawPodcasts(int size) => DrawBadged(size, Color.FromArgb(91, 79, 179), (g, x, y, side) =>
        {
            var cx = x + side / 2;
            var stroke = side * 0.09f;
            // The head, a capsule; the cradle around its lower half; the stem and the foot
            var headWidth = side * 0.28f;
            var headTop = y + side * 0.16f;
            var headHeight = side * 0.42f;
            using (var white = new SolidBrush(Color.White))
            using (var capsule = new GraphicsPath())
            {
                capsule.AddArc(cx - headWidth / 2, headTop, headWidth, headWidth, 180, 180);
                capsule.AddArc(cx - headWidth / 2, headTop + headHeight - headWidth, headWidth, headWidth, 0, 180);
                capsule.CloseFigure();
                g.FillPath(white, capsule);
            }
            using (var pen = new System.Drawing.Pen(Color.White, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                var cradle = side * 0.46f;
                var cradleTop = headTop + headHeight - cradle * 0.72f;
                g.DrawArc(pen, cx - cradle / 2, cradleTop, cradle, cradle, 0, 180);
                var stemTop = cradleTop + cradle;
                var stemBottom = y + side * 0.86f;
                g.DrawLine(pen, cx, stemTop, cx, stemBottom);
                g.DrawLine(pen, cx - side * 0.15f, stemBottom, cx + side * 0.15f, stemBottom);
            }
        });

        /// <summary>The app's icon with a rounded badge of <paramref name="color"/> on its lower right corner, and <paramref name="sign"/> drawn in it (graphics, left,
        /// top, side of the badge).</summary>
        static Bitmap DrawBadged(int size, Color color, Action<Graphics, float, float, float> sign)
        {
            var bitmap = Draw(size);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var side = size * 0.50f;
                var x = size - side - size * 0.01f;
                var y = size - side - size * 0.01f;
                var radius = side * 0.22f;
                using (var path = new GraphicsPath())
                {
                    path.AddArc(x, y, radius * 2, radius * 2, 180, 90);
                    path.AddArc(x + side - radius * 2, y, radius * 2, radius * 2, 270, 90);
                    path.AddArc(x + side - radius * 2, y + side - radius * 2, radius * 2, radius * 2, 0, 90);
                    path.AddArc(x, y + side - radius * 2, radius * 2, radius * 2, 90, 90);
                    path.CloseFigure();
                    using (var fill = new SolidBrush(color)) g.FillPath(fill, path);
                    // A white rim keeps the badge apart from the teal and the book under it, even at 16 px
                    using (var rim = new System.Drawing.Pen(Color.White, Math.Max(1f, size * 0.025f))) g.DrawPath(rim, path);
                }
                sign(g, x, y, side);
            }
            return bitmap;
        }

        public static ImageSource CreateReaderImageSource(int size = 64)
        {
            using (var bitmap = DrawReader(size))
            {
                var handle = bitmap.GetHbitmap(Color.Transparent);
                try
                {
                    var source = Imaging.CreateBitmapSourceFromHBitmap(handle, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    source.Freeze();
                    return source;
                }
                finally { DeleteObject(handle); }
            }
        }

        public static Icon CreateIcon(int size)
        {
            using (var bitmap = Draw(size))
            {
                var handle = bitmap.GetHicon();
                try { return (Icon)Icon.FromHandle(handle).Clone(); }
                finally { DestroyIcon(handle); }
            }
        }

        public static ImageSource CreateImageSource(int size = 64)
        {
            using (var bitmap = Draw(size))
            {
                var handle = bitmap.GetHbitmap(Color.Transparent);
                try
                {
                    var source = Imaging.CreateBitmapSourceFromHBitmap(handle, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    source.Freeze();
                    return source;
                }
                finally { DeleteObject(handle); }
            }
        }
    }
}
