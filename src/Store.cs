using Microsoft.Data.Sqlite;
using System.Text.Json;

public sealed class RevisionConflict() : InvalidOperationException("Revision überholt. Ansicht aktualisieren.");

// Each operation opens its own connection. A revision comparison commits all fields of
// the aggregate together, including the outbox and the path actually traversed.
public sealed class Store
{
    private readonly string connection;
    public Store(string folder)
    {
        Directory.CreateDirectory(folder);
        connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "runs.db"), Pooling = false }.ToString();
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS runs(id TEXT PRIMARY KEY, rev INTEGER NOT NULL, snapshot TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS transitions(
                run TEXT NOT NULL, revision INTEGER NOT NULL, block TEXT NOT NULL,
                attempt TEXT, phase TEXT NOT NULL, status TEXT NOT NULL,
                session TEXT, turn TEXT, worktree TEXT, reason TEXT,
                PRIMARY KEY(run,revision));
            CREATE INDEX IF NOT EXISTS transitions_attempt ON transitions(attempt,session);
            """;
        cmd.ExecuteNonQuery();
    }
    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connection);
        db.Open();
        return db;
    }
    public Run[] List(string? id = null)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT snapshot FROM runs WHERE $id IS NULL OR id=$id ORDER BY rowid DESC";
        cmd.Parameters.AddWithValue("$id", (object?)id ?? DBNull.Value);
        using var rows = cmd.ExecuteReader();
        var runs = new List<Run>();
        while (rows.Read()) runs.Add(JsonSerializer.Deserialize<Run>(rows.GetString(0), Run.Json)!);
        return runs.ToArray();
    }
    public Run? FindDecisionAttempt(string attempt,string session)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT snapshot FROM runs WHERE id IN
                (SELECT run FROM transitions WHERE attempt=$attempt AND session=$session)
                OR json_extract(snapshot,'$.attempt')=$attempt
            """;
        cmd.Parameters.AddWithValue("$attempt",attempt);
        cmd.Parameters.AddWithValue("$session",session);
        return cmd.ExecuteScalar() is string json ? JsonSerializer.Deserialize<Run>(json,Run.Json) : null;
    }
    public Run Read(string id) => List(id).Single();
    public void Write(Run r)
    {
        int expected = r.Revision++;
        using var db = Open();
        using var cmd = db.CreateCommand();
        using var tx = db.BeginTransaction();
        cmd.Transaction = tx;
        cmd.CommandText = expected == 0 ? "INSERT INTO runs VALUES ($id,$rev,$body)" :
            "UPDATE runs SET rev=$rev,snapshot=$body WHERE id=$id AND rev=$old";
        cmd.Parameters.AddWithValue("$id", r.Id);
        cmd.Parameters.AddWithValue("$old", expected);
        cmd.Parameters.AddWithValue("$rev", r.Revision);
        cmd.Parameters.AddWithValue("$body", JsonSerializer.Serialize(r,Run.Json));
        if (cmd.ExecuteNonQuery() != 1) throw new RevisionConflict();
        cmd.Parameters.Clear();
        cmd.CommandText = "INSERT INTO transitions VALUES($id,$rev,$block,$attempt,$phase,$status,$session,$turn,$tree,$reason)";
        cmd.Parameters.AddWithValue("$id",r.Id);
        cmd.Parameters.AddWithValue("$rev",r.Revision);
        cmd.Parameters.AddWithValue("$block",r.Node);
        cmd.Parameters.AddWithValue("$attempt",r.Attempt);
        cmd.Parameters.AddWithValue("$phase",r.Phase);
        cmd.Parameters.AddWithValue("$status",r.Status);
        cmd.Parameters.AddWithValue("$session",(object?)r.Actor?.Session ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$turn",(object?)r.Turn ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$tree",(object?)r.Worktree ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$reason",(object?)r.Reason ?? DBNull.Value);
        cmd.ExecuteNonQuery();
        tx.Commit();
    }
}
