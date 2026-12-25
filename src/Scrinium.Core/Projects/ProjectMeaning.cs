using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Core.Platform;

namespace Scrinium.Core.Projects
{
    /// <summary>What travels to the server to look by meaning for the topics of a project, under /api/v1/semantic/search. Paths and bases as {Alias}/rest.</summary>
    internal sealed class MeaningQuestion
    {
        public const string Path = "/api/v1/semantic/search";
        public const int MaxQueries = 60, MaxQueryChars = 600, MaxDocuments = 50;
        public static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        public List<string> Queries { get; set; } = new List<string>();
        public List<string> Bases { get; set; } = new List<string>();

        /// <summary>Files and folders that must not take a place: the project itself, what was discarded.</summary>
        public List<string> Without { get; set; } = new List<string>();
        public int Max { get; set; } = 20;

        /// <summary>When it is not null, only these files: what is new since the last report. A server before 3.22 does not know it, so what comes back is looked at here too.</summary>
        public List<string> Only { get; set; }
        public const int MaxOnly = 5000;
    }

    internal sealed class MeaningAnswer
    {
        /// <summary>False when the server has nothing indexed by meaning.</summary>
        public bool Ready { get; set; }

        /// <summary>The bases asked for that the server has by meaning.</summary>
        public List<string> Covered { get; set; } = new List<string>();

        /// <summary>One list per question, the closest first, each document once with its best passage.</summary>
        public List<List<MeaningHit>> Found { get; set; } = new List<List<MeaningHit>>();
    }

    internal sealed class MeaningHit
    {
        public string Path { get; set; } = "";
        public string Text { get; set; } = "";
        public double Score { get; set; }
    }

    /// <summary>A base of the server, for choosing what it prepares by meaning: what it takes is an estimate from the size of its index. A server before 3.21 only says its name and whether it is indexed.</summary>
    internal sealed class MeaningBase
    {
        public string Name { get; set; } = "";
        public bool Indexed { get; set; }
        public bool Chosen { get; set; }
        public int Documents { get; set; }

        /// <summary>The documents already looked at.</summary>
        public int Done { get; set; }
        public long Passages { get; set; }
        public double Hours { get; set; }
        public bool TooBig { get; set; }
    }

    /// <summary>What the server has by meaning and how it is going (GET /api/v1/semantic).</summary>
    internal sealed class MeaningSetup
    {
        public const string Path = "/api/v1/semantic", SavePath = Path + "/settings";

        public sealed class State
        {
            public bool Model { get; set; }
            public bool Running { get; set; }
            public int Pending { get; set; }
            public string Problem { get; set; } = "";
            public List<string> Bases { get; set; } = new List<string>();
            public bool Inbox { get; set; }
        }

        public State Status { get; set; }
        public List<MeaningBase> Available { get; set; }
    }

    /// <summary>
    /// Asks the server for what the bases have about each topic by meaning, which only it can look for. Optional: it never throws for what can go wrong with a server
    /// (off, an older version, a wrong password), and <see cref="Problem"/> says why, in words to show; the search goes on by words.
    /// </summary>
    internal sealed class MeaningServer : ServerClient
    {
        MeaningServer(string address, string password) : base(address, password) { }

        public string Problem { get; private set; }

        /// <summary>The server of this computer's settings (the one of «Verificar ficheros»), or null when there is none.</summary>
        public static MeaningServer For(string address, Func<string> password)
        {
            if (Origin(address) == null) return null;
            var secret = password();
            return string.IsNullOrEmpty(secret) ? null : new MeaningServer(address, secret);
        }

        /// <summary>What it has and could have by meaning; null when it could not be asked. The session stays open for the next time: end it with <see cref="LeaveAsync"/>.</summary>
        public Task<MeaningSetup> SetupAsync(CancellationToken ct) => TryAsync(async () =>
        {
            var setup = JsonSerializer.Deserialize<MeaningSetup>(await GetAsync(MeaningSetup.Path, ct).ConfigureAwait(false), MeaningQuestion.Json);
            return setup?.Status?.Bases != null && setup.Available != null && setup.Available.All(b => b?.Name != null) ? setup : throw new JsonException("incompleta");
        }, ct);

        /// <summary>Changes what it prepares, which it starts doing at once. False when it could not, and <see cref="Problem"/> says why.</summary>
        public async Task<bool> SaveSetupAsync(IReadOnlyList<string> bases, bool inbox, CancellationToken ct) =>
            await TryAsync(() => PostAsync(MeaningSetup.SavePath, JsonSerializer.Serialize(new { bases, inbox }), ct), ct).ConfigureAwait(false) != null;

        public Task LeaveAsync() => DisconnectAsync();

        async Task<T> TryAsync<T>(Func<Task<T>> work, CancellationToken ct) where T : class
        {
            Problem = null;
            try
            {
                await ConnectAsync(ct).ConfigureAwait(false);
                return await work().ConfigureAwait(false);
            }
            catch (Trouble ex) { Problem = ex.Message; }
            catch (JsonException) { Problem = "el servidor ha dado una respuesta que no se entiende."; }
            return null;
        }

        /// <summary>Null when it could not be asked.</summary>
        public async Task<MeaningAnswer> AskAsync(MeaningQuestion question, CancellationToken ct)
        {
            try
            {
                await ConnectAsync(ct).ConfigureAwait(false);
                try
                {
                    var answer = JsonSerializer.Deserialize<MeaningAnswer>(await PostAsync(MeaningQuestion.Path, JsonSerializer.Serialize(question, MeaningQuestion.Json), ct).ConfigureAwait(false), MeaningQuestion.Json);
                    if (answer?.Found == null || answer.Covered == null || answer.Ready && answer.Found.Count != question.Queries.Count || answer.Found.Any(f => f == null || f.Any(h => h?.Path == null || h.Text == null)))
                        throw new JsonException("incompleta");
                    return answer;
                }
                finally { await DisconnectAsync().ConfigureAwait(false); }
            }
            catch (Trouble ex) { Problem = ex.Message; }
            catch (JsonException) { Problem = "el servidor ha dado una respuesta que no se entiende."; }
            PlatformServices.Log.Warn("Documentalista: no se pudo buscar por el significado: " + Problem);
            return null;
        }

        /// <summary>What the whole project is about: what the user asks for in their own words, when it is short enough to be a sentence.</summary>
        public static string QueryFor(Project project)
        {
            var ideas = string.Join(", ", project.Ideas.Select(i => i[0]));
            var wanted = (project.Instructions ?? "").Trim();
            var query = wanted.Length is > 0 and <= 300 ? wanted + " (" + ideas + ")" : ideas;
            return query.Length > MeaningQuestion.MaxQueryChars ? query.Substring(0, MeaningQuestion.MaxQueryChars) : query;
        }

        /// <summary>What a topic is about, as a sentence: the model compares meanings, and a list of synonyms in five languages has none.</summary>
        public static string QueryFor(Project project, ProjectTopic topic)
        {
            var title = topic.Title.Trim();
            var about = title.Length > 0 ? title : string.Join(", ", topic.Terms.Take(4));
            var subject = string.Join(", ", project.Ideas.Count > 0 ? project.Ideas.Select(i => i[0]) : project.Subject.Take(4));
            var query = subject.Length > 0 ? about + " (" + subject + ")" : about;
            return query.Length > MeaningQuestion.MaxQueryChars ? query.Substring(0, MeaningQuestion.MaxQueryChars) : query;
        }
    }
}
