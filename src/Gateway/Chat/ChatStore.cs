using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using PcRemote.Core;

namespace PcRemote.Gateway;

public sealed record ChatHead([property: JsonPropertyName("id")] string Id, [property: JsonPropertyName("title")] string Title, [property: JsonPropertyName("updated")] DateTimeOffset Updated);
/// <param name="Who">you, ai, or did (something that was carried out).</param>
/// <param name="Data">For did: the action and its result, as the model saw it. It stays on the PC and is not sent to the phone.</param>
public sealed record ChatLine([property: JsonPropertyName("n")] long N, [property: JsonPropertyName("who")] string Who, [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("at")] DateTimeOffset At, [property: JsonPropertyName("brain")] string? Brain, [property: JsonIgnore] string? Data = null)
{
    /// <summary>For ai: what the check of the answer found, with the lines out of the files that hold its numbers.</summary>
    [JsonPropertyName("proof")] public System.Text.Json.Nodes.JsonNode? Proof { get; init; }
    /// <summary>Tells the phone that this step can be taken back.</summary>
    [JsonPropertyName("undo")] public bool CanUndo => UndoId is not null;
    [JsonPropertyName("picture")] public string? Picture => Data is not null && System.Text.Json.Nodes.JsonNode.Parse(Data) is System.Text.Json.Nodes.JsonObject d ? d["picture"]?.GetValue<string>() : null;
    /// <summary>The name of a file that was handed over to the phone. Where it lies is not told.</summary>
    [JsonPropertyName("give")] public string? Give => GivenPath?.Split('/', '\\')[^1];
    [JsonIgnore] public string? GivenPath => Data is not null && System.Text.Json.Nodes.JsonNode.Parse(Data) is System.Text.Json.Nodes.JsonObject d ? d["give"]?.GetValue<string>() : null;
    /// <summary>Tells the phone that this step can become a button.</summary>
    [JsonPropertyName("save")] public bool CanSave => Data is not null && System.Text.Json.Nodes.JsonNode.Parse(Data) is System.Text.Json.Nodes.JsonObject d && d["call"] is not null && ToolBook.Find(d["tool"]?.GetValue<string>()) is { Box: not "own" } t && t.Name != "undo" && (t.Level > 0 || t.In("pc")) && d["result"]?.GetValue<string>().StartsWith("Not done", StringComparison.Ordinal) != true;
    [JsonIgnore] public string? UndoId => Data is not null && System.Text.Json.Nodes.JsonNode.Parse(Data) is System.Text.Json.Nodes.JsonObject d && d["undone"] is null ? d["undo"]?.GetValue<string>() : null;
}

/// <summary>The conversations, in one small database in the private folder. Deleting one really overwrites it.</summary>
public sealed class ChatStore : IDisposable
{
    private readonly Lock _gate = new();
    private readonly SqliteConnection _db;
    private readonly TimeProvider _time;

    public ChatStore(AppPaths paths, TimeProvider time, ILogger<ChatStore> logger)
    {
        _time = time;
        try { _db = Open(paths.Chats); }
        catch (SqliteException e) when (e.SqliteErrorCode is 11 or 26)
        {
            // A damaged file is kept beside the new one, so that nothing is thrown away and the app still works.
            logger.LogError(e, "The conversations file is damaged. It is set aside and a new one is started.");
            SqliteConnection.ClearAllPools();
            foreach (var end in new[] { "-wal", "-shm" }) File.Delete(paths.Chats + end);
            File.Move(paths.Chats, $"{paths.Chats}.damaged-{time.GetUtcNow():yyyyMMdd-HHmmss}", overwrite: true);
            _db = Open(paths.Chats);
        }
        // A question that was being answered when the program ended gets an honest last word, else it would look as if it is still being worked on.
        Run("""
            INSERT INTO lines(chat,who,text,at) SELECT chat,'ai',$a,$b FROM lines l WHERE who<>'ai' AND n=(SELECT MAX(n) FROM lines m WHERE m.chat=l.chat)
            """, Unanswered, Text(time.GetUtcNow()));
    }

    public const string Unanswered = "(The program on the PC ended before this was answered. Ask again.)";

