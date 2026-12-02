using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

internal sealed record LearningProposal(string Id, string RunId, string Task, string StepId, string Kind,
    string Session, string Attempt, string Scope, string Field, string Reason, string? Before, string After);

// Each workflow file is the version-controlled draft. SQLite serializes canvas writers across
// processes and records the reviewed replacement before changing the file.
internal sealed class Learning
{
    private readonly WorkflowFiles files;
    private readonly string project;
    private readonly string? space;
    private static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = true };
    internal record Snapshot(Graph Graph, string Version, LearningProposal[] Proposals);

    internal Learning(string projectDirectory, string project, string? space, string workflow = "import")
    {
        this.project = project;
        this.space = space;
        files = new WorkflowFiles(projectDirectory, workflow);
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS proposals(
                id TEXT PRIMARY KEY, project TEXT NOT NULL, space TEXT, body TEXT NOT NULL,
                status TEXT NOT NULL DEFAULT 'pending');
            CREATE INDEX IF NOT EXISTS pending_proposals ON proposals(project,space,status);
            CREATE TABLE IF NOT EXISTS draft_write(
                singleton INTEGER PRIMARY KEY CHECK(singleton=1), proposal TEXT NOT NULL,
                expected TEXT NOT NULL, replacement TEXT NOT NULL);
            """;
        cmd.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = files.Database(), Pooling = false }.ToString());
        db.Open();
        return db;
    }

    private static string Version(string? body) => body == null ? "missing" :
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));

    private string? ReadFile()
    {
        var draft = files.Draft;
        return File.Exists(draft) ? File.ReadAllText(draft) : null;
    }

    private void ReplaceFile(string body, bool overwrite = true)
    {
        if (File.Exists(files.Archived)) throw FactoryLanguage.InvalidOperation("Dieser Workflow ist archiviert.", "This workflow is archived.");
        var draft = files.Draft;
        Directory.CreateDirectory(Path.GetDirectoryName(draft)!);
        var temp = draft + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, body); File.Move(temp, draft, overwrite); }
        finally { File.Delete(temp); }
    }

    private T Locked<T>(Func<SqliteCommand, T> action)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        FinishApprovedWrite(cmd);
        var result = action(cmd);
        tx.Commit();
        return result;
    }

    // Reconcile an interrupted approval before another canvas can save or start.
    // If an external editor changed the file first, leave the proposal pending.
    private void FinishApprovedWrite(SqliteCommand cmd)
    {
        cmd.CommandText = "SELECT proposal,expected,replacement FROM draft_write";
        string id, expected, replacement;
        using (var row = cmd.ExecuteReader())
        {
            if (!row.Read()) return;
            id = row.GetString(0);
            expected = row.GetString(1);
            replacement = row.GetString(2);
        }
        var body = ReadFile();
        if (Version(body) == expected || body == replacement)
        {
            if (body != replacement) ReplaceFile(replacement);
            cmd.CommandText = "UPDATE proposals SET status='accepted' WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
        cmd.Parameters.Clear();
        cmd.CommandText = "DELETE FROM draft_write";
        cmd.ExecuteNonQuery();
    }

    public static string Propose(string projectDirectory, Run run, string stepId, string session,
        string attempt, string scope, string reason, string text)
    {
        if (scope is not ("step" or "workflow") || string.IsNullOrWhiteSpace(reason) || text == null)
            throw FactoryLanguage.InvalidData("Geltungsbereich, Begründung und Ersatztext angeben.", "Provide the scope, reason and replacement text.");
        var node = run.Graph.Nodes.Single(n => n.Id == stepId);
        if (!node.UsesAgent && node.Kind!="pool") throw FactoryLanguage.InvalidData("Der Quellschritt benötigt einen Agenten.", "The source step requires an agent.");
        var field = scope == "workflow" ? "context" : node.Kind is "prompt" or "decision" or "check" or "analysis" ? "prompt" : "instructions";
        var before = field switch { "context" => run.Graph.Context, "prompt" => node.Prompt, _ => node.Instructions };
        if ((before ?? "") == text) throw FactoryLanguage.InvalidData("Das Zielfeld enthält bereits diesen Text.", "The target field already contains this text.");
        if (field == "prompt" && string.IsNullOrWhiteSpace(text)) throw FactoryLanguage.InvalidData("Der Prompt darf nicht leer sein.", "The prompt cannot be empty.");
        // A retried CLI submission gets the same receipt, including after review.
        var id = Version(JsonSerializer.Serialize(new { run.Project, run.Space, run.Id, stepId, session, attempt, scope, text }));
        var proposal = new LearningProposal(id, run.Id, run.Task, stepId, node.Kind,
            session, attempt, scope, field, reason, before, text);
        var queue = new Learning(projectDirectory, run.Project, run.Space, run.Workflow);
        return queue.Locked(cmd => {
            queue.BindScope(cmd);
            cmd.CommandText = "INSERT INTO proposals(id,project,space,body) VALUES($id,$project,$space,$body) ON CONFLICT(id) DO NOTHING";
            cmd.Parameters.AddWithValue("$id", proposal.Id);
            cmd.Parameters.AddWithValue("$body", JsonSerializer.Serialize(proposal, Run.Json));
            cmd.ExecuteNonQuery();
            return proposal.Id;
        });
    }

    private void BindScope(SqliteCommand cmd)
    {
        cmd.Parameters.AddWithValue("$project", project);
        cmd.Parameters.AddWithValue("$space", (object?)space ?? DBNull.Value);
    }

    internal Snapshot Read() => Locked(cmd => {
        var body = ReadFile();
        var graph = body == null ? new Graph(1,2,[],[]) :
            JsonSerializer.Deserialize<Graph>(body, Run.Json) ?? throw FactoryLanguage.InvalidData("Workflow-Entwurf fehlt.", "Workflow draft is missing.");
        cmd.CommandText = "SELECT body FROM proposals WHERE project=$project AND space IS $space AND status='pending' ORDER BY rowid";
        BindScope(cmd);
        using var rows = cmd.ExecuteReader();
        var pending = new List<LearningProposal>();
        while (rows.Read()) pending.Add(JsonSerializer.Deserialize<LearningProposal>(rows.GetString(0), Run.Json)!);
        return new Snapshot(graph, Version(body), pending.ToArray());
    });

    internal void WithDraft(string? expected, Action action) => Locked(cmd => {
        if (expected != Version(ReadFile()))
            throw FactoryLanguage.InvalidOperation("Der gespeicherte Entwurf wurde geändert. Änderungen im Editor abgleichen.", "The saved draft has changed. Reconcile the changes in the editor.");
        action();
        return true;
    });

    internal void Save(Graph graph, string? expected) =>
        WithDraft(expected, () => ReplaceFile(JsonSerializer.Serialize(graph, Run.Json)));

    internal static string Title(string? input)
    {
        var title = input?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > 100 || title.Any(char.IsControl))
            throw FactoryLanguage.InvalidData("Einen Namen mit 1 bis 100 Zeichen angeben.", "Enter a name between 1 and 100 characters long.");
        return title;
    }

    internal static string Create(string directory, string project, string? space, string? name, Graph? template)
    {
        var title = Title(name);
        string normalized = title.Normalize(NormalizationForm.FormD);
        var letters = normalized.Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) !=
            System.Globalization.UnicodeCategory.NonSpacingMark).ToArray();
        var id = System.Text.RegularExpressions.Regex.Replace(new string(letters).ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (id.Length == 0) id = "workflow-" + Guid.NewGuid().ToString("N")[..8];
        var target = new Learning(directory, project, space, id);
        var graph = (template ?? new Graph(1, 2, [], [])) with { DisplayName = title };
        target.Locked(cmd => {
            if (File.Exists(target.files.Draft) || File.Exists(target.files.Archived))
                throw FactoryLanguage.InvalidOperation($"Die Workflow-ID '{id}' ist bereits vergeben. Einen anderen Namen wählen.", $"The workflow ID '{id}' is already in use. Choose another name.");
            target.ReplaceFile(JsonSerializer.Serialize(graph, Run.Json), overwrite: false);
            return true;
        });
        return id;
    }

    internal void Rename(string? name, string? expected) => WithDraft(expected, () => {
        var document = JsonNode.Parse(ReadFile() ?? throw new InvalidOperationException(FactoryLanguage.Text("Workflow fehlt.", "Workflow is missing.")))!.AsObject();
        document["displayName"] = Title(name);
        ReplaceFile(document.ToJsonString(Run.Json));
    });

    internal void Archive(string? expected) => WithDraft(expected, () => File.Move(files.Draft, files.Archived));

    internal void Restore() => Locked(cmd => {
        File.Move(files.Archived, files.Draft);
        return true;
    });

    internal void Review(string id, bool accept)
    {
        Locked(cmd => {
            BindScope(cmd);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.CommandText = "SELECT body FROM proposals WHERE id=$id AND project=$project AND space IS $space AND status='pending'";
            if (cmd.ExecuteScalar() is not string json)
                throw FactoryLanguage.InvalidOperation("Dieser Vorschlag ist hier nicht zur Prüfung offen.", "This proposal is not open for review here.");
            if (!accept)
                cmd.CommandText = "UPDATE proposals SET status='rejected' WHERE id=$id";
            else
            {
                var proposal = JsonSerializer.Deserialize<LearningProposal>(json, Run.Json)!;
                var body = ReadFile() ?? throw FactoryLanguage.InvalidOperation("Zuerst den Workflow-Entwurf speichern.", "Save the workflow draft first.");
                var graph = JsonNode.Parse(body, NodeOptions)!.AsObject();
                JsonObject? target = graph;
                if (proposal.Scope == "step")
                {
                    target = graph["nodes"]?.AsArray().OfType<JsonObject>().SingleOrDefault(n =>
                        (string?)n["id"] == proposal.StepId && (string?)n["kind"] == proposal.Kind &&
                        (proposal.Kind != "decision" || (string?)n["mode"] == "agent"));
                }
                if (target == null || (string?)target[proposal.Field] != proposal.Before)
                    throw FactoryLanguage.InvalidOperation("Das Zielfeld wurde seit dem Lauf geändert. Vorschlag erneut prüfen.", "The target field has changed since the run. Review the proposal again.");
                target[proposal.Field] = proposal.After;
                cmd.CommandText = "INSERT INTO draft_write VALUES(1,$id,$expected,$replacement)";
                cmd.Parameters.AddWithValue("$expected", Version(body));
                cmd.Parameters.AddWithValue("$replacement", graph.ToJsonString(new JsonSerializerOptions(Run.Json) { WriteIndented = true }));
            }
            cmd.ExecuteNonQuery();
            return true;
        });
        if (!accept) return;
        var applied = Locked(cmd => {
            cmd.Parameters.AddWithValue("$id", id);
            cmd.CommandText = "SELECT status FROM proposals WHERE id=$id";
            return (string?)cmd.ExecuteScalar() == "accepted";
        });
        if (!applied) throw FactoryLanguage.InvalidOperation("Der gespeicherte Entwurf wurde während der Übernahme geändert.", "The saved draft changed while the proposal was being applied.");
    }
}
