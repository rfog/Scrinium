using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Scrinium.Server.Podcasts;

sealed class Podcast
{
    public long Id { get; set; }
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Image { get; set; } = "";
    public string Link { get; set; } = "";

    /// <summary>Its own playback speed; 0 follows the general one.</summary>
    public double Speed { get; set; }

    /// <summary>New episodes go to the end of the queue by themselves.</summary>
    public bool AutoQueue { get; set; }

    /// <summary>"feed", or "videos" for the one that holds the audio taken from YouTube videos.</summary>
    public string Kind { get; set; } = "feed";
    public string ETag { get; set; }
    public string LastModified { get; set; }
    public long NextCheck { get; set; }
    public string Error { get; set; } = "";
    public int FailCount { get; set; }

    /// <summary>Its episodes have been read once: from then on what comes is new.</summary>
    public bool Fetched { get; set; }
    public int Unplayed { get; set; }

    public bool IsVideos => Kind == PodcastStore.VideosKind;
}

sealed class Episode
{
    public long Id { get; set; }
    public long PodcastId { get; set; }
    public string PodcastTitle { get; set; } = "";
    public string PodcastImage { get; set; } = "";
    public string Guid { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string AudioUrl { get; set; } = "";
    public string AudioType { get; set; } = "";
    public double Duration { get; set; }
    public long? Published { get; set; }
    public string Image { get; set; } = "";
    public string Link { get; set; } = "";
    public bool Played { get; set; }
    public double Position { get; set; }
    public double? QueuePos { get; set; }

    /// <summary>"ready"; for the audio of a video, "pending", "running" or "failed" until it is.</summary>
    public string State { get; set; } = PodcastStore.Ready;
    public string Error { get; set; } = "";
    public string File { get; set; }
    public string VideoId { get; set; }
    public int Attempts { get; set; }

    /// <summary>How its transcription is: "" (never asked for), "pending", "running", "done" or "failed".</summary>
    public string Transcript { get; set; } = "";
    public string TranscriptError { get; set; } = "";
    public int TranscriptAttempts { get; set; }
}

/// <summary>A podcast's episode as its feed gives it.</summary>
sealed class FeedEpisode
{
    public string Guid { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string AudioUrl { get; set; } = "";
    public string AudioType { get; set; } = "";
    public double Duration { get; set; }
    public long? Published { get; set; }
    public string Image { get; set; } = "";
    public string Link { get; set; } = "";
}

/// <summary>
/// The podcasts of the server, apart from the reader's articles (<c>podcasts.db</c>): subscriptions, episodes with where each one was left, and the queue («A continuación»). The audio
/// of a YouTube video is one more episode, of a podcast of its own, whose file the server downloads.
/// </summary>
sealed class PodcastStore
{
    public const string VideosKind = "videos", VideosUrl = "scrinium:videos";
    public const string Ready = "ready", Pending = "pending", Running = "running", Failed = "failed";

    readonly string _connection;

