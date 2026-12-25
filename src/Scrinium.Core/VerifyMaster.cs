using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Core.Config;
using Scrinium.Core.Platform;
using Scrinium.Search.Indexing;

namespace Scrinium.Core
{
    /// <summary>What the computer that rules («Windows») knows of a difference another one has found.</summary>
    internal enum MasterAnswer
    {
        /// <summary>It was not asked, or it does not have that base.</summary>
        Unknown,
        /// <summary>It is what Windows has accepted: the other computer can take it as accepted too.</summary>
        Accepted,
        /// <summary>Windows has the same file (or lacks it too), and nobody has accepted the change there.</summary>
        Same,
        /// <summary>Windows has something else.</summary>
        Different,
    }

    /// <summary>
    /// The side of the computer that rules: its saved state (the desktop app's, see <see cref="IntegrityStore"/>) is the one the others follow. The server of that
    /// computer answers with this. Only sizes and dates are compared, as in <see cref="FileVerifier"/>.
    /// </summary>
    internal static class VerifyMaster
    {
        static readonly long Tolerance = TimeSpan.FromSeconds(2).Ticks; // sync clients and some disks round the date

        static string KeyOf(string relative) => relative.Replace('\\', '/').Normalize(NormalizationForm.FormC);

        static bool Matches(FileState state, ObservedChange change) =>
            state.Size == change.Size && (state.Ticks == 0 || Math.Abs(state.Ticks - change.Ticks) <= Tolerance);

        /// <summary>A name that could lead out of the base, or that is not a name here, is never looked at.</summary>
        static bool IsSafe(string relative)
        {
            if (string.IsNullOrEmpty(relative) || relative.Contains('\0') || Path.IsPathRooted(relative) || relative[0] == '/' || relative[0] == '\\') return false;
            if (OperatingSystem.IsWindows() && relative.Contains(':')) return false;
            return relative.Split('/', '\\').All(part => part.Length > 0 && part != "." && part != "..");
        }

        /// <summary>The file as it is on this disk, or null when it is not there. The accents may be stored together or apart.</summary>
        static FileState? OnDisk(string root, string relative)
        {
            foreach (var name in new[] { relative, relative.Normalize(NormalizationForm.FormC), relative.Normalize(NormalizationForm.FormD) }.Distinct(StringComparer.Ordinal))
            {
                var file = new FileInfo(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
                if (file.Exists) return new FileState(file.Length, file.LastWriteTimeUtc.Ticks);
            }
            return null;
        }

        static Dictionary<string, string> Keys(Dictionary<string, FileState> state)
        {
            var keys = new Dictionary<string, string>(IndexSchema.PathComparer);
            foreach (var name in state.Keys) keys[KeyOf(name)] = name;
            return keys;
        }

        static MasterAnswer Answer(string root, Dictionary<string, FileState> state, Dictionary<string, string> keys, ObservedChange change, out FileState? disk)
        {
            disk = null;
            if (!IsSafe(change.Relative)) return MasterAnswer.Unknown;
            try { disk = OnDisk(root, change.Relative); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException) { return MasterAnswer.Unknown; }
            var known = state != null && keys.TryGetValue(KeyOf(change.Relative), out var name) ? state[name] : (FileState?)null;
            if (change.Deleted)
                // Not being in the state is not enough: the file may be there, new and still not accepted
                return disk != null ? MasterAnswer.Different : state != null && known == null ? MasterAnswer.Accepted : MasterAnswer.Same;
            if (known is { } accepted && Matches(accepted, change)) return MasterAnswer.Accepted;
            return disk is { } here && Matches(here, change) ? MasterAnswer.Same : MasterAnswer.Different;
        }

        /// <param name="folder">Where the desktop app keeps the saved states.</param>
        /// <returns>One answer per change, in the same order.</returns>
        public static List<MasterAnswer> Check(string root, string folder, IReadOnlyList<ObservedChange> changes)
        {
            Dictionary<string, FileState> state;
            using (IntegrityStore.Lock(folder)) state = IntegrityStore.LoadFile(IntegrityStore.FileFor(root, folder));
            var keys = Keys(state ?? new Dictionary<string, FileState>());
            return changes.Select(c => Answer(root, state, keys, c, out _)).ToList();
        }

        /// <summary>Accepts here what was accepted on another computer, only where this one has the same. A base never verified here stays so.</summary>
        public static List<MasterAnswer> Accept(string root, string folder, IReadOnlyList<ObservedChange> changes)
        {
            using (IntegrityStore.Lock(folder))
            {
                var path = IntegrityStore.FileFor(root, folder);
                var state = IntegrityStore.LoadFile(path);
                var keys = Keys(state ?? new Dictionary<string, FileState>());
                var answers = new List<MasterAnswer>();
                var dirty = false;
                foreach (var change in changes)
                {
                    var answer = Answer(root, state, keys, change, out var disk);
                    if (answer == MasterAnswer.Same && state != null)
                    {
                        var key = KeyOf(change.Relative);
                        if (keys.TryGetValue(key, out var name)) state.Remove(name);
                        if (change.Deleted) keys.Remove(key);
                        else
                        {
                            name ??= change.Relative.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar).Normalize(NormalizationForm.FormC);
                            state[name] = disk.Value;
                            keys[key] = name;
                        }
                        dirty = true;
                        answer = MasterAnswer.Accepted;
                    }
                    answers.Add(answer);
                }
                if (dirty) IntegrityStore.SaveFile(path, state);
                return answers;
            }
        }
    }

