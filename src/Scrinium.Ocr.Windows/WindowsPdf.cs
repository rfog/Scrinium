using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Core;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace Scrinium.Drawing
{
    /// <summary>
    /// The only way a page is drawn with Windows.Data.Pdf, always in another process (see <see cref="DrawingPool"/>). The app and the server share this file:
    /// each opens itself with the argument <see cref="DrawingProcess.Argument"/>, which ends up in <see cref="Serve"/>.
    /// Drawing in the program itself would also make it crash as it exits on some AMD drivers: Windows.Data.Pdf keeps its Direct3D device until the process is
    /// ending, and letting go of it then reads freed memory. The process that draws is always killed, so it never gets there.
    /// </summary>
    internal static class WindowsPdf
    {
        static readonly DrawingPool Pool = NewPool();

        static DrawingPool NewPool()
        {
            var pool = new DrawingPool(DrawingProcess.StartSelf);
            AppDomain.CurrentDomain.ProcessExit += (_, __) => pool.Dispose();
            return pool;
        }

        /// <summary>Null when there is no such page.</summary>
        public static Task<byte[]> DrawAsync(PageDrawing page, CancellationToken ct) => Pool.DrawAsync(page, ct);

        // ---- the process that draws ----

        /// <summary>Two, because checking a new text layer goes from one PDF to another page by page.</summary>
        const int MaxOpen = 2;

        /// <summary>A document is let go soon after its last page.</summary>
        static readonly TimeSpan KeepOpen = TimeSpan.FromSeconds(2);

        sealed class OpenDocument
        {
            public string Key;
            public Stream Stream;
            public PdfDocument Document;
        }

        static readonly List<OpenDocument> Documents = new List<OpenDocument>(); // the last used at the end
        static readonly SemaphoreSlim Using = new SemaphoreSlim(1, 1);
        static readonly Timer Closing = new Timer(_ => { if (Using.Wait(0)) try { CloseDownTo(0); } finally { Using.Release(); } }); // busy: it is set again after the page

        public static void Serve() => DrawingProcess.Serve(DrawHereAsync);

        static async Task<byte[]> DrawHereAsync(PageDrawing wanted)
        {
            await Using.WaitAsync().ConfigureAwait(false);
            try
            {
                var document = await OpenAsync(wanted).ConfigureAwait(false);
                if (wanted.Index < 0 || wanted.Index >= document.PageCount) return null;
                using (var page = document.GetPage((uint)wanted.Index))
                using (var stream = new InMemoryRandomAccessStream())
                {
                    var size = page.Size;
                    if (size.Width <= 0 || size.Height <= 0) return null;
                    var options = new PdfPageRenderOptions { BackgroundColor = new Windows.UI.Color { A = 255, R = 255, G = 255, B = 255 } };
                    if (wanted.Jpeg) options.BitmapEncoderId = Windows.Graphics.Imaging.BitmapEncoder.JpegEncoderId;
                    if (wanted.Width > 0) options.DestinationWidth = (uint)wanted.Width;
                    else if (wanted.Height > 0) options.DestinationHeight = (uint)wanted.Height;
                    else if (size.Width >= size.Height) options.DestinationWidth = (uint)wanted.MaxSide;
                    else options.DestinationHeight = (uint)wanted.MaxSide;

                    await page.RenderToStreamAsync(stream, options).AsTask().ConfigureAwait(false);
                    var bytes = new byte[(int)stream.Size];
                    using (var reader = new DataReader(stream.GetInputStreamAt(0)))
                    {
                        await reader.LoadAsync((uint)bytes.Length).AsTask().ConfigureAwait(false);
                        reader.ReadBytes(bytes);
                    }
                    return bytes;
                }
            }
            finally
            {
                foreach (var document in Documents) (document.Stream as BriefFile)?.Release();
                Using.Release();
                Closing.Change(KeepOpen, Timeout.InfiniteTimeSpan);
            }
        }

        static async Task<PdfDocument> OpenAsync(PageDrawing wanted)
        {
            var info = new FileInfo(wanted.Path);
            var key = wanted.Path + "|" + (info.Exists ? info.Length + "|" + info.LastWriteTimeUtc.Ticks : "") + "|" + wanted.InMemory + "|" + wanted.Password;
            var open = Documents.FirstOrDefault(d => d.Key == key);
            if (open != null) { Documents.Remove(open); Documents.Add(open); return open.Document; }

            CloseDownTo(MaxOpen - 1);
            // Read as it is needed and not whole: a PDF can be gigabytes
            Stream stream = wanted.InMemory ? new MemoryStream(File.ReadAllBytes(wanted.Path)) : new BriefFile(wanted.Path);
            try
            {
                var source = stream.AsRandomAccessStream();
                var document = string.IsNullOrEmpty(wanted.Password) ? await PdfDocument.LoadFromStreamAsync(source).AsTask().ConfigureAwait(false)
                    : await PdfDocument.LoadFromStreamAsync(source, wanted.Password).AsTask().ConfigureAwait(false);
                Documents.Add(new OpenDocument { Key = key, Stream = stream, Document = document });
                return document;
            }
            catch { stream.Dispose(); throw; }
        }

        /// <summary>
        /// A file that is only open while a page is being drawn. A document stays loaded between pages, and Windows does not let anyone put another file in the
        /// place of an open one, however it is shared.
        /// </summary>
        sealed class BriefFile : Stream
        {
            readonly string _path;
            readonly object _lock = new object();
            FileStream _file;
            bool _closed;

            public BriefFile(string path) { _path = path; Length = new FileInfo(path).Length; }

            public void Release() { lock (_lock) { _file?.Dispose(); _file = null; } }

            public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

            public override int Read(Span<byte> buffer)
            {
                lock (_lock)
                {
                    ObjectDisposedException.ThrowIf(_closed, this);
                    _file ??= new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    _file.Position = Position;
                    var read = _file.Read(buffer);
                    Position += read;
                    return read;
                }
            }

            public override long Seek(long offset, SeekOrigin origin) => Position = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? Position + offset : Length + offset;

            public override long Position { get; set; }
            public override long Length { get; }
            public override bool CanRead => true;
            public override bool CanSeek => true;
            public override bool CanWrite => false;
            public override void Flush() { }
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing) { _closed = true; Release(); base.Dispose(disposing); }
        }

        static void CloseDownTo(int count)
        {
            if (Documents.Count <= count) return;
            while (Documents.Count > count) { Documents[0].Stream.Dispose(); Documents.RemoveAt(0); }
            GC.Collect(); // a PdfDocument has nothing to close it with, and this process makes too little garbage to be collected by itself
        }
    }
}
