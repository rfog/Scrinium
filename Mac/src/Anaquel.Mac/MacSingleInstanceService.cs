using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Anaquel.Mac;

/// <summary>Holds one process per local data profile and forwards later launches to its window.</summary>
internal sealed class MacSingleInstanceService : IDisposable
{
    private readonly FileStream _lockFile;
    private readonly Socket? _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly string? _socketPath;
    private readonly string _activationPath;
    private readonly string _watcherReadyPath;
    private bool _fileActivationAvailable;
    private Action? _activated;
    private bool _activationPending;
    private Action? _quitRequested;
    private bool _quitPending;
    private bool _disposed;

    public event Action Activated
    {
        add
        {
            bool post;
            lock (this)
            {
                _activated += value;
                post = _activationPending;
                _activationPending = false;
            }
            if (post) value?.Invoke();
        }
        remove { lock (this) _activated -= value; }
    }

    public event Action QuitRequested
    {
        add
        {
            bool post;
            lock (this)
            {
                _quitRequested += value;
                post = _quitPending;
                _quitPending = false;
            }
            if (post) value?.Invoke();
        }
        remove { lock (this) _quitRequested -= value; }
    }

    private MacSingleInstanceService(FileStream lockFile, Socket? listener, string? socketPath, string activationPath)
    {
        _lockFile = lockFile;
        _listener = listener;
        _socketPath = socketPath;
        _activationPath = activationPath;
        _watcherReadyPath = activationPath + ".ready";
        if (listener is not null) _ = AcceptLoopAsync();
        try
        {
            File.WriteAllText(_watcherReadyPath, "ready");
            _fileActivationAvailable = true;
            _ = PollActivationFileAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { try { if (File.Exists(_watcherReadyPath)) File.Delete(_watcherReadyPath); } catch (IOException) { } }
    }

    public bool ActivationAvailable => _listener is not null || _fileActivationAvailable;
    public string ActivationChannel => _listener is not null ? "unix-socket" : _fileActivationAvailable ? "profile-marker" : "unavailable";

    public static MacSingleInstanceService? TryStart(string dataDirectory)
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("El bloqueo entre instancias requiere un socket Unix.");
        Directory.CreateDirectory(dataDirectory);
        var lockPath = Path.Combine(dataDirectory, ".anaquel-instance.lock");
        FileStream lockFile;
        try { lockFile = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }

        Socket? listener = null;
        string? socketPath = null;
        var activationPath = Path.Combine(dataDirectory, ".anaquel-instance-activate");
        TryDelete(activationPath);
        TryDelete(activationPath + ".ready");
        try
        {
            var identity = Environment.UserName + "\n" + Path.GetFullPath(dataDirectory);
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..24].ToLowerInvariant();
            socketPath = Path.Combine(Path.GetTempPath(), "anaquel-" + hash + ".sock");
            if (File.Exists(socketPath)) File.Delete(socketPath); // the profile lock proves the prior owner is gone
            listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(socketPath));
            if (OperatingSystem.IsMacOS()) File.SetUnixFileMode(socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            else if (OperatingSystem.IsLinux()) File.SetUnixFileMode(socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            listener.Listen(backlog: 4);
            return new MacSingleInstanceService(lockFile, listener, socketPath, activationPath);
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AccessDenied or SocketError.AddressFamilyNotSupported or SocketError.OperationNotSupported or SocketError.ProtocolNotSupported)
        {
            listener?.Dispose();
            if (socketPath is not null && File.Exists(socketPath))
            {
                try { File.Delete(socketPath); } catch (IOException) { }
            }
            // Keep the profile lock and use a marker file watcher when a sandbox forbids Unix sockets.
            return new MacSingleInstanceService(lockFile, listener: null, socketPath: null, activationPath);
        }
        catch
        {
            listener?.Dispose();
            lockFile.Dispose();
            if (socketPath is not null && File.Exists(socketPath))
            {
                try { File.Delete(socketPath); } catch (IOException) { }
            }
            throw;
        }
    }

    public static async Task<bool> SignalExistingAsync(string dataDirectory, CancellationToken cancellationToken = default, bool quit = false)
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("La activación entre instancias requiere un socket Unix.");
        var identity = Environment.UserName + "\n" + Path.GetFullPath(dataDirectory);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..24].ToLowerInvariant();
        var socketPath = Path.Combine(Path.GetTempPath(), "anaquel-" + hash + ".sock");
        if (!File.Exists(socketPath)) return await SignalUsingFile(dataDirectory, cancellationToken, quit).ConfigureAwait(false);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await client.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken).ConfigureAwait(false);
                await client.SendAsync(new[] { quit ? (byte)2 : (byte)1 }, SocketFlags.None, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (SocketException)
            {
                if (attempt == 19) return await SignalUsingFile(dataDirectory, cancellationToken, quit).ConfigureAwait(false);
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                if (attempt == 19) return await SignalUsingFile(dataDirectory, cancellationToken, quit).ConfigureAwait(false);
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
        }
        return false;
    }

    private static async Task<bool> SignalUsingFile(string dataDirectory, CancellationToken cancellationToken, bool quit)
    {
        var activationPath = Path.Combine(dataDirectory, ".anaquel-instance-activate");
        var readyPath = activationPath + ".ready";
        for (var attempt = 0; attempt < 10 && !File.Exists(readyPath); attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }
        if (!File.Exists(readyPath)) return false;
        cancellationToken.ThrowIfCancellationRequested();
        var temporaryPath = activationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, quit ? "quit" : DateTimeOffset.UtcNow.ToString("O"));
            File.Move(temporaryPath, activationPath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporaryPath);
            return false;
        }
    }

    private async Task PollActivationFileAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            ConsumeActivationFile();
            try { await Task.Delay(100, _stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
        }
    }

    private void ConsumeActivationFile()
    {
        if (!File.Exists(_activationPath)) return;
        string command;
        try
        {
            command = File.ReadAllText(_activationPath);
            if (File.Exists(_activationPath)) File.Delete(_activationPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        if (string.Equals(command, "quit", StringComparison.Ordinal)) NotifyQuitRequested();
        else NotifyActivated();
    }

    private void NotifyQuitRequested()
    {
        Action? callback;
        lock (this)
        {
            callback = _quitRequested;
            if (callback is null) _quitPending = true;
        }
        callback?.Invoke();
    }

    private void NotifyActivated()
    {
        Action? callback;
        lock (this)
        {
            callback = _activated;
            if (callback is null) _activationPending = true;
        }
        callback?.Invoke();
    }

    private async Task AcceptLoopAsync()
    {
        var listener = _listener;
        if (listener is null) return;
        var buffer = new byte[1];
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var client = await listener.AcceptAsync(_stop.Token).ConfigureAwait(false);
                var read = await client.ReceiveAsync(buffer, SocketFlags.None, _stop.Token).ConfigureAwait(false);
                if (read == 0) continue;
                if (buffer[0] == 1) NotifyActivated();
                else if (buffer[0] == 2) NotifyQuitRequested();
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) when (_disposed) { break; }
            catch (SocketException) when (_disposed || _stop.IsCancellationRequested) { break; }
            catch (SocketException) { }
            catch (IOException) when (_disposed || _stop.IsCancellationRequested) { break; }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        _listener?.Dispose();
        if (_socketPath is not null) TryDelete(_socketPath);
        TryDelete(_activationPath);
        TryDelete(_watcherReadyPath);
        _lockFile.Dispose();
        _stop.Dispose();
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
