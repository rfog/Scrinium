using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scrinium.Core;

namespace Anaquel
{
    /// <summary>
    /// Thumbnails in the icon view, and tiny in place of the icon in the list. Only the tiles or rows on screen (and one screen above and below) ask for theirs, one at a time: the stored one if there is
    /// one, otherwise it is made now and kept. The icon tiles are not virtualized, so the pictures far from the view are let go, or a folder of thousands of
    /// PDF would hold them all in memory.
    /// </summary>
    internal sealed partial class FileListView
    {
        const int KeepLoaded = 400;

        readonly DispatcherTimer _thumbnailTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        CancellationTokenSource _thumbnails;
        bool _thumbnailTimerHooked;

        /// <summary>Gives the thumbnail of a file (path, make it if missing): set by the window; without it the icons stay.</summary>
        public Func<string, bool, CancellationToken, Task<byte[]>> ThumbnailSource { get; set; }

        /// <summary>Asks again for the pictures of these files (changed from the app): the stored one no longer matches, so it is made again.</summary>
        public void RefreshThumbnails(IEnumerable<string> paths)
        {
            var set = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            var any = false;
            foreach (var entry in _items.Where(e => set.Contains(e.FullPath)))
            {
                entry.ThumbnailAsked = false;
                any = true;
            }
            if (any) ScheduleThumbnails();
        }

        /// <summary>The list was filled, scrolled, resized or changed mode: ask again, a moment later, for what is now in view.</summary>
        void ScheduleThumbnails()
        {
            if (!_thumbnailTimerHooked)
            {
                _thumbnailTimerHooked = true;
                _thumbnailTimer.Tick += (_, __) => { _thumbnailTimer.Stop(); var ignored = LoadThumbnailsAsync(); };
            }
            if (ThumbnailSource == null) { _thumbnails?.Cancel(); return; }
            _thumbnailTimer.Stop();
            _thumbnailTimer.Start();
        }

        async Task LoadThumbnailsAsync()
        {
            _thumbnails?.Cancel();
            if (ThumbnailSource == null) return;
            var source = new CancellationTokenSource();
            _thumbnails = source;
            var ct = source.Token;

            var scroll = FindDescendant<ScrollViewer>(List);
            if (scroll == null || scroll.ActualHeight <= 0) return;
            var near = new List<FileEntry>();
            var far = new List<FileEntry>();
            var band = new Rect(0, -scroll.ActualHeight, Math.Max(1, scroll.ActualWidth), scroll.ActualHeight * 3);
            foreach (var entry in _items)
            {
                if (entry.IsFolder || !ThumbnailFormat.Handles(entry.FullPath)) continue;
                var container = List.ItemContainerGenerator.ContainerFromItem(entry) as FrameworkElement;
                if (container == null || !container.IsVisible) continue;
                Rect bounds;
                try { bounds = container.TransformToAncestor(scroll).TransformBounds(new Rect(container.RenderSize)); }
                catch (InvalidOperationException) { continue; }
                if (bounds.IntersectsWith(band)) near.Add(entry); else if (entry.HasThumbnail) far.Add(entry);
            }

            if (far.Count + near.Count(e => e.HasThumbnail) > KeepLoaded)
                foreach (var entry in far) { entry.Thumbnail = null; entry.ThumbnailAsked = false; }

            var height = (int)Math.Round(96 * VisualTreeHelper.GetDpi(this).DpiScaleY);
            foreach (var entry in near)
            {
                if (ct.IsCancellationRequested) return;
                if (entry.ThumbnailAsked) continue;
                entry.ThumbnailAsked = true;
                byte[] bytes;
                // The one being drawn is finished even if the view moved on: it is kept, and the next round would only start it again
                try { bytes = await ThumbnailSource(entry.FullPath, true, CancellationToken.None); }
                catch (Exception ex) { App.Log("Miniatura " + entry.FullPath, ex); continue; }
                if (bytes == null || bytes.Length == 0) continue;
                var image = await Task.Run(() => Decode(bytes, height));
                if (image != null) entry.Thumbnail = image;
            }
        }

        /// <summary>
        /// Decoded at the height of the tile on this screen, not at the stored size (a quarter of the memory); the list shows the same picture smaller,
        /// so switching views does not load it again.
        /// </summary>
        static ImageSource Decode(byte[] bytes, int height)
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = new MemoryStream(bytes);
                image.DecodePixelHeight = Math.Max(32, height);
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception ex) when (ex is NotSupportedException || ex is FileFormatException || ex is ArgumentException || ex is InvalidOperationException)
            {
                return null;
            }
        }
    }
}
