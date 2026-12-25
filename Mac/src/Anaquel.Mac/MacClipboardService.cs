using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Anaquel.Mac;

internal static class MacClipboardService
{
    private const string SystemPasteboardTool = "/usr/bin/pbpaste";
    private const int MaxClipboardBytes = 10 * 1024 * 1024;
    private const int MaxClipboardCharacters = 10 * 1024 * 1024;
    public const long MaximumClipboardImagePixels = 40_000_000;
    public const int MaximumClipboardPngBytes = 64 * 1024 * 1024;

    private sealed class BoundedMemoryStream : MemoryStream
    {
        private readonly int _maximumBytes;
        public BoundedMemoryStream(int maximumBytes) => _maximumBytes = maximumBytes;
        private void EnsureCapacityFor(int count)
        {
            if (count < 0 || Position > _maximumBytes - (long)count)
                throw new InvalidDataException("La imagen PNG supera el límite de 64 MB.");
        }
        public override void Write(byte[] buffer, int offset, int count) { EnsureCapacityFor(count); base.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { EnsureCapacityFor(buffer.Length); base.Write(buffer); }
        public override void WriteByte(byte value) { EnsureCapacityFor(1); base.WriteByte(value); }
    }

    private sealed class BoundedWriteStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _maximumBytes;
        private readonly bool _leaveOpen;
        public BoundedWriteStream(Stream inner, long maximumBytes, bool leaveOpen)
        { _inner = inner; _maximumBytes = maximumBytes; _leaveOpen = leaveOpen; }
        public override bool CanRead => false;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => _inner.CanWrite;
        public override long Length => _inner.Length;
        public override long Position
        {
            get => _inner.Position;
            set
            {
                if (value < 0 || value > _maximumBytes) throw new InvalidDataException("La imagen PNG supera el límite de 64 MB.");
                _inner.Position = value;
            }
        }
        private void EnsureCapacityFor(int count)
        {
            if (count < 0 || _inner.Position > _maximumBytes - (long)count)
                throw new InvalidDataException("La imagen PNG supera el límite de 64 MB.");
        }
        public override void Flush() => _inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin)
        {
            var position = _inner.Seek(offset, origin);
            if (position < 0 || position > _maximumBytes) throw new InvalidDataException("La imagen PNG supera el límite de 64 MB.");
            return position;
        }
        public override void SetLength(long value)
        {
            if (value < 0 || value > _maximumBytes) throw new InvalidDataException("La imagen PNG supera el límite de 64 MB.");
            _inner.SetLength(value);
        }
        public override void Write(byte[] buffer, int offset, int count) { EnsureCapacityFor(count); _inner.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { EnsureCapacityFor(buffer.Length); _inner.Write(buffer); }
        public override void WriteByte(byte value) { EnsureCapacityFor(1); _inner.WriteByte(value); }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        { EnsureCapacityFor(count); return _inner.WriteAsync(buffer, offset, count, cancellationToken); }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        { EnsureCapacityFor(buffer.Length); return _inner.WriteAsync(buffer, cancellationToken); }
        protected override void Dispose(bool disposing)
        {
            if (disposing && !_leaveOpen) _inner.Dispose();
            base.Dispose(disposing);
        }
    }

    internal static void ValidateImageDimensions(int width, int height)
    {
        var pixels = (long)width * height;
        if (width <= 0 || height <= 0 || pixels > MaximumClipboardImagePixels)
            throw new InvalidDataException("La imagen del portapapeles supera el límite de 40 megapíxeles.");
    }

    internal static string HashPng(Action<Stream> encodePng, int maximumBytes = MaximumClipboardPngBytes)
    {
        ArgumentNullException.ThrowIfNull(encodePng);
        if (maximumBytes < 1) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        using var encoded = new BoundedMemoryStream(maximumBytes);
        encodePng(encoded);
        return Convert.ToHexString(SHA256.HashData(encoded.GetBuffer().AsSpan(0, checked((int)encoded.Length))));
    }

    public static Task<string?> SaveTextAsync(string inboxDirectory, CancellationToken cancellationToken) =>
        SaveTextAsync(inboxDirectory, SystemPasteboardTool, cancellationToken);

    internal static Task<string> ReadTextAsync(CancellationToken cancellationToken) =>
        ReadTextAsync(SystemPasteboardTool, cancellationToken);