    public PodcastStore(string path)
    {
        _connection = new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString();
        using var db = Open();
        Execute(db, "PRAGMA journal_mode=WAL");
        Execute(db, @"
CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS podcasts(
  id INTEGER PRIMARY KEY, url TEXT NOT NULL UNIQUE, title TEXT NOT NULL DEFAULT '', author TEXT NOT NULL DEFAULT '', image TEXT NOT NULL DEFAULT '', link TEXT NOT NULL DEFAULT '',
  speed REAL NOT NULL DEFAULT 0, auto_queue INTEGER NOT NULL DEFAULT 0, kind TEXT NOT NULL DEFAULT 'feed', etag TEXT, last_modified TEXT, next_check INTEGER NOT NULL DEFAULT 0,
  error TEXT NOT NULL DEFAULT '', fail_count INTEGER NOT NULL DEFAULT 0, fetched INTEGER NOT NULL DEFAULT 0, added INTEGER NOT NULL DEFAULT 0);
CREATE TABLE IF NOT EXISTS episodes(
  id INTEGER PRIMARY KEY, podcast_id INTEGER NOT NULL REFERENCES podcasts(id) ON DELETE CASCADE, guid TEXT NOT NULL, title TEXT NOT NULL DEFAULT '', description TEXT NOT NULL DEFAULT '',
  audio_url TEXT NOT NULL DEFAULT '', audio_type TEXT NOT NULL DEFAULT '', duration REAL NOT NULL DEFAULT 0, published INTEGER, sort_at INTEGER NOT NULL DEFAULT 0, image TEXT NOT NULL DEFAULT '',
  link TEXT NOT NULL DEFAULT '', played INTEGER NOT NULL DEFAULT 0, played_at INTEGER, position REAL NOT NULL DEFAULT 0, queue_pos REAL, state TEXT NOT NULL DEFAULT 'ready', error TEXT NOT NULL DEFAULT '',
  file TEXT, video_id TEXT, attempts INTEGER NOT NULL DEFAULT 0, not_before INTEGER NOT NULL DEFAULT 0, added INTEGER NOT NULL DEFAULT 0, UNIQUE(podcast_id, guid));
CREATE INDEX IF NOT EXISTS episodes_by_podcast ON episodes(podcast_id, sort_at);
CREATE INDEX IF NOT EXISTS episodes_queue ON episodes(queue_pos) WHERE queue_pos IS NOT NULL;
CREATE TABLE IF NOT EXISTS transcripts(episode_id INTEGER PRIMARY KEY REFERENCES episodes(id) ON DELETE CASCADE, state TEXT NOT NULL DEFAULT 'pending', error TEXT NOT NULL DEFAULT '',
  attempts INTEGER NOT NULL DEFAULT 0, not_before INTEGER NOT NULL DEFAULT 0, added INTEGER NOT NULL DEFAULT 0);
CREATE TABLE IF NOT EXISTS import_marks(feed_url TEXT NOT NULL, audio_url TEXT NOT NULL, played INTEGER NOT NULL, position REAL NOT NULL DEFAULT 0, PRIMARY KEY(feed_url, audio_url));");
    }

    SqliteConnection Open()
    {
        var db = new SqliteConnection(_connection);
        db.Open();
        Execute(db, "PRAGMA foreign_keys=ON");
        return db;
    }

    static void Execute(SqliteConnection db, string sql, params (string, object)[] values)
    {
        using var command = Command(db, sql, values);
        command.ExecuteNonQuery();
    }

    static SqliteCommand Command(SqliteConnection db, string sql, params (string, object)[] values)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    // ---- settings ----

    public string Setting(string key)
    {
        using var db = Open();
        using var command = Command(db, "SELECT value FROM settings WHERE key=$k", ("$k", key));
        return command.ExecuteScalar() as string;
    }

    public void SetSetting(string key, string value)
    {
        using var db = Open();
        Execute(db, "INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value", ("$k", key), ("$v", value));
    }

    // ---- podcasts ----

    const string PodcastColumns = "p.id,p.url,p.title,p.author,p.image,p.link,p.speed,p.auto_queue,p.kind,p.etag,p.last_modified,p.next_check,p.error,p.fail_count,p.fetched," +
                                  "(SELECT COUNT(*) FROM episodes e WHERE e.podcast_id=p.id AND e.played=0 AND e.queue_pos IS NULL)";

    static Podcast ReadPodcast(SqliteDataReader row) => new()
    {
        Id = row.GetInt64(0), Url = row.GetString(1), Title = row.GetString(2), Author = row.GetString(3), Image = row.GetString(4), Link = row.GetString(5), Speed = row.GetDouble(6),
        AutoQueue = row.GetInt64(7) != 0, Kind = row.GetString(8), ETag = row.IsDBNull(9) ? null : row.GetString(9), LastModified = row.IsDBNull(10) ? null : row.GetString(10),
        NextCheck = row.GetInt64(11), Error = row.GetString(12), FailCount = row.GetInt32(13), Fetched = row.GetInt64(14) != 0, Unplayed = row.GetInt32(15),
    };

    public IReadOnlyList<Podcast> Podcasts()
    {
        using var db = Open();
        using var command = Command(db, "SELECT " + PodcastColumns + " FROM podcasts p ORDER BY p.kind='videos' DESC, p.title COLLATE NOCASE");
        using var row = command.ExecuteReader();
        var list = new List<Podcast>();
        while (row.Read()) list.Add(ReadPodcast(row));
        return list;
    }

    public Podcast Podcast(long id)
    {
        using var db = Open();
        using var command = Command(db, "SELECT " + PodcastColumns + " FROM podcasts p WHERE p.id=$i", ("$i", id));
        using var row = command.ExecuteReader();
        return row.Read() ? ReadPodcast(row) : null;
    }

    public IReadOnlyList<Podcast> DuePodcasts(long now)
    {
        using var db = Open();
        using var command = Command(db, "SELECT " + PodcastColumns + " FROM podcasts p WHERE p.kind='feed' AND p.next_check<=$n ORDER BY p.next_check", ("$n", now));
        using var row = command.ExecuteReader();
        var list = new List<Podcast>();
        while (row.Read()) list.Add(ReadPodcast(row));
        return list;
    }

    /// <summary>Adds it unless that address is already there; true when it was new.</summary>
    public bool AddPodcast(string url, string title)
    {
        using var db = Open();
        using var command = Command(db, "INSERT OR IGNORE INTO podcasts(url,title,added) VALUES($u,$t,$n)", ("$u", url), ("$t", title ?? ""), ("$n", Now));
        return command.ExecuteNonQuery() > 0;
    }

    public long PodcastIdOf(string url)
    {
        using var db = Open();
        using var command = Command(db, "SELECT id FROM podcasts WHERE url=$u", ("$u", url));
        return command.ExecuteScalar() is long id ? id : 0;
    }

    /// <summary>The podcast that holds the audio of the videos, made the first time it is needed.</summary>
    public long VideosPodcast()
    {
        using var db = Open();
        Execute(db, "INSERT OR IGNORE INTO podcasts(url,title,kind,fetched,added) VALUES($u,'Vídeos de YouTube',$k,1,$n)", ("$u", VideosUrl), ("$k", VideosKind), ("$n", Now));
        using var command = Command(db, "SELECT id FROM podcasts WHERE url=$u", ("$u", VideosUrl));
        return (long)command.ExecuteScalar()!;
    }

    public void SetPodcastInfo(long id, string title, string author, string image, string link)
    {
        using var db = Open();
        // A title typed by hand or from the OPML gives way to the feed's only while it has none
        Execute(db, "UPDATE podcasts SET title=CASE WHEN $t<>'' THEN $t ELSE title END,author=$a,image=$im,link=$l WHERE id=$i",
            ("$t", title ?? ""), ("$a", author ?? ""), ("$im", image ?? ""), ("$l", link ?? ""), ("$i", id));
    }

    public void FetchSucceeded(long id, string etag, string lastModified, long nextCheck)
    {
        using var db = Open();
        Execute(db, "UPDATE podcasts SET etag=$e,last_modified=$m,next_check=$c,error='',fail_count=0,fetched=1 WHERE id=$i", ("$e", etag), ("$m", lastModified), ("$c", nextCheck), ("$i", id));
    }

    public void FetchFailed(long id, string error, long nextCheck)
    {
        using var db = Open();
        Execute(db, "UPDATE podcasts SET error=$e,fail_count=fail_count+1,next_check=$c WHERE id=$i", ("$e", error), ("$c", nextCheck), ("$i", id));
    }

    public void SetOptions(long id, double? speed, bool? autoQueue)
    {
        using var db = Open();
        if (speed is double s) Execute(db, "UPDATE podcasts SET speed=$s WHERE id=$i", ("$s", s), ("$i", id));
        if (autoQueue is bool q) Execute(db, "UPDATE podcasts SET auto_queue=$q WHERE id=$i", ("$q", q ? 1 : 0), ("$i", id));
    }

    /// <summary>Gone with its episodes. The files of the videos' audio are returned, for the caller to delete.</summary>
    public IReadOnlyList<string> DeletePodcast(long id)
    {
        using var db = Open();
        var files = Files(db, "SELECT file FROM episodes WHERE podcast_id=$i AND file IS NOT NULL", ("$i", id));
        Execute(db, "DELETE FROM podcasts WHERE id=$i", ("$i", id));
        return files;
    }

    public void CheckAllNow()
    {
        using var db = Open();
        Execute(db, "UPDATE podcasts SET next_check=0 WHERE kind='feed'");
    }

    // ---- what Overcast knew: applied when the feed is read for the first time ----

    public void AddImportMark(string feedUrl, string audioUrl, bool played, double position)
    {
        using var db = Open();
        Execute(db, "INSERT INTO import_marks(feed_url,audio_url,played,position) VALUES($f,$a,$p,$o) ON CONFLICT(feed_url,audio_url) DO UPDATE SET played=excluded.played,position=excluded.position",
            ("$f", feedUrl), ("$a", audioUrl), ("$p", played ? 1 : 0), ("$o", position));
    }

    Dictionary<string, (bool Played, double Position)> ImportMarks(SqliteConnection db, string feedUrl)
    {
        using var command = Command(db, "SELECT audio_url,played,position FROM import_marks WHERE feed_url=$f", ("$f", feedUrl));
        using var row = command.ExecuteReader();
        var marks = new Dictionary<string, (bool Played, double Position)>(StringComparer.Ordinal);
        while (row.Read()) marks[row.GetString(0)] = (row.GetInt64(1) != 0, row.GetDouble(2));
        return marks;
    }

    // ---- episodes ----

    /// <summary>
    /// Adds what is new and refreshes what changed in the feed, without touching where each one was left. The first time a feed is read, only its newest episode stays unplayed (a new
    /// subscription would otherwise bring years of them), unless Overcast's OPML said what had been played. Returns the new ones.
    /// </summary>
    public IReadOnlyList<long> SaveEpisodes(Podcast podcast, IReadOnlyList<FeedEpisode> episodes)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        var first = !podcast.Fetched;
        var marks = first ? ImportMarks(db, podcast.Url) : new Dictionary<string, (bool Played, double Position)>();
        var newest = episodes.OrderByDescending(e => e.Published ?? 0).FirstOrDefault();
        var added = new List<long>();
        foreach (var episode in episodes)
        {
            var played = false;
            double position = 0;
            if (first)
            {
                if (marks.Count > 0) { if (marks.TryGetValue(episode.AudioUrl, out var mark)) (played, position) = (mark.Played, mark.Position); else played = true; }
                else played = !ReferenceEquals(episode, newest);
            }
            var sortAt = episode.Published ?? Now;
            using var insert = Command(db, @"INSERT INTO episodes(podcast_id,guid,title,description,audio_url,audio_type,duration,published,sort_at,image,link,played,played_at,position,added)
VALUES($p,$g,$t,$d,$a,$at,$du,$pu,$s,$im,$l,$pl,$pa,$po,$n)
ON CONFLICT(podcast_id,guid) DO UPDATE SET title=excluded.title,description=excluded.description,audio_url=excluded.audio_url,audio_type=excluded.audio_type,
  duration=CASE WHEN excluded.duration>0 THEN excluded.duration ELSE episodes.duration END,image=excluded.image,link=excluded.link
RETURNING id, (added=$n)",
                ("$p", podcast.Id), ("$g", episode.Guid), ("$t", episode.Title), ("$d", episode.Description), ("$a", episode.AudioUrl), ("$at", episode.AudioType), ("$du", episode.Duration),
                ("$pu", episode.Published), ("$s", sortAt), ("$im", episode.Image), ("$l", episode.Link), ("$pl", played ? 1 : 0), ("$pa", played ? Now : null), ("$po", position), ("$n", Now));
            insert.Transaction = transaction;
            using var row = insert.ExecuteReader();
            if (row.Read() && row.GetInt64(1) != 0 && !first) added.Add(row.GetInt64(0));
        }
        if (first && marks.Count > 0)
            using (var clear = Command(db, "DELETE FROM import_marks WHERE feed_url=$f", ("$f", podcast.Url))) { clear.Transaction = transaction; clear.ExecuteNonQuery(); }
        transaction.Commit();
        return added;
    }