    private static SqliteConnection Open(string file)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        try
        {
            db.Open();
            using var c = db.CreateCommand();
            c.CommandText = """
                PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA secure_delete=ON; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=3000;
                CREATE TABLE IF NOT EXISTS chats(id TEXT PRIMARY KEY, title TEXT NOT NULL, updated TEXT NOT NULL) STRICT;
                CREATE TABLE IF NOT EXISTS lines(n INTEGER PRIMARY KEY AUTOINCREMENT, chat TEXT NOT NULL REFERENCES chats(id) ON DELETE CASCADE, who TEXT NOT NULL, text TEXT NOT NULL, at TEXT NOT NULL, brain TEXT, data TEXT) STRICT;
                CREATE INDEX IF NOT EXISTS lines_chat ON lines(chat, n);
                """;
            c.ExecuteNonQuery();
            using var check = db.CreateCommand();
            check.CommandText = "PRAGMA quick_check(1)";
            if (check.ExecuteScalar() as string != "ok") throw new SqliteException("The database is damaged.", 11);
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    public ChatHead Create()
    {
        var head = new ChatHead(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)), "New chat", _time.GetUtcNow());
        Run("INSERT INTO chats(id,title,updated) VALUES($a,$b,$c)", head.Id, head.Title, Text(head.Updated));
        return head;
    }

    public IReadOnlyList<ChatHead> List() =>
        Read("SELECT id,title,updated FROM chats ORDER BY updated DESC LIMIT 200", r => new ChatHead(r.GetString(0), r.GetString(1), Date(r.GetString(2))));

    public bool Exists(string chat) => Read("SELECT 1 FROM chats WHERE id=$a", _ => 1, chat).Count == 1;

    /// <summary>What he wrote lately, the newest first, in all chats.</summary>
    public IReadOnlyList<string> Said(int most) => Read("SELECT text FROM lines WHERE who='you' ORDER BY n DESC LIMIT $a", r => r.GetString(0), most);

    /// <summary>The newest lines, oldest of them first.</summary>
    public IReadOnlyList<ChatLine> Lines(string chat, int last = 400) =>
        Read("SELECT n,who,text,at,brain,data FROM (SELECT * FROM lines WHERE chat=$a ORDER BY n DESC LIMIT $b) ORDER BY n",
            r =>
            {
                var (who, data) = (r.GetString(1), r.IsDBNull(5) ? null : r.GetString(5));
                return new ChatLine(r.GetInt64(0), who, r.GetString(2), Date(r.GetString(3)), r.IsDBNull(4) ? null : r.GetString(4), who == "ai" ? null : data) { Proof = who == "ai" && data is not null ? System.Text.Json.Nodes.JsonNode.Parse(data) : null };
            }, chat, last);

    public long Add(string chat, string who, string text, string? brain = null, string? data = null)
    {
        lock (_gate)
        {
            using var t = _db.BeginTransaction();
            Run("INSERT INTO lines(chat,who,text,at,brain,data) VALUES($a,$b,$c,$d,$e,$f)", chat, who, text, Text(_time.GetUtcNow()), brain, data);
            var n = Read("SELECT last_insert_rowid()", r => r.GetInt64(0))[0];
            // The first thing you ask becomes the name of the chat.
            if (who == "you") Run("UPDATE chats SET title=$b WHERE id=$a AND title='New chat'", chat, text.ReplaceLineEndings(" ") is { Length: > 60 } s ? s[..60].TrimEnd() + "…" : text.ReplaceLineEndings(" "));
            Run("UPDATE chats SET updated=$b WHERE id=$a", chat, Text(_time.GetUtcNow()));
            t.Commit();
            return n;
        }
    }

    public ChatLine? Line(string chat, long n) => Lines(chat, int.MaxValue).FirstOrDefault(l => l.N == n);
    public void Change(string chat, long n, string text, string data) => Run("UPDATE lines SET text=$c, data=$d WHERE chat=$a AND n=$b", chat, n, text, data);

    public bool Delete(string chat) => Run("DELETE FROM chats WHERE id=$a", chat) > 0;

    private int Run(string sql, params object?[] values)
    {
        lock (_gate) { using var c = Command(sql, values); return c.ExecuteNonQuery(); }
    }

    private List<T> Read<T>(string sql, Func<SqliteDataReader, T> row, params object?[] values)
    {
        lock (_gate)
        {
            using var c = Command(sql, values);
            using var r = c.ExecuteReader();
            var list = new List<T>();
            while (r.Read()) list.Add(row(r));
            return list;
        }
    }

    private SqliteCommand Command(string sql, object?[] values)
    {
        var c = _db.CreateCommand();
#pragma warning disable CA2100 // Every text here is a constant of this file. What comes from outside only travels as a value.
        c.CommandText = sql;
#pragma warning restore CA2100
        for (var i = 0; i < values.Length; i++) c.Parameters.AddWithValue("$" + (char)('a' + i), values[i] ?? DBNull.Value);
        return c;
    }

    private static string Text(DateTimeOffset t) => t.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset Date(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
    public void Dispose() { lock (_gate) _db.Dispose(); }
}
