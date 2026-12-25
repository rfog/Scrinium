using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Scrinium.Remote;

/// <summary>
/// The open sessions of the web, kept on disk so that restarting the service (every change of settings from the app, an update, a reboot) does not ask
/// every phone and tablet for the password again. Only a hash of each token is kept, never the token, so the file is no key to get in; and it is tied to
/// the password: a new password ends every session. Each session lasts <see cref="Lifetime"/> from its last use. Not thread-safe: the caller locks.
/// </summary>
internal sealed class WebSessions
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);
    /// <summary>A session in use is written again at most this often (moving its end), not on every request.</summary>
    static readonly TimeSpan WriteEvery = TimeSpan.FromHours(6);
    const int MaxSessions = 500;

    readonly Dictionary<string, DateTime> _ends = new(StringComparer.Ordinal);
    string _password = "";

    /// <summary>The file; null = memory only (as before, and in the tests that do not set it).</summary>
    public string File { get; set; }

    public Action<string> Log { get; set; }

    sealed class Saved
    {
        public string Password { get; set; } = "";
        public Dictionary<string, long> Sessions { get; set; } = new();
    }

    /// <summary>Reads the file, dropping what has ended or belongs to another password.</summary>
    public void Load(string passwordHash)
    {
        _ends.Clear();
        _password = Fingerprint(passwordHash);
        if (File == null || !System.IO.File.Exists(File)) return;
        try
        {
            var saved = JsonSerializer.Deserialize<Saved>(System.IO.File.ReadAllText(File));
            if (saved == null || saved.Password != _password) { Save(); return; }
            var now = DateTime.UtcNow;
            foreach (var pair in saved.Sessions)
            {
                var end = new DateTime(pair.Value, DateTimeKind.Utc);
                if (end > now) _ends[pair.Key] = end;
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is ArgumentException)
        {
            Log?.Invoke("Web: no se pudieron leer las sesiones guardadas (" + ex.Message + "); hay que volver a entrar.");
        }
    }

    public void Add(string token, string passwordHash)
    {
        CheckPassword(passwordHash);
        var now = DateTime.UtcNow;
        if (_ends.Count >= MaxSessions)
        {
            foreach (var ended in _ends.Where(e => e.Value <= now).Select(e => e.Key).ToList()) _ends.Remove(ended);
            foreach (var oldest in _ends.OrderBy(e => e.Value).Take(_ends.Count - MaxSessions + 1).Select(e => e.Key).ToList()) _ends.Remove(oldest);
        }
        _ends[Key(token)] = now + Lifetime;
        Save();
    }

    /// <summary>True if the session is open; then its end moves to <see cref="Lifetime"/> from now.</summary>
    public bool Touch(string token, string passwordHash)
    {
        if (string.IsNullOrEmpty(token)) return false;
        CheckPassword(passwordHash);
        var key = Key(token);
        var now = DateTime.UtcNow;
        if (!_ends.TryGetValue(key, out var end)) return false;
        if (end <= now) { _ends.Remove(key); Save(); return false; }
        _ends[key] = now + Lifetime;
        if (now + Lifetime - end > WriteEvery) Save();
        return true;
    }

    public void Remove(string token)
    {
        if (!string.IsNullOrEmpty(token) && _ends.Remove(Key(token))) Save();
    }

    /// <summary>The password changed while running (settings from the app): every session ends.</summary>
    void CheckPassword(string passwordHash)
    {
        var fingerprint = Fingerprint(passwordHash);
        if (fingerprint == _password) return;
        _password = fingerprint;
        if (_ends.Count > 0) { _ends.Clear(); Log?.Invoke("Web: la contraseña ha cambiado; se cierran las sesiones abiertas."); }
        Save();
    }

    void Save()
    {
        if (File == null) return;
        var temp = File + ".tmp";
        try
        {
            var saved = new Saved { Password = _password, Sessions = _ends.ToDictionary(e => e.Key, e => e.Value.Ticks) };
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(File)));
            System.IO.File.WriteAllText(temp, JsonSerializer.Serialize(saved));
            System.IO.File.Move(temp, File, true);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            Log?.Invoke("Web: no se pudieron guardar las sesiones (" + ex.Message + ").");
            try { System.IO.File.Delete(temp); } catch (Exception) { }
        }
    }

    static string Key(string token) => Sha256(token);

    static string Fingerprint(string passwordHash) => string.IsNullOrEmpty(passwordHash) ? "" : Sha256(passwordHash);

    static string Sha256(string text)
    {
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
    }
}