    const string EpisodeColumns = "e.id,e.podcast_id,p.title,p.image,e.guid,e.title,e.description,e.audio_url,e.audio_type,e.duration,e.published,e.image,e.link,e.played,e.position,e.queue_pos,e.state,e.error,e.file,e.video_id,e.attempts,COALESCE(t.state,''),COALESCE(t.error,''),COALESCE(t.attempts,0)";

    static Episode ReadEpisode(SqliteDataReader row) => new()
    {
        Id = row.GetInt64(0), PodcastId = row.GetInt64(1), PodcastTitle = row.GetString(2), PodcastImage = row.GetString(3), Guid = row.GetString(4), Title = row.GetString(5),
        Description = row.GetString(6), AudioUrl = row.GetString(7), AudioType = row.GetString(8), Duration = row.GetDouble(9), Published = row.IsDBNull(10) ? null : row.GetInt64(10),
        Image = row.GetString(11), Link = row.GetString(12), Played = row.GetInt64(13) != 0, Position = row.GetDouble(14), QueuePos = row.IsDBNull(15) ? null : row.GetDouble(15),
        State = row.GetString(16), Error = row.GetString(17), File = row.IsDBNull(18) ? null : row.GetString(18), VideoId = row.IsDBNull(19) ? null : row.GetString(19), Attempts = row.GetInt32(20),
        Transcript = row.GetString(21), TranscriptError = row.GetString(22), TranscriptAttempts = row.GetInt32(23),
    };