    /// <summary>What travels between the computers, under /api/v1/verify.</summary>
    internal sealed class VerifyMessage
    {
        /// <summary>The folder verified, as {Alias}/rest.</summary>
        public string Base { get; set; }
        public List<Item> Changes { get; set; } = new List<Item>();

        public sealed class Item
        {
            public string Path { get; set; }
            public bool Deleted { get; set; }
            public long Size { get; set; }
            public long Ticks { get; set; }
        }

        public static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        public const string CheckPath = "/api/v1/verify/check";
        public const string AcceptPath = "/api/v1/verify/accept";
        public const int MaxItems = 2000;
    }

    /// <summary>
    /// The side of the other computers: asks the server of the one that rules, only when there is something to ask. It never throws for what can go wrong with a
    /// server (off, another version, a wrong password): verifying goes on as without it and <see cref="Problem"/> says why, in words to show.
    /// </summary>
    internal sealed class VerifyServer : ServerClient
    {
        /// <summary>The name its password has in the secret store: the one of the server's web page.</summary>
        public const string PasswordSecret = "verify-server-password";

        public const string SameNote = "igual en Windows";
        public const string DifferentNote = "No coincide con Windows (puede estar sincronizándose)";

        /// <summary>The detail of a change with how it compares with Windows. The warning goes first: the column may be too narrow for both.</summary>
        public static string Describe(MasterAnswer answer, string detail) => answer == MasterAnswer.Same ? detail + " · " + SameNote : answer == MasterAnswer.Different ? DifferentNote + " · " + detail : detail;

        /// <summary>Why the server could not be asked; null = all well so far. After a problem it is not asked again.</summary>
        public string Problem { get; private set; }

        public VerifyServer(string address, string password) : base(address, password) { }

        /// <summary>The server for this computer's settings, or null when there is none to ask.</summary>
        public static VerifyServer For(string address, Func<string> password)
        {
            if (Origin(address) == null) return null;
            var secret = password();
            return string.IsNullOrEmpty(secret) ? null : new VerifyServer(address, secret);
        }

        /// <summary>Tries the address and the password; null = they are right, else what is wrong.</summary>
        public async Task<string> TestAsync(CancellationToken ct)
        {
            try
            {
                await ConnectAsync(ct).ConfigureAwait(false);
                await PostAsync(VerifyMessage.CheckPath, JsonSerializer.Serialize(new VerifyMessage { Base = "" }, VerifyMessage.Json), ct).ConfigureAwait(false);
                return null;
            }
            catch (Trouble ex) { return ex.Message; }
        }

        /// <summary>What Windows knows of these differences, by their path; only those it can answer for.</summary>
        public Task<Dictionary<string, MasterAnswer>> CheckAsync(string baseRoot, IDictionary<string, string> roots, IEnumerable<ObservedChange> changes, CancellationToken ct) =>
            AskAsync(VerifyMessage.CheckPath, baseRoot, roots, changes, ct);

        /// <summary>Tells Windows that they have been accepted here.</summary>
        public Task<Dictionary<string, MasterAnswer>> AcceptAsync(string baseRoot, IDictionary<string, string> roots, IEnumerable<ObservedChange> changes, CancellationToken ct) =>
            AskAsync(VerifyMessage.AcceptPath, baseRoot, roots, changes, ct);

        async Task<Dictionary<string, MasterAnswer>> AskAsync(string path, string baseRoot, IDictionary<string, string> roots, IEnumerable<ObservedChange> changes, CancellationToken ct)
        {
            var found = new Dictionary<string, MasterAnswer>(StringComparer.Ordinal);
            var list = changes.ToList();
            // A folder outside every alias has no name the other computer understands
            var portable = PathAlias.MakePortableForOthers(baseRoot, roots);
            if (Problem != null || list.Count == 0 || string.IsNullOrEmpty(portable) || portable[0] != '{') return found;
            try
            {
                await ConnectAsync(ct).ConfigureAwait(false);
                foreach (var part in list.Chunk(VerifyMessage.MaxItems))
                {
                    var message = new VerifyMessage { Base = portable, Changes = part.Select(c => new VerifyMessage.Item { Path = c.Relative.Replace('\\', '/'), Deleted = c.Deleted, Size = c.Size, Ticks = c.Ticks }).ToList() };
                    using var reply = JsonDocument.Parse(await PostAsync(path, JsonSerializer.Serialize(message, VerifyMessage.Json), ct).ConfigureAwait(false));
                    var answers = reply.RootElement.GetProperty("answers");
                    if (answers.GetArrayLength() != part.Length) throw new Trouble("el servidor ha dado una respuesta incompleta.");
                    for (var i = 0; i < part.Length; i++)
                        if (Enum.TryParse<MasterAnswer>(answers[i].GetString(), out var answer) && answer != MasterAnswer.Unknown) found[part[i].Relative] = answer;
                }
            }
            catch (Trouble ex) { Fail(ex.Message); }
            catch (Exception ex) when (ex is JsonException || ex is KeyNotFoundException || ex is InvalidOperationException) { Fail("el servidor ha dado una respuesta que no se entiende."); }
            return found;
        }

        void Fail(string message)
        {
            Problem = message;
            PlatformServices.Log.Warn("Verificar ficheros: no se pudo preguntar al servidor: " + message);
        }
    }
}
