using Microsoft.Data.Sqlite;
using System.Text.Json;

public sealed class RevisionConflict() : InvalidOperationException(FactoryLanguage.Text("Revision überholt. Ansicht aktualisieren.", "This revision is out of date. Refresh the view."));

// Each operation opens its own connection. A revision comparison commits all fields of
// the aggregate together, including the outbox and the path actually traversed.
public sealed class Store
{
    private readonly string connection;
    private readonly string folder;
    public Store(string folder)
    {
        this.folder=folder;
        Directory.CreateDirectory(folder);
        connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "runs.db"), Pooling = false }.ToString();
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS runs(id TEXT PRIMARY KEY, rev INTEGER NOT NULL, snapshot TEXT NOT NULL);
            CREATE UNIQUE INDEX IF NOT EXISTS issue_start ON runs(
                json_extract(snapshot,'$.project'), json_extract(snapshot,'$.workflow'),
                json_extract(snapshot,'$.issue.url') COLLATE NOCASE)
                WHERE json_extract(snapshot,'$.issue.url') IS NOT NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS work_item_start ON runs(
                json_extract(snapshot,'$.project'), json_extract(snapshot,'$.workflow'), json_extract(snapshot,'$.workItem.id'))
                WHERE json_extract(snapshot,'$.workItem.id') IS NOT NULL;
            CREATE TABLE IF NOT EXISTS attention_notices(
                run TEXT NOT NULL, attempt TEXT NOT NULL, session TEXT NOT NULL, signature TEXT NOT NULL,
                PRIMARY KEY(run,attempt,session,signature));
            CREATE TABLE IF NOT EXISTS transitions(
                run TEXT NOT NULL, revision INTEGER NOT NULL, block TEXT NOT NULL,
                attempt TEXT, phase TEXT NOT NULL, status TEXT NOT NULL,
                session TEXT, turn TEXT, worktree TEXT, reason TEXT,
                PRIMARY KEY(run,revision));
            CREATE INDEX IF NOT EXISTS transitions_attempt ON transitions(attempt,session);
            """;
        cmd.ExecuteNonQuery();
    }
    internal bool ClaimNotice(Run run, AttentionItem item)
    {
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="""
            INSERT OR IGNORE INTO attention_notices(run,attempt,session,signature)
            SELECT id,$attempt,$session,$signature FROM runs WHERE id=$run AND rev=$rev
            """;
        cmd.Parameters.AddWithValue("$run",run.Id);
        cmd.Parameters.AddWithValue("$rev",run.Revision);
        cmd.Parameters.AddWithValue("$attempt",item.Attempt);
        cmd.Parameters.AddWithValue("$session",item.Session);
        cmd.Parameters.AddWithValue("$signature",Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(item.Status+"\n"+item.Reason))));
        return cmd.ExecuteNonQuery()==1;
    }

    internal FileStream? TryGateLease(string run) => TryLease("quality-"+Guid.ParseExact(run,"N").ToString("N"));

    internal FileStream? TryCheckoutLease(string path)
    {
        var key=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (OperatingSystem.IsWindows()) key=key.ToUpperInvariant();
        var digest=System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        return TryLease("checkout-"+Convert.ToHexString(digest));
    }

    private FileStream? TryLease(string key)
    {
        string file=Path.Combine(folder,key+".lock");
        try { return new FileStream(file,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 11 or 32 or 33 or 35) { return null; }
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
    public Run? FindSessionAttempt(string attempt,string session)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT snapshot FROM runs WHERE id IN
                (SELECT run FROM transitions WHERE attempt=$attempt AND session=$session)
                OR json_extract(snapshot,'$.attempt')=$attempt
                OR EXISTS (SELECT 1 FROM json_each(snapshot,'$.pool.items') item, json_each(item.value,'$.attempts') a
                           WHERE json_extract(a.value,'$.id')=$attempt AND json_extract(a.value,'$.session')=$session)
                OR EXISTS (SELECT 1 FROM json_each(snapshot,'$.poolResults') item, json_each(item.value,'$.attempts') a
                           WHERE json_extract(a.value,'$.id')=$attempt AND json_extract(a.value,'$.session')=$session)
            """;
        cmd.Parameters.AddWithValue("$attempt",attempt);
        cmd.Parameters.AddWithValue("$session",session);
        return cmd.ExecuteScalar() is string json ? JsonSerializer.Deserialize<Run>(json,Run.Json) : null;
    }
    public Run? ExistingIssue(string project,string workflow,string url,string? space,string? elsaOwner = null)
        => ExistingSource(project, workflow, url, space, elsaOwner, false);

    internal Run? ExistingWorkItem(string project,string workflow,string id,string? space,string? elsaOwner)
        => ExistingSource(project, workflow, id, space, elsaOwner, true);

    private Run? ExistingSource(string project,string workflow,string key,string? space,string? elsaOwner,bool local)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT snapshot FROM runs WHERE json_extract(snapshot,'$.project')=$project
            AND json_extract(snapshot,'$.workflow')=$workflow AND
            """ + (local ? " json_extract(snapshot,'$.workItem.id')=$key" : " json_extract(snapshot,'$.issue.url')=$key COLLATE NOCASE");
        cmd.Parameters.AddWithValue("$project",project);
        cmd.Parameters.AddWithValue("$workflow",workflow);
        cmd.Parameters.AddWithValue("$key",key);
        if (cmd.ExecuteScalar() is not string body) return null;
        var run = JsonSerializer.Deserialize<Run>(body,Run.Json)!;
        if (run.Space != space) throw FactoryLanguage.InvalidOperation("Dieser Auftrag hat für diesen Workflow bereits einen Lauf in einem anderen Space.", "This source already has a run for this workflow in another space.");
        if (run.Graph.UsesElsa && run.ElsaOwner != elsaOwner)
            throw FactoryLanguage.InvalidOperation("Dieser Auftrag hat für diesen Workflow bereits einen Lauf in einer anderen CodeAlta-Instanz.", "This source already has a run for this workflow in another CodeAlta instance.");
        return run;
    }

    internal StartReceipt CreateRun(Run run)
    {
        try { Write(run); return new(run,false); }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 2067 && (run.Issue != null || run.WorkItem != null))
        {
            var existing = run.WorkItem is {} item
                ? ExistingWorkItem(run.Project,run.Workflow,item.Id,run.Space,run.ElsaOwner)
                : ExistingIssue(run.Project,run.Workflow,run.Issue!.Url,run.Space,run.ElsaOwner);
            if (existing == null) throw;
            return new(existing,true);
        }
    }
    public Run Read(string id) => List(id).SingleOrDefault() ?? throw new InvalidOperationException(
        FactoryLanguage.Text($"Lauf '{id}' fehlt.", $"Run '{id}' is missing."));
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
