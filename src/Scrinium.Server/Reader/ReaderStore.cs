using System.Globalization;
using Microsoft.Data.Sqlite;
using Scrinium.Feeds;

namespace Scrinium.Server.Reader;

sealed class ReaderFolder
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
}

sealed class ReaderFeed
{
    public long Id { get; set; }
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string HtmlUrl { get; set; } = "";
    public long? FolderId { get; set; }
    public string FolderName { get; set; } = "";
    public string ETag { get; set; }
    public string LastModified { get; set; }
    public long? LastCheck { get; set; }
    public long? LastSuccess { get; set; }
    public long NextCheck { get; set; }
    public string Error { get; set; } = "";
    public int FailCount { get; set; }
    public int Unread { get; set; }
    public long? NewestAt { get; set; }

    /// <summary>Its articles are downloaded whole, on their own.</summary>
    public bool AlwaysFull { get; set; }

    /// <summary>The style of its articles, unless one has its own.</summary>
    public string Css { get; set; } = "";

    /// <summary>Kept with its articles, but the server does not reach its site on its own.</summary>
    public bool Paused { get; set; }
}

sealed class ReaderEntry
{
    public long Id { get; set; }
    public long FeedId { get; set; }
    public string FeedTitle { get; set; } = "";
    public string FeedUrl { get; set; } = "";
    public string Title { get; set; } = "";
    public string Link { get; set; } = "";
    public string Author { get; set; } = "";
    public long? Published { get; set; }
    public long SortAt { get; set; }
    public string Content { get; set; } = "";
    public string FullContent { get; set; }
    public bool Read { get; set; }
    public bool Favorite { get; set; }
    public string Css { get; set; } = "";
    public string FeedCss { get; set; } = "";
    public bool AlwaysFull { get; set; }
    public int FullTries { get; set; }
    public string Summary { get; set; }
    public string Translation { get; set; }
    public string TranslationTitle { get; set; }
    public bool ShowTranslated { get; set; }

    /// <summary>What it looks like: the style chosen for it, or else the one of its feed.</summary>
    public string EffectiveCss => Css.Length > 0 ? Css : FeedCss;
}

/// <summary>Something asked for an article: a PDF, a summary or a translation.</summary>
sealed class WorkItem
{
    public long Id { get; set; }
    public long EntryId { get; set; }
    public string EntryTitle { get; set; } = "";
    public string Kind { get; set; } = "";

    /// <summary>"pending", "running", "done" or "failed".</summary>
    public string State { get; set; } = "";
    public string Css { get; set; } = "";
    public bool Translated { get; set; }
    public int Attempts { get; set; }
    public string Error { get; set; } = "";
    public string Result { get; set; } = "";
}

/// <summary>Which articles a list shows.</summary>
sealed class ReaderQuery
{
    /// <summary>"unread", "favorites" or "all".</summary>
    public string View { get; set; } = "unread";
    public long? FeedId { get; set; }

    /// <summary>A folder; 0 means the feeds outside any folder.</summary>
    public long? FolderId { get; set; }
    public (long SortAt, long Id)? After { get; set; }

    /// <summary>A full-text expression made by <see cref="ReaderSearch.Expression"/>; null = no search.</summary>
    public string Match { get; set; }
    public int Max { get; set; } = 100;

    // Newest first only when browsing everything: the other two are worked through from the oldest
    public bool Descending => View == "all";
}

/// <summary>
/// The reader's database: one SQLite file in the data folder with the folders, the feeds and their articles. It belongs to this server alone, apart from the feed list and the read marks
/// the desktop apps share. A connection per operation: the pool keeps them cheap and the web and the poller run at the same time.
/// </summary>
sealed class ReaderStore
{
    /// <summary>Tries at downloading a whole article on its own, before leaving it with what the feed brings.</summary>
    public const int MaxFullTries = 3;

    readonly string _connection;