    List<Episode> Episodes(string where, string order, int limit, int offset, params (string, object)[] values)
    {
        using var db = Open();
        using var command = Command(db, "SELECT " + EpisodeColumns + " FROM episodes e JOIN podcasts p ON p.id=e.podcast_id LEFT JOIN transcripts t ON t.episode_id=e.id WHERE " + where + " ORDER BY " + order + " LIMIT $lim OFFSET $off",
            values.Concat(new (string, object)[] { ("$lim", limit), ("$off", offset) }).ToArray());
        using var row = command.ExecuteReader();
        var list = new List<Episode>();
        while (row.Read()) list.Add(ReadEpisode(row));
        return list;
    }

    public Episode Episode(long id) => Episodes("e.id=$i", "e.id", 1, 0, ("$i", id)).FirstOrDefault();

    public IReadOnlyList<Episode> Queue() => Episodes("e.queue_pos IS NOT NULL", "e.queue_pos, e.id", 500, 0);

    /// <summary>Unplayed episodes of every podcast, newest first, except those already in the queue: «Nuevos» is what has not been dealt with yet (the user's wish, 21/11/2026).
    /// One taken out of the queue unheard comes back here.</summary>
    public IReadOnlyList<Episode> New(int limit, int offset) => Episodes("e.played=0 AND e.queue_pos IS NULL", "e.sort_at DESC, e.id DESC", limit, offset);