    internal static async Task<string> ReadTextAsync(string executable, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
            throw new FileNotFoundException("No se encuentra la herramienta del portapapeles de macOS.", executable);
        using var process = Process.Start(new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false, false), CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("No se pudo leer el portapapeles de macOS.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var text = new StringBuilder();
            var buffer = new char[8192];
            while (true)
            {
                var read = await process.StandardOutput.ReadAsync(buffer.AsMemory(), timeout.Token).ConfigureAwait(false);
                if (read == 0) break;
                if (text.Length + read > MaxClipboardCharacters)
                    throw new InvalidDataException("El texto del portapapeles supera el límite de 10 MB.");
                text.Append(buffer, 0, read);
            }
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidOperationException("No se pudo leer el portapapeles (código " + process.ExitCode + ").");
            var result = text.ToString();
            if (Encoding.UTF8.GetByteCount(result) > MaxClipboardBytes)
                throw new InvalidDataException("El texto del portapapeles supera el límite de 10 MB.");
            return result;
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            try
            {
                using var reapTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await process.WaitForExitAsync(reapTimeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (InvalidOperationException) { }
            throw;
        }
    }

    internal static async Task<string?> SaveTextContentAsync(string inboxDirectory, string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(inboxDirectory)) throw new ArgumentException("Falta la carpeta Inbox.", nameof(inboxDirectory));
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Length > MaxClipboardCharacters || Encoding.UTF8.GetByteCount(text) > MaxClipboardBytes)
            throw new InvalidDataException("El texto del portapapeles supera el límite de 10 MB.");
        inboxDirectory = InboxCaptureService.PrepareDirectory(inboxDirectory);
        Directory.CreateDirectory(inboxDirectory);
        var stem = "Selección " + DateTime.Now.ToString("yyyy-MM-dd HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        for (var suffix = 1; suffix < 10000; suffix++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var destination = Path.Combine(inboxDirectory, stem + (suffix == 1 ? "" : $" ({suffix})") + ".txt");
            var temporary = Path.Combine(inboxDirectory, ".selection-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await File.WriteAllTextAsync(temporary, text, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
                try { File.Move(temporary, destination); return destination; }
                catch (IOException) when (File.Exists(destination)) { }
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        throw new IOException("No se pudo asignar un nombre único a la selección.");
    }

    internal static Task<string?> SaveImageAsync(string inboxDirectory, Action<Stream> encodePng, CancellationToken cancellationToken)
        => SaveImageAsync(inboxDirectory, encodePng, cancellationToken, MaximumClipboardPngBytes);

    internal static Task<string?> SaveImageAsync(string inboxDirectory, Action<Stream> encodePng,
        CancellationToken cancellationToken, int maximumBytes)
    {
        ArgumentNullException.ThrowIfNull(encodePng);
        if (maximumBytes < 1) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        return Task.Run(() => SaveBitmap(inboxDirectory, encodePng, cancellationToken, maximumBytes), cancellationToken);
    }

    private static string? SaveBitmap(string inboxDirectory, Action<Stream> encodePng, CancellationToken cancellationToken, int maximumBytes)
    {
        cancellationToken.ThrowIfCancellationRequested();
        inboxDirectory = InboxCaptureService.PrepareDirectory(inboxDirectory);
        Directory.CreateDirectory(inboxDirectory);
        var staging = Path.Combine(inboxDirectory, ".clipboard-image-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            using (var output = File.Create(staging))
            using (var bounded = new BoundedWriteStream(output, maximumBytes, leaveOpen: true))
            { encodePng(bounded); bounded.Flush(); }
            var signature = new byte[8];
            using (var image = File.OpenRead(staging))
            {
                if (image.Read(signature, 0, signature.Length) != signature.Length ||
                    !signature.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                    throw new InvalidDataException("La imagen del portapapeles no se pudo codificar como PNG.");
            }

            var stem = "Portapapeles " + DateTime.Now.ToString("yyyy-MM-dd HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            for (var suffix = 1; suffix < 10000; suffix++)
            {
                var destination = Path.Combine(inboxDirectory, stem + (suffix == 1 ? "" : $" ({suffix})") + ".png");
                try { File.Move(staging, destination); return destination; }
                catch (IOException) when (File.Exists(destination)) { }
            }
            throw new IOException("No se pudo asignar un nombre único a la imagen del portapapeles.");
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }

    internal static async Task<string?> SaveTextAsync(
        string inboxDirectory, string executable, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(inboxDirectory)) throw new ArgumentException("Falta la carpeta Inbox.", nameof(inboxDirectory));
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
            throw new FileNotFoundException("No se encuentra la herramienta del portapapeles de macOS.", executable);

        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false, false),
            StandardErrorEncoding = new UTF8Encoding(false, false),
            CreateNoWindow = true,
        };
        using var process = new Process { StartInfo = start };
        if (!process.Start()) throw new InvalidOperationException("No se pudo leer el portapapeles de macOS.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            var text = new StringBuilder();
            var buffer = new char[8192];
            while (true)
            {
                var read = await process.StandardOutput.ReadAsync(buffer.AsMemory(), timeout.Token).ConfigureAwait(false);
                if (read == 0) break;
                if (text.Length + read > MaxClipboardCharacters)
                    throw new InvalidDataException("El texto del portapapeles supera el límite de 10 MB.");
                text.Append(buffer, 0, read);
            }

            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var error = await stderrTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidOperationException("No se pudo leer el portapapeles (código " + process.ExitCode + "). " + error.Trim());
            if (text.Length == 0) return null;
            if (Encoding.UTF8.GetByteCount(text.ToString()) > MaxClipboardBytes)
                throw new InvalidDataException("El texto del portapapeles supera el límite de 10 MB en UTF-8.");

            inboxDirectory = InboxCaptureService.PrepareDirectory(inboxDirectory);
            var stem = "Portapapeles " + DateTime.Now.ToString("yyyy-MM-dd HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            for (var suffix = 1; suffix < 10000; suffix++)
            {
                var destination = Path.Combine(inboxDirectory, stem + (suffix == 1 ? "" : $" ({suffix})") + ".txt");
                var temporary = Path.Combine(inboxDirectory, ".clipboard-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    await File.WriteAllTextAsync(temporary, text.ToString(), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
                    try
                    {
                        File.Move(temporary, destination);
                        return destination;
                    }
                    catch (IOException) when (File.Exists(destination)) { }
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            throw new IOException("No se pudo asignar un nombre único al texto del portapapeles.");
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            try
            {
                using var reapTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await process.WaitForExitAsync(reapTimeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (InvalidOperationException) { }
            try { await stderrTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            throw;
        }
    }
}