    public ReaderStore(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        _connection = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Cache = SqliteCacheMode.Private, DefaultTimeout = 30 }.ToString();
        using var db = Open();
        Execute(db, "PRAGMA journal_mode=WAL");
        Execute(db, @"
CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS folders(id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE COLLATE NOCASE);
CREATE TABLE IF NOT EXISTS feeds(
  id INTEGER PRIMARY KEY, url TEXT NOT NULL UNIQUE, title TEXT NOT NULL DEFAULT '', html_url TEXT NOT NULL DEFAULT '',
  folder_id INTEGER REFERENCES folders(id) ON DELETE SET NULL, etag TEXT, last_modified TEXT, last_check INTEGER, last_success INTEGER,
  next_check INTEGER NOT NULL DEFAULT 0, error TEXT NOT NULL DEFAULT '', fail_count INTEGER NOT NULL DEFAULT 0);
CREATE TABLE IF NOT EXISTS entries(
  id INTEGER PRIMARY KEY, feed_id INTEGER NOT NULL REFERENCES feeds(id) ON DELETE CASCADE, guid TEXT NOT NULL, link TEXT NOT NULL DEFAULT '', link_key TEXT NOT NULL DEFAULT '',
  title TEXT NOT NULL DEFAULT '', author TEXT NOT NULL DEFAULT '', published INTEGER, sort_at INTEGER NOT NULL, content TEXT NOT NULL DEFAULT '', full_content TEXT,
  read INTEGER NOT NULL DEFAULT 0, favorite INTEGER NOT NULL DEFAULT 0, css TEXT NOT NULL DEFAULT '', UNIQUE(feed_id, guid));
CREATE INDEX IF NOT EXISTS entries_unread ON entries(read, sort_at, id);
CREATE INDEX IF NOT EXISTS entries_feed ON entries(feed_id, read, sort_at, id);
CREATE INDEX IF NOT EXISTS entries_favorite ON entries(favorite, sort_at, id);
CREATE INDEX IF NOT EXISTS entries_link ON entries(link_key);
CREATE TABLE IF NOT EXISTS work(
  id INTEGER PRIMARY KEY, entry_id INTEGER NOT NULL REFERENCES entries(id) ON DELETE CASCADE, kind TEXT NOT NULL, state TEXT NOT NULL DEFAULT 'pending', css TEXT NOT NULL DEFAULT '',
  translated INTEGER NOT NULL DEFAULT 0, attempts INTEGER NOT NULL DEFAULT 0, error TEXT NOT NULL DEFAULT '', result TEXT NOT NULL DEFAULT '', not_before INTEGER NOT NULL DEFAULT 0,
  created INTEGER NOT NULL, finished INTEGER);
CREATE INDEX IF NOT EXISTS work_state ON work(state, kind, id);
CREATE TABLE IF NOT EXISTS gone(feed_id INTEGER NOT NULL REFERENCES feeds(id) ON DELETE CASCADE, guid TEXT NOT NULL, link_key TEXT NOT NULL DEFAULT '', PRIMARY KEY(feed_id, guid));
CREATE INDEX IF NOT EXISTS gone_link ON gone(link_key);");
        foreach (var column in new[] { "summary TEXT", "translation TEXT", "translation_title TEXT", "show_translated INTEGER NOT NULL DEFAULT 0", "full_tries INTEGER NOT NULL DEFAULT 0", "full_retry_at INTEGER NOT NULL DEFAULT 0" }) AddColumn(db, "entries", column);
        foreach (var column in new[] { "always_full INTEGER NOT NULL DEFAULT 0", "css TEXT NOT NULL DEFAULT ''", "paused INTEGER NOT NULL DEFAULT 0" }) AddColumn(db, "feeds", column);
        PrepareSearch(db);
    }

    // A database made by an earlier version gets what it lacks
    static void AddColumn(SqliteConnection db, string table, string definition)
    {
        var name = definition.Split(' ')[0];
        using (var command = Command(db, "SELECT 1 FROM pragma_table_info('" + table + "') WHERE name=$n", ("$n", name)))
            if (command.ExecuteScalar() != null) return;
        Execute(db, "ALTER TABLE " + table + " ADD COLUMN " + definition);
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

    static long? NullableLong(SqliteDataReader row, int column) => row.IsDBNull(column) ? null : row.GetInt64(column);
    static string NullableText(SqliteDataReader row, int column) => row.IsDBNull(column) ? null : row.GetString(column);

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
        Execute(db, "INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v", ("$k", key), ("$v", value));
    }

    // ---- folders and feeds ----

    public IReadOnlyList<ReaderFolder> Folders()
    {
        using var db = Open();
        using var command = Command(db, "SELECT id,name FROM folders ORDER BY name COLLATE NOCASE");
        using var row = command.ExecuteReader();
        var list = new List<ReaderFolder>();
        while (row.Read()) list.Add(new ReaderFolder { Id = row.GetInt64(0), Name = row.GetString(1) });
        return list;
    }

    /// <summary>The folder with this name, created if there is none. Empty for no folder.</summary>
    public long? FolderId(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return null;
        using var db = Open();
        Execute(db, "INSERT INTO folders(name) VALUES($n) ON CONFLICT(name) DO NOTHING", ("$n", name));
        using var command = Command(db, "SELECT id FROM folders WHERE name=$n", ("$n", name));
        return (long)command.ExecuteScalar();
    }