    public IReadOnlyList<Episode> OfPodcast(long podcastId, int limit, int offset) => Episodes("e.podcast_id=$p", "e.sort_at DESC, e.id DESC", limit, offset, ("$p", podcastId));

    public int CountNew()
    {
        using var db = Open();
        using var command = Command(db, "SELECT COUNT(*) FROM episodes WHERE played=0 AND queue_pos IS NULL");
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public void SetProgress(long id, double position, double duration)
    {
        using var db = Open();
        Execute(db, "UPDATE episodes SET position=$p,duration=CASE WHEN $d>0 THEN $d ELSE duration END WHERE id=$i", ("$p", Math.Max(0, position)), ("$d", duration), ("$i", id));
    }

    /// <summary>Played goes out of the queue and starts from the beginning if heard again; unplayed keeps where it was.</summary>
    public void SetPlayed(long id, bool played)
    {
        using var db = Open();
        if (played) Execute(db, "UPDATE episodes SET played=1,played_at=$n,position=0,queue_pos=NULL WHERE id=$i", ("$n", Now), ("$i", id));
        else Execute(db, "UPDATE episodes SET played=0,played_at=NULL WHERE id=$i", ("$i", id));
    }

    public void MarkPodcastPlayed(long podcastId)
    {
        using var db = Open();
        Execute(db, "UPDATE episodes SET played=1,played_at=$n,position=0,queue_pos=NULL WHERE podcast_id=$p AND played=0 AND state='ready'", ("$n", Now), ("$p", podcastId));
    }

    /// <summary>
    /// Where it goes in the queue: «top» (it is being played), «next» (right after the one at the top), «end», or «remove». Adding marks it unplayed: what is queued is meant to be heard.
    /// </summary>
    public void Enqueue(long id, string where)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        var positions = new List<(long Id, double Pos)>();
        using (var list = Command(db, "SELECT id,queue_pos FROM episodes WHERE queue_pos IS NOT NULL AND id<>$i ORDER BY queue_pos,id", ("$i", id)))
        {
            list.Transaction = transaction;
            using var row = list.ExecuteReader();
            while (row.Read()) positions.Add((row.GetInt64(0), row.GetDouble(1)));
        }
        double? pos = where switch
        {
            "remove" => null,
            "top" => positions.Count == 0 ? 1 : positions[0].Pos - 1,
            "next" => positions.Count == 0 ? 1 : positions.Count == 1 ? positions[0].Pos + 1 : (positions[0].Pos + positions[1].Pos) / 2,
            "end" => positions.Count == 0 ? 1 : positions[^1].Pos + 1,
            _ => throw new InvalidOperationException("No sé dónde ponerlo en la cola."),
        };
        using (var update = Command(db, pos == null ? "UPDATE episodes SET queue_pos=NULL WHERE id=$i" : "UPDATE episodes SET queue_pos=$q,played=0,played_at=NULL WHERE id=$i", ("$q", pos), ("$i", id)))
        {
            update.Transaction = transaction;
            update.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    /// <summary>Swaps it with the one before (-1) or after (+1) it in the queue.</summary>
    public void MoveInQueue(long id, int direction)
    {
        var queue = Queue().ToList();
        var at = queue.FindIndex(e => e.Id == id);
        var other = at + Math.Sign(direction);
        if (at < 0 || other < 0 || other >= queue.Count) return;
        using var db = Open();
        using var transaction = db.BeginTransaction();
        foreach (var (episode, pos) in new[] { (queue[at], queue[other].QueuePos), (queue[other], queue[at].QueuePos) })
            using (var update = Command(db, "UPDATE episodes SET queue_pos=$q WHERE id=$i", ("$q", pos), ("$i", episode.Id))) { update.Transaction = transaction; update.ExecuteNonQuery(); }
        transaction.Commit();
    }

    /// <summary>
    /// Puts it right before that one, or at the end without one (or if it has left the queue meanwhile). One that is not in the queue enters it.
    /// All the positions are written again: halving the gap between two neighbours every time would run out of digits.
    /// </summary>
    public void PlaceInQueue(long id, long? before)
    {
        if (before == id) return;
        using var db = Open();
        using var transaction = db.BeginTransaction();
        var ids = new List<long>();
        using (var list = Command(db, "SELECT id FROM episodes WHERE queue_pos IS NOT NULL AND id<>$i ORDER BY queue_pos,id", ("$i", id)))
        {
            list.Transaction = transaction;
            using var row = list.ExecuteReader();
            while (row.Read()) ids.Add(row.GetInt64(0));
        }
        var at = before is long other ? ids.IndexOf(other) : -1;
        ids.Insert(at < 0 ? ids.Count : at, id);
        for (var i = 0; i < ids.Count; i++)
            using (var update = Command(db, ids[i] == id ? "UPDATE episodes SET queue_pos=$q,played=0,played_at=NULL WHERE id=$i" : "UPDATE episodes SET queue_pos=$q WHERE id=$i",
                ("$q", (double)(i + 1)), ("$i", ids[i]))) { update.Transaction = transaction; update.ExecuteNonQuery(); }
        transaction.Commit();
    }

    /// <summary>The audio of a video, waiting to be downloaded. Not twice the same video while it is still there.</summary>
    public long AddVideo(string videoId, string title, string link)
    {
        var podcast = VideosPodcast();
        using var db = Open();
        using (var same = Command(db, "SELECT id FROM episodes WHERE podcast_id=$p AND guid=$g", ("$p", podcast), ("$g", "yt:" + videoId)))
            if (same.ExecuteScalar() is long existing) return existing;
        using var insert = Command(db, "INSERT INTO episodes(podcast_id,guid,title,link,sort_at,state,video_id,added) VALUES($p,$g,$t,$l,$n,'pending',$v,$n) RETURNING id",
            ("$p", podcast), ("$g", "yt:" + videoId), ("$t", string.IsNullOrWhiteSpace(title) ? "Vídeo " + videoId : title), ("$l", link ?? ""), ("$n", Now), ("$v", videoId));
        return (long)insert.ExecuteScalar()!;
    }

    public Episode NextVideo(long now) => Episodes("e.state='pending' AND e.not_before<=$n", "e.id", 1, 0, ("$n", now)).FirstOrDefault();

    public void StartVideo(long id)
    {
        using var db = Open();
        Execute(db, "UPDATE episodes SET state='running',error='' WHERE id=$i", ("$i", id));
    }

    public void VideoReady(long id, string title, string author, string description, string image, double duration, long? published, string file, string audioType)
    {
        using var db = Open();
        Execute(db, @"UPDATE episodes SET state='ready',error='',title=CASE WHEN $t<>'' THEN $t ELSE title END,description=$d,image=$im,duration=$du,published=$pu,file=$f,audio_type=$at,
  audio_url='' WHERE id=$i", ("$t", string.IsNullOrWhiteSpace(author) ? title ?? "" : (title ?? "") + " · " + author), ("$d", description ?? ""), ("$im", image ?? ""), ("$du", duration),
            ("$pu", published), ("$f", file), ("$at", audioType), ("$i", id));
    }

    public void VideoFailed(long id, int attempts, string error, long notBefore, bool final)
    {
        using var db = Open();
        Execute(db, "UPDATE episodes SET state=$s,attempts=$a,error=$e,not_before=$n WHERE id=$i", ("$s", final ? Failed : Pending), ("$a", attempts), ("$e", error), ("$n", notBefore), ("$i", id));
    }

    public void RetryVideo(long id)
    {
        using var db = Open();
        Execute(db, "UPDATE episodes SET state='pending',attempts=0,error='',not_before=0 WHERE id=$i AND state='failed'", ("$i", id));
    }

    /// <summary>What was running when the service stopped goes back to its turn.</summary>
    public void RestartInterrupted()
    {
        using var db = Open();
        Execute(db, "UPDATE episodes SET state='pending' WHERE state='running'");
        RestartTranscripts();
    }

    // ---- transcriptions asked for ----

    public void RestartTranscripts()
    {
        using var db = Open();
        Execute(db, "UPDATE transcripts SET state='pending' WHERE state='running'");
    }

    /// <summary>Asks for it (again, if it was done or failed); one already waiting or on its way stays as it is.</summary>
    public void AskTranscript(long id)
    {
        using var db = Open();
        Execute(db, "INSERT INTO transcripts(episode_id,added) VALUES($i,$n) ON CONFLICT(episode_id) DO UPDATE SET state='pending',error='',attempts=0,not_before=0,added=excluded.added WHERE state NOT IN ('pending','running')", ("$i", id), ("$n", Now));
    }

    public void ForgetTranscript(long id)
    {
        using var db = Open();
        Execute(db, "DELETE FROM transcripts WHERE episode_id=$i", ("$i", id));
    }

    public Episode NextTranscript(long now) => Episodes("t.state='pending' AND t.not_before<=$n AND e.state='ready'", "t.added, e.id", 1, 0, ("$n", now)).FirstOrDefault();

    public IReadOnlyList<Episode> Transcripts() => Episodes("t.state IN ('pending','running')", "t.added, e.id", 200, 0);

    /// <summary>Only changes one that is still asked for: cancelled meanwhile, its row is gone.</summary>
    public void SetTranscript(long id, string state, string error = "", int attempts = 0, long notBefore = 0)
    {
        using var db = Open();
        Execute(db, "UPDATE transcripts SET state=$s,error=$e,attempts=$a,not_before=$n WHERE episode_id=$i", ("$s", state), ("$e", error ?? ""), ("$a", attempts), ("$n", notBefore), ("$i", id));
    }

    /// <summary>Takes away an episode that the server holds (the audio of a video), with its file returned for the caller to delete. Feed episodes stay: their feed would bring them back.</summary>
    public string DeleteVideo(long id)
    {
        using var db = Open();
        var file = Files(db, "SELECT file FROM episodes WHERE id=$i AND file IS NOT NULL", ("$i", id)).FirstOrDefault();
        Execute(db, "DELETE FROM episodes WHERE id=$i AND video_id IS NOT NULL AND state<>'running'", ("$i", id));
        return file;
    }

    /// <summary>The audio of videos heard more than <paramref name="days"/> ago: rows go, files are returned.</summary>
    public IReadOnlyList<string> DeleteOldVideos(int days)
    {
        var before = Now - (long)TimeSpan.FromDays(days).TotalMilliseconds;
        using var db = Open();
        var files = Files(db, "SELECT file FROM episodes WHERE video_id IS NOT NULL AND played=1 AND played_at<$b AND file IS NOT NULL", ("$b", before));
        Execute(db, "DELETE FROM episodes WHERE video_id IS NOT NULL AND played=1 AND played_at<$b", ("$b", before));
        return files;
    }

    static List<string> Files(SqliteConnection db, string sql, params (string, object)[] values)
    {
        using var command = Command(db, sql, values);
        using var row = command.ExecuteReader();
        var list = new List<string>();
        while (row.Read()) if (!row.IsDBNull(0)) list.Add(row.GetString(0));
        return list;
    }
}