    /// <summary>False when another folder already has that name.</summary>
    public bool RenameFolder(long id, string name)
    {
        using var db = Open();
        try { Execute(db, "UPDATE folders SET name=$n WHERE id=$i", ("$n", name.Trim()), ("$i", id)); return true; }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19) { return false; } // a constraint
    }

    /// <summary>Its feeds stay, outside any folder.</summary>
    public void DeleteFolder(long id)
    {
        using var db = Open();
        Execute(db, "DELETE FROM folders WHERE id=$i", ("$i", id));
    }

    const string FeedColumns = @"f.id,f.url,f.title,f.html_url,f.folder_id,COALESCE(d.name,''),f.etag,f.last_modified,f.last_check,f.last_success,f.next_check,f.error,f.fail_count,
  (SELECT COUNT(*) FROM entries e WHERE e.feed_id=f.id AND e.read=0),(SELECT MAX(e.sort_at) FROM entries e WHERE e.feed_id=f.id),f.always_full,f.css,f.paused";

    static ReaderFeed ReadFeed(SqliteDataReader row) => new()
    {
        Id = row.GetInt64(0), Url = row.GetString(1), Title = row.GetString(2), HtmlUrl = row.GetString(3), FolderId = NullableLong(row, 4), FolderName = row.GetString(5),
        ETag = NullableText(row, 6), LastModified = NullableText(row, 7), LastCheck = NullableLong(row, 8), LastSuccess = NullableLong(row, 9), NextCheck = row.GetInt64(10),
        Error = row.GetString(11), FailCount = row.GetInt32(12), Unread = row.GetInt32(13), NewestAt = NullableLong(row, 14), AlwaysFull = row.GetInt64(15) != 0, Css = row.GetString(16), Paused = row.GetInt64(17) != 0,
    };

    public IReadOnlyList<ReaderFeed> Feeds()
    {
        using var db = Open();
        using var command = Command(db, "SELECT " + FeedColumns + " FROM feeds f LEFT JOIN folders d ON d.id=f.folder_id ORDER BY f.title COLLATE NOCASE");
        using var row = command.ExecuteReader();
        var list = new List<ReaderFeed>();
        while (row.Read()) list.Add(ReadFeed(row));
        return list;
    }

    public ReaderFeed Feed(long id)
    {
        using var db = Open();
        using var command = Command(db, "SELECT " + FeedColumns + " FROM feeds f LEFT JOIN folders d ON d.id=f.folder_id WHERE f.id=$i", ("$i", id));
        using var row = command.ExecuteReader();
        return row.Read() ? ReadFeed(row) : null;
    }

    public int FeedCount()
    {
        using var db = Open();
        using var command = Command(db, "SELECT COUNT(*) FROM feeds");
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>The new feed's id, or null when that address is already there.</summary>
    public long? AddFeed(string url, string title, string htmlUrl, long? folderId, long nextCheck)
    {
        using var db = Open();
        using var command = Command(db, "INSERT INTO feeds(url,title,html_url,folder_id,next_check) VALUES($u,$t,$h,$f,$n) ON CONFLICT(url) DO NOTHING RETURNING id",
            ("$u", url), ("$t", title ?? ""), ("$h", htmlUrl ?? ""), ("$f", folderId), ("$n", nextCheck));
        return command.ExecuteScalar() is long id ? id : null;
    }

    public void EditFeed(long id, string title, long? folderId)
    {
        using var db = Open();
        Execute(db, "UPDATE feeds SET title=$t,folder_id=$f WHERE id=$i", ("$t", title.Trim()), ("$f", folderId), ("$i", id));
    }

    /// <summary>Only what comes is changed.</summary>
    public void SetFeedOptions(long id, bool? alwaysFull, string css)
    {
        using var db = Open();
        if (alwaysFull is bool always) Execute(db, "UPDATE feeds SET always_full=$a WHERE id=$i", ("$a", always ? 1 : 0), ("$i", id));
        if (css != null) Execute(db, "UPDATE feeds SET css=$c WHERE id=$i", ("$c", css), ("$i", id));
    }

    /// <summary>Whether it is read. Back on, it is read at the next look, whenever its turn would have been.</summary>
    public void SetFeedPaused(long id, bool paused)
    {
        using var db = Open();
        if (paused) Execute(db, "UPDATE feeds SET paused=1 WHERE id=$i", ("$i", id));
        else Execute(db, "UPDATE feeds SET paused=0,next_check=0 WHERE id=$i AND paused=1", ("$i", id));
    }

    /// <summary>With its articles, favourites included.</summary>
    public void DeleteFeed(long id)
    {
        using var db = Open();
        Execute(db, "DELETE FROM feeds WHERE id=$i", ("$i", id));
    }

    public IReadOnlyList<ReaderFeed> DueFeeds(long now)
    {
        using var db = Open();
        using var command = Command(db, "SELECT " + FeedColumns + " FROM feeds f LEFT JOIN folders d ON d.id=f.folder_id WHERE f.paused=0 AND f.next_check<=$n ORDER BY f.next_check", ("$n", now));
        using var row = command.ExecuteReader();
        var list = new List<ReaderFeed>();
        while (row.Read()) list.Add(ReadFeed(row));
        return list;
    }

    public void BringForward(long? feedId, long at)
    {
        using var db = Open();
        if (feedId is long id) Execute(db, "UPDATE feeds SET next_check=$n WHERE id=$i", ("$n", at), ("$i", id));
        else Execute(db, "UPDATE feeds SET next_check=$n", ("$n", at));
    }

    /// <summary>A shorter refresh period takes effect at once: nothing waits longer than the new period.</summary>
    public void CapNextCheck(long latest)
    {
        using var db = Open();
        Execute(db, "UPDATE feeds SET next_check=$n WHERE next_check>$n AND fail_count=0", ("$n", latest));
    }

    public void FeedFailed(long id, string error, int failCount, long now, long nextCheck)
    {
        using var db = Open();
        Execute(db, "UPDATE feeds SET error=$e,fail_count=$c,last_check=$n,next_check=$x WHERE id=$i", ("$e", error), ("$c", failCount), ("$n", now), ("$x", nextCheck), ("$i", id));
    }

    public void FeedUnchanged(long id, long now, long nextCheck)
    {
        using var db = Open();
        Execute(db, "UPDATE feeds SET error='',fail_count=0,last_check=$n,last_success=$n,next_check=$x WHERE id=$i", ("$n", now), ("$x", nextCheck), ("$i", id));
    }

    /// <summary>
    /// Saves one reading of a feed. An article already here is updated without touching its marks. One whose address another article has (a blog and the site that gathers it, a feed that
    /// changed its ids) is not added: it would come up unread a second time. <paramref name="readBefore"/> marks as read what is older, so a new subscription does not bring years of backlog.
    /// </summary>
    /// <returns>How many articles are new.</returns>
    public int SaveFetch(ReaderFeed feed, FeedFetch fetch, long now, long nextCheck, long? readBefore)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        var added = 0;
        foreach (var entry in fetch.Entries)
        {
            var guid = string.IsNullOrEmpty(entry.Id) ? entry.Link ?? "" : entry.Id;
            if (guid.Length == 0) continue;
            var key = ReaderLinks.Key(entry.Link);
            var published = entry.Published?.ToUnixTimeMilliseconds();

            using (var update = Command(db, "UPDATE entries SET title=$t,author=$a,content=$c,link=$l,link_key=$k WHERE feed_id=$f AND guid=$g",
                ("$t", entry.Title ?? ""), ("$a", entry.Author ?? ""), ("$c", entry.ContentHtml ?? ""), ("$l", entry.Link ?? ""), ("$k", key), ("$f", feed.Id), ("$g", guid)))
            {
                update.Transaction = transaction;
                if (update.ExecuteNonQuery() > 0) continue;
            }
            if (key.Length > 0)
            {
                using var same = Command(db, "SELECT 1 FROM entries WHERE link_key=$k LIMIT 1", ("$k", key));
                same.Transaction = transaction;
                if (same.ExecuteScalar() != null) continue;
            }
            // Deleted by the clean-up: a feed that still lists it must not bring it back unread
            using (var deleted = Command(db, "SELECT 1 FROM gone WHERE (feed_id=$f AND guid=$g) OR ($k<>'' AND link_key=$k) LIMIT 1", ("$f", feed.Id), ("$g", guid), ("$k", key)))
            {
                deleted.Transaction = transaction;
                if (deleted.ExecuteScalar() != null) continue;
            }
            var sortAt = published is long at && at < now ? at : now; // a date in the future must not hide it at the end of the list
            var read = readBefore is long limit && sortAt < limit ? 1 : 0;
            using var insert = Command(db, "INSERT INTO entries(feed_id,guid,link,link_key,title,author,published,sort_at,content,read) VALUES($f,$g,$l,$k,$t,$a,$p,$s,$c,$r)",
                ("$f", feed.Id), ("$g", guid), ("$l", entry.Link ?? ""), ("$k", key), ("$t", entry.Title ?? ""), ("$a", entry.Author ?? ""), ("$p", published), ("$s", sortAt), ("$c", entry.ContentHtml ?? ""), ("$r", read));
            insert.Transaction = transaction;
            insert.ExecuteNonQuery();
            added++;
        }
        using (var done = Command(db, "UPDATE feeds SET etag=$e,last_modified=$m,last_check=$n,last_success=$n,next_check=$x,error='',fail_count=0,title=CASE WHEN title='' THEN $t ELSE title END WHERE id=$i",
            ("$e", fetch.ETag), ("$m", fetch.LastModified), ("$n", now), ("$x", nextCheck), ("$t", fetch.Title ?? ""), ("$i", feed.Id)))
        {
            done.Transaction = transaction;
            done.ExecuteNonQuery();
        }
        transaction.Commit();
        return added;
    }

    // ---- articles ----

    const string EntryColumns = "e.id,e.feed_id,f.title,f.url,e.title,e.link,e.author,e.published,e.sort_at,e.read,e.favorite,e.css,f.css,f.always_full";

    static ReaderEntry ReadEntry(SqliteDataReader row) => new()
    {
        Id = row.GetInt64(0), FeedId = row.GetInt64(1), FeedTitle = row.GetString(2), FeedUrl = row.GetString(3), Title = row.GetString(4), Link = row.GetString(5), Author = row.GetString(6),
        Published = NullableLong(row, 7), SortAt = row.GetInt64(8), Read = row.GetInt64(9) != 0, Favorite = row.GetInt64(10) != 0, Css = row.GetString(11), FeedCss = row.GetString(12), AlwaysFull = row.GetInt64(13) != 0,
    };

    static string Filter(ReaderQuery query, SqliteCommand command)
    {
        var where = new List<string>();
        if (query.View == "unread") where.Add("e.read=0");
        else if (query.View == "favorites") where.Add("e.favorite=1");
        if (query.FeedId is long feed) { where.Add("e.feed_id=$feed"); command.Parameters.AddWithValue("$feed", feed); }
        if (query.FolderId is long folder)
        {
            if (folder == 0) where.Add("f.folder_id IS NULL");
            else { where.Add("f.folder_id=$folder"); command.Parameters.AddWithValue("$folder", folder); }
        }
        if (query.Match != null) { where.Add("e.id IN (SELECT rowid FROM entry_text WHERE entry_text MATCH $match)"); command.Parameters.AddWithValue("$match", query.Match); }
        return where.Count == 0 ? "" : " WHERE " + string.Join(" AND ", where);
    }

    public (IReadOnlyList<ReaderEntry> Entries, int Total) Entries(ReaderQuery query)
    {
        using var db = Open();
        int total;
        using (var count = db.CreateCommand())
        {
            count.CommandText = "SELECT COUNT(*) FROM entries e JOIN feeds f ON f.id=e.feed_id" + Filter(query, count);
            total = Convert.ToInt32(count.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        using var command = db.CreateCommand();
        var filter = Filter(query, command);
        if (query.After is { } after)
        {
            var op = query.Descending ? "<" : ">";
            filter += (filter.Length == 0 ? " WHERE " : " AND ") + "(e.sort_at " + op + " $at OR (e.sort_at=$at AND e.id " + op + " $id))";
            command.Parameters.AddWithValue("$at", after.SortAt);
            command.Parameters.AddWithValue("$id", after.Id);
        }
        var direction = query.Descending ? "DESC" : "ASC";
        command.CommandText = "SELECT " + EntryColumns + " FROM entries e JOIN feeds f ON f.id=e.feed_id" + filter + " ORDER BY e.sort_at " + direction + ",e.id " + direction + " LIMIT $max";
        command.Parameters.AddWithValue("$max", query.Max);
        using var row = command.ExecuteReader();
        var list = new List<ReaderEntry>();
        while (row.Read()) list.Add(ReadEntry(row));
        return (list, total);
    }

    // ---- searching by words ----

    readonly object _searchGate = new();

    /// <summary>
    /// The text of every article, without its markup, for FTS5 (no accents, no capitals). Triggers only note which articles changed (search_dirty), because taking the markup away is not
    /// work for SQL; <see cref="IndexForSearch"/> does it later. A database from before this is noted whole, once.
    /// </summary>
    static void PrepareSearch(SqliteConnection db)
    {
        bool known;
        using (var command = Command(db, "SELECT 1 FROM sqlite_master WHERE name='entry_text'")) known = command.ExecuteScalar() != null;
        if (known) return;
        Execute(db, @"
BEGIN IMMEDIATE;
CREATE VIRTUAL TABLE IF NOT EXISTS entry_text USING fts5(title, feed, body, tokenize='unicode61 remove_diacritics 2');
CREATE TABLE IF NOT EXISTS search_dirty(id INTEGER PRIMARY KEY);
CREATE TRIGGER IF NOT EXISTS entries_search_new AFTER INSERT ON entries BEGIN INSERT OR IGNORE INTO search_dirty(id) VALUES(new.id); END;
CREATE TRIGGER IF NOT EXISTS entries_search_changed AFTER UPDATE OF title,content,full_content,summary,translation,translation_title ON entries
  WHEN old.title IS NOT new.title OR old.content IS NOT new.content OR old.full_content IS NOT new.full_content OR old.summary IS NOT new.summary
    OR old.translation IS NOT new.translation OR old.translation_title IS NOT new.translation_title
  BEGIN INSERT OR IGNORE INTO search_dirty(id) VALUES(new.id); END;
CREATE TRIGGER IF NOT EXISTS entries_search_gone AFTER DELETE ON entries BEGIN DELETE FROM search_dirty WHERE id=old.id; DELETE FROM entry_text WHERE rowid=old.id; END;
CREATE TRIGGER IF NOT EXISTS feeds_search_renamed AFTER UPDATE OF title ON feeds WHEN old.title IS NOT new.title
  BEGIN INSERT OR IGNORE INTO search_dirty(id) SELECT id FROM entries WHERE feed_id=new.id; END;
INSERT OR IGNORE INTO search_dirty(id) SELECT id FROM entries;
COMMIT;");
    }

    /// <summary>Puts up to <paramref name="max"/> changed articles in the search, the newest first. Returns how many are still waiting.</summary>
    public int IndexForSearch(int max)
    {
        lock (_searchGate)
        {
            using var db = Open();
            using var transaction = db.BeginTransaction(); // an article changed meanwhile is noted again after this
            var batch = new List<(long Id, string Title, string Feed, string Body)>();
            using (var command = Command(db, @"SELECT d.id,e.title,f.title,e.content,e.full_content,e.summary,e.translation_title,e.translation
FROM search_dirty d JOIN entries e ON e.id=d.id JOIN feeds f ON f.id=e.feed_id ORDER BY e.sort_at DESC LIMIT $max", ("$max", max)))
            {
                command.Transaction = transaction;
                using var row = command.ExecuteReader();
                while (row.Read())
                {
                    // Both the whole article (or the words of a video) and what the feed brought: the description of a video is not in its words
                    var body = FeedSummaryPrompt.ToPlainText(row.GetString(3)) + "\n" + FeedSummaryPrompt.ToPlainText(NullableText(row, 4) ?? "") + "\n" + NullableText(row, 5) + "\n" + NullableText(row, 6) + "\n" +
                               FeedSummaryPrompt.ToPlainText(NullableText(row, 7) ?? "");
                    batch.Add((row.GetInt64(0), row.GetString(1), row.GetString(2), body));
                }
            }
            void Run(string sql, params (string, object)[] values)
            {
                using var command = Command(db, sql, values);
                command.Transaction = transaction;
                command.ExecuteNonQuery();
            }
            foreach (var (id, title, feed, body) in batch)
            {
                Run("DELETE FROM entry_text WHERE rowid=$i", ("$i", id));
                Run("INSERT INTO entry_text(rowid,title,feed,body) VALUES($i,$t,$f,$b)", ("$i", id), ("$t", title), ("$f", feed), ("$b", body));
                Run("DELETE FROM search_dirty WHERE id=$i", ("$i", id));
            }
            int left;
            using (var count = Command(db, "SELECT COUNT(*) FROM search_dirty"))
            {
                count.Transaction = transaction;
                left = Convert.ToInt32(count.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            transaction.Commit();
            return left;
        }
    }

    /// <summary>A piece of each article around the words found, marked with U+0001 and U+0002 as the search of documents does.</summary>
    public Dictionary<long, string> SearchSnippets(string match, IEnumerable<long> ids)
    {
        var list = new Dictionary<long, string>();
        var wanted = string.Join(",", ids.Select(i => i.ToString(CultureInfo.InvariantCulture)));
        if (wanted.Length == 0) return list;
        using var db = Open();
        using var command = Command(db, "SELECT rowid,snippet(entry_text,2,char(1),char(2),'…',24) FROM entry_text WHERE entry_text MATCH $m AND rowid IN (" + wanted + ")", ("$m", match));
        using var row = command.ExecuteReader();
        while (row.Read()) list[row.GetInt64(0)] = row.GetString(1);
        return list;
    }

    public ReaderEntry Entry(long id)
    {
        using var db = Open();
        using var command = Command(db, "SELECT " + EntryColumns + ",e.content,e.full_content,e.summary,e.translation,e.translation_title,e.show_translated,e.full_tries FROM entries e JOIN feeds f ON f.id=e.feed_id WHERE e.id=$i", ("$i", id));
        using var row = command.ExecuteReader();
        if (!row.Read()) return null;
        var entry = ReadEntry(row);
        entry.Content = row.GetString(14);
        entry.FullContent = NullableText(row, 15);
        entry.Summary = NullableText(row, 16);
        entry.Translation = NullableText(row, 17);
        entry.TranslationTitle = NullableText(row, 18);
        entry.ShowTranslated = row.GetInt64(19) != 0;
        entry.FullTries = row.GetInt32(20);
        return entry;
    }

    public void MarkRead(IEnumerable<long> ids, bool read)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var command = Command(db, "UPDATE entries SET read=$r WHERE id=$i", ("$r", read ? 1 : 0), ("$i", 0L));
        command.Transaction = transaction;
        foreach (var id in ids) { command.Parameters["$i"].Value = id; command.ExecuteNonQuery(); }
        transaction.Commit();
    }

    /// <summary>Marks read what the list shows, up to the newest article it had: what arrived after the list was opened stays unread.</summary>
    public int MarkAllRead(ReaderQuery query, long upTo)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        var filter = Filter(query, command);
        command.CommandText = "UPDATE entries SET read=1 WHERE read=0 AND sort_at<=$upTo AND id IN (SELECT e.id FROM entries e JOIN feeds f ON f.id=e.feed_id" + filter + ")";
        command.Parameters.AddWithValue("$upTo", upTo);
        return command.ExecuteNonQuery();
    }

    public void SetFavorite(long id, bool favorite)
    {
        using var db = Open();
        Execute(db, "UPDATE entries SET favorite=$f WHERE id=$i", ("$f", favorite ? 1 : 0), ("$i", id));
    }

    public void SetCss(long id, string css)
    {
        using var db = Open();
        Execute(db, "UPDATE entries SET css=$c WHERE id=$i", ("$c", css ?? ""), ("$i", id));
    }

    /// <summary>The translation was of the other text, so it goes.</summary>
    public void SetFullContent(long id, string html)
    {
        using var db = Open();
        Execute(db, "UPDATE entries SET full_content=$c,translation=NULL,translation_title=NULL,show_translated=0 WHERE id=$i", ("$c", html), ("$i", id));
    }

    /// <summary>
    /// The next unread article of a feed that wants them whole. Not one with a translation, done or on its way: the translation is of the text it has now, and a download would take it away.
    /// </summary>
    public ReaderEntry NextAutoFull(long now)
    {
        using var db = Open();
        using var command = Command(db, "SELECT " + EntryColumns + @" FROM entries e JOIN feeds f ON f.id=e.feed_id WHERE f.always_full=1 AND f.paused=0 AND e.read=0 AND e.full_content IS NULL AND e.translation IS NULL
  AND e.full_tries<$m AND e.full_retry_at<=$n AND e.link<>'' AND f.url NOT LIKE '%youtube.com/feeds/%'
  AND NOT EXISTS(SELECT 1 FROM work w WHERE w.entry_id=e.id AND w.kind='translate' AND w.state IN ('pending','running')) ORDER BY e.sort_at,e.id LIMIT 1", ("$m", MaxFullTries), ("$n", now));
        using var row = command.ExecuteReader();
        return row.Read() ? ReadEntry(row) : null;
    }

    /// <summary>Unlike <see cref="SetFullContent"/>, it never takes anything away: a translation that arrived during the download stays, without this text.</summary>
    public bool SaveAutoFull(long id, string html)
    {
        using var db = Open();
        using var command = Command(db, "UPDATE entries SET full_content=$c WHERE id=$i AND full_content IS NULL AND translation IS NULL", ("$c", html), ("$i", id));
        return command.ExecuteNonQuery() > 0;
    }

    public void AutoFullFailed(long id, long retryAt)
    {
        using var db = Open();
        Execute(db, "UPDATE entries SET full_tries=full_tries+1,full_retry_at=$r WHERE id=$i", ("$r", retryAt), ("$i", id));
    }

    /// <summary>The reader went back to what the feed brings in this article: it stays that way.</summary>
    public void StopAutoFull(long id)
    {
        using var db = Open();
        Execute(db, "UPDATE entries SET full_tries=$m WHERE id=$i", ("$m", MaxFullTries), ("$i", id));
    }

    public void SetSummary(long id, string markdown)
    {
        using var db = Open();
        Execute(db, "UPDATE entries SET summary=$s WHERE id=$i", ("$s", markdown), ("$i", id));
    }

    public void SetTranslation(long id, string title, string html)
    {
        using var db = Open();
        Execute(db, "UPDATE entries SET translation=$h,translation_title=$t,show_translated=1 WHERE id=$i", ("$h", html), ("$t", title), ("$i", id));
    }

    public void SetShowTranslated(long id, bool show)
    {
        using var db = Open();
        Execute(db, "UPDATE entries SET show_translated=$s WHERE id=$i AND translation IS NOT NULL", ("$s", show ? 1 : 0), ("$i", id));
    }

    // ---- for the index of meaning of «Preguntar» ----

    /// <summary>
    /// The articles that go into it (all, or the favorites only), newest first, with what changes when their text changes: the length of what the feed brought and of what
    /// was downloaded or transcribed. Reading their text is left for the ones that changed.
    /// </summary>
    public List<(long Id, string Title, string Feed, string Signature)> SemanticArticles(bool favoritesOnly)
    {
        using var db = Open();
        using var command = Command(db, @"SELECT e.id,e.title,f.title,length(e.content)||':'||COALESCE(length(e.full_content),-1)||':'||e.favorite FROM entries e JOIN feeds f ON f.id=e.feed_id
WHERE $fav=0 OR e.favorite=1 ORDER BY e.sort_at DESC,e.id DESC", ("$fav", favoritesOnly ? 1 : 0));
        using var row = command.ExecuteReader();
        var list = new List<(long, string, string, string)>();
        while (row.Read()) list.Add((row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetString(3)));
        return list;
    }

    // ---- what was asked for the articles ----

    const string WorkColumns = "w.id,w.entry_id,COALESCE(e.title,''),w.kind,w.state,w.css,w.translated,w.attempts,w.error,w.result";

    static WorkItem ReadWork(SqliteDataReader row) => new()
    {
        Id = row.GetInt64(0), EntryId = row.GetInt64(1), EntryTitle = row.GetString(2), Kind = row.GetString(3), State = row.GetString(4), Css = row.GetString(5),
        Translated = row.GetInt64(6) != 0, Attempts = row.GetInt32(7), Error = row.GetString(8), Result = row.GetString(9),
    };

    /// <summary>Not a second one while the same thing is on its way. What already ended can be asked again.</summary>
    public void AddWork(long entryId, string kind, string css, bool translated, long now)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using (var same = Command(db, "SELECT 1 FROM work WHERE entry_id=$e AND kind=$k AND state IN ('pending','running')", ("$e", entryId), ("$k", kind)))
        {
            same.Transaction = transaction;
            if (same.ExecuteScalar() != null) return;
        }
        using (var insert = Command(db, "INSERT INTO work(entry_id,kind,css,translated,created) VALUES($e,$k,$c,$t,$n)", ("$e", entryId), ("$k", kind), ("$c", css ?? ""), ("$t", translated ? 1 : 0), ("$n", now)))
        {
            insert.Transaction = transaction;
            insert.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public bool ActiveWork(long entryId, string kind)
    {
        using var db = Open();
        using var command = Command(db, "SELECT 1 FROM work WHERE entry_id=$e AND kind=$k AND state IN ('pending','running')", ("$e", entryId), ("$k", kind));
        return command.ExecuteScalar() != null;
    }

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>The oldest waiting of these kinds, whose time has come.</summary>
    public WorkItem NextWork(params string[] kinds)
    {
        using var db = Open();
        using var command = Command(db, "SELECT " + WorkColumns + " FROM work w LEFT JOIN entries e ON e.id=w.entry_id WHERE w.state='pending' AND w.not_before<=$n AND w.kind IN ($a,$b) ORDER BY w.id LIMIT 1",
            ("$n", Now), ("$a", kinds[0]), ("$b", kinds[kinds.Length - 1]));
        using var row = command.ExecuteReader();
        return row.Read() ? ReadWork(row) : null;
    }

    /// <summary>The oldest PDF that can be made now: one that must carry a translation still on its way lets the others pass.</summary>
    public WorkItem NextPdf()
    {
        using var db = Open();
        using var command = Command(db, "SELECT " + WorkColumns + @" FROM work w LEFT JOIN entries e ON e.id=w.entry_id WHERE w.state='pending' AND w.not_before<=$n AND w.kind='pdf'
  AND NOT (w.translated=1 AND e.translation IS NULL AND EXISTS(SELECT 1 FROM work t WHERE t.entry_id=w.entry_id AND t.kind='translate' AND t.state IN ('pending','running'))) ORDER BY w.id LIMIT 1", ("$n", Now));
        using var row = command.ExecuteReader();
        return row.Read() ? ReadWork(row) : null;
    }

    public void StartWork(long id)
    {
        using var db = Open();
        Execute(db, "UPDATE work SET state='running' WHERE id=$i", ("$i", id));
    }

    public void FinishWork(long id, string result)
    {
        using var db = Open();
        Execute(db, "UPDATE work SET state='done',result=$r,error='',finished=$n WHERE id=$i", ("$r", result ?? ""), ("$n", Now), ("$i", id));
    }

    /// <summary>It failed, and may be something passing: it goes back to wait a few minutes.</summary>
    public void PostponeWork(long id, int attempts, string error)
    {
        using var db = Open();
        Execute(db, "UPDATE work SET state='pending',attempts=$a,error=$e,not_before=$b WHERE id=$i", ("$a", attempts), ("$e", error), ("$b", Now + (long)TimeSpan.FromMinutes(5).TotalMilliseconds), ("$i", id));
    }

    public void FailWork(long id, int attempts, string error)
    {
        using var db = Open();
        Execute(db, "UPDATE work SET state='failed',attempts=$a,error=$e,finished=$n WHERE id=$i", ("$a", attempts), ("$e", error), ("$n", Now), ("$i", id));
    }

    public void RetryWork(long id)
    {
        using var db = Open();
        Execute(db, "UPDATE work SET state='pending',attempts=0,error='',not_before=0,finished=NULL WHERE id=$i AND state<>'done'", ("$i", id));
    }

    /// <summary>A job that is running ends on its own: only what waits or has ended can go.</summary>
    public void ForgetWork(long id)
    {
        using var db = Open();
        Execute(db, "DELETE FROM work WHERE id=$i AND state<>'running'", ("$i", id));
    }

    /// <summary>Everything but what is running, including what waits; how many went.</summary>
    public int ForgetAllWork()
    {
        using var db = Open();
        using var command = Command(db, "DELETE FROM work WHERE state<>'running'");
        return command.ExecuteNonQuery();
    }

    public void RestartInterruptedWork()
    {
        using var db = Open();
        Execute(db, "UPDATE work SET state='pending' WHERE state='running'");
        Execute(db, "DELETE FROM work WHERE state='done' AND finished<$old", ("$old", Now - (long)TimeSpan.FromDays(30).TotalMilliseconds));
    }

    /// <summary>What is on its way first, then what ended, most recent first.</summary>
    public IReadOnlyList<WorkItem> Works(int max)
    {
        using var db = Open();
        using var command = Command(db, "SELECT " + WorkColumns + " FROM work w LEFT JOIN entries e ON e.id=w.entry_id ORDER BY w.state IN ('pending','running') DESC, w.state='failed' DESC, COALESCE(w.finished,w.id) DESC LIMIT $m", ("$m", max));
        using var row = command.ExecuteReader();
        var list = new List<WorkItem>();
        while (row.Read()) list.Add(ReadWork(row));
        return list;
    }

    /// <summary>The last of each kind for an article.</summary>
    public IReadOnlyList<WorkItem> WorkOf(long entryId)
    {
        using var db = Open();
        using var command = Command(db, "SELECT " + WorkColumns + " FROM work w LEFT JOIN entries e ON e.id=w.entry_id WHERE w.entry_id=$e AND w.id IN (SELECT MAX(id) FROM work WHERE entry_id=$e GROUP BY kind)", ("$e", entryId));
        using var row = command.ExecuteReader();
        var list = new List<WorkItem>();
        while (row.Read()) list.Add(ReadWork(row));
        return list;
    }

    public int ActiveWorkCount()
    {
        using var db = Open();
        using var command = Command(db, "SELECT COUNT(*) FROM work WHERE state IN ('pending','running')");
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    // ---- the clean-up ----

    const string Removable = "e.read=1 AND e.favorite=0 AND e.sort_at<$c AND NOT EXISTS(SELECT 1 FROM work w WHERE w.entry_id=e.id AND w.state IN ('pending','running'))";

    /// <summary>How many articles a clean-up would delete: read, not favourites, nothing on its way for them, and older than that.</summary>
    public int CountRemovable(long before)
    {
        using var db = Open();
        using var command = Command(db, "SELECT COUNT(*) FROM entries e WHERE " + Removable, ("$c", before));
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Deletes them, and remembers which they were so a feed that still lists them does not bring them back.</summary>
    public int DeleteRemovable(long before)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using (var remember = Command(db, "INSERT OR IGNORE INTO gone(feed_id,guid,link_key) SELECT e.feed_id,e.guid,e.link_key FROM entries e WHERE " + Removable, ("$c", before)))
        {
            remember.Transaction = transaction;
            remember.ExecuteNonQuery();
        }
        using var delete = Command(db, "DELETE FROM entries WHERE id IN (SELECT e.id FROM entries e WHERE " + Removable + ")", ("$c", before));
        delete.Transaction = transaction;
        var deleted = delete.ExecuteNonQuery();
        transaction.Commit();
        return deleted;
    }

    /// <summary>Gives the freed space back to the disk. Without it the file keeps its size and reuses the space.</summary>
    public void Compact()
    {
        using var db = Open();
        Execute(db, "PRAGMA wal_checkpoint(TRUNCATE)");
        Execute(db, "VACUUM");
    }

    public int EntryCount()
    {
        using var db = Open();
        using var command = Command(db, "SELECT COUNT(*) FROM entries");
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public (int Unread, int Favorites) Counts()
    {
        using var db = Open();
        using var command = Command(db, "SELECT (SELECT COUNT(*) FROM entries WHERE read=0),(SELECT COUNT(*) FROM entries WHERE favorite=1)");
        using var row = command.ExecuteReader();
        row.Read();
        return (row.GetInt32(0), row.GetInt32(1));
    }
}

/// <summary>The address of an article as a key, so the same article reached with small differences counts as one.</summary>
static class ReaderLinks
{
    static readonly string[] TrackingPrefixes = { "utm_", "fbclid", "gclid", "mc_cid", "mc_eid" };

    public static string Key(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return "";
        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host.Substring(4);
        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => !TrackingPrefixes.Any(prefix => part.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
        var rest = string.Join("&", query);
        return host + uri.AbsolutePath.TrimEnd('/') + (rest.Length > 0 ? "?" + rest : "");
    }
}
