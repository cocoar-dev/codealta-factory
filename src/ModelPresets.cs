using Microsoft.Data.Sqlite;

// Id is stable across renames. Revision guards edits made in different project tabs.
public sealed record ModelPreset(string? Id, int Revision, string Name, string? Model, string? Tier, string? Reasoning)
{
    internal ModelPreset Normalize()
    {
        static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        var normalized = this with { Name = Name?.Trim() ?? "", Model = Optional(Model), Tier = Optional(Tier), Reasoning = Optional(Reasoning) };
        if (normalized.Name.Length == 0) throw FactoryLanguage.InvalidData("Profilname fehlt.", "Enter a profile name.");
        if ((normalized.Model == null) == (normalized.Tier == null))
            throw FactoryLanguage.InvalidData("Genau ein Modell oder einen CodeAlta-Tier wählen.", "Select exactly one model or CodeAlta tier.");
        if (normalized.Model is string model)
        {
            int colon = model.IndexOf(':');
            if (colon < 1 || colon == model.Length - 1 || model.Contains('@') || model.Any(char.IsWhiteSpace))
                throw FactoryLanguage.InvalidData("Modell als provider:modell angeben. Reasoning separat wählen.", "Enter a model as provider:model. Select reasoning separately.");
        }
        if (normalized.Tier is not (null or "quick" or "standard" or "complex"))
            throw FactoryLanguage.InvalidData("Unbekannter Session-Tier. Quick, Standard oder Complex wählen.", "Unknown session tier. Select Quick, Standard or Complex.");
        if (normalized.Reasoning is not (null or "minimal" or "none" or "low" or "medium" or "high" or "xhigh" or "max"))
            throw FactoryLanguage.InvalidData("Unbekannter Reasoning-Aufwand.", "Unknown reasoning effort.");
        return normalized;
    }

    public Node Apply(Node node) => node with {
        Model = Model != null && Reasoning != null ? Model + "@" + Reasoning : Model,
        Tier = Tier, TierReasoning = Tier != null ? Reasoning : null
    };
}

public sealed class ModelPresetStore
{
    private readonly string connection;

    public ModelPresetStore(string userDirectory)
    {
        Directory.CreateDirectory(userDirectory);
        connection = new SqliteConnectionStringBuilder {
            DataSource = Path.Combine(userDirectory,"model-profiles.db"), Pooling = false
        }.ToString();
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS model_profiles (
                id TEXT PRIMARY KEY, revision INTEGER NOT NULL,
                name TEXT NOT NULL COLLATE NOCASE UNIQUE, model TEXT, tier TEXT, reasoning TEXT)
            """;
        cmd.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connection);
        db.Open();
        return db;
    }

    public ModelPreset[] List()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, revision, name, model, tier, reasoning FROM model_profiles ORDER BY name";
        using var rows = cmd.ExecuteReader();
        var result = new List<ModelPreset>();
        string? Value(int i) => rows.IsDBNull(i) ? null : rows.GetString(i);
        while (rows.Read())
            result.Add(new(rows.GetString(0),rows.GetInt32(1),rows.GetString(2),Value(3),Value(4),Value(5)));
        return result.ToArray();
    }

    public void Save(ModelPreset input)
    {
        var preset = input.Normalize();
        bool create = string.IsNullOrEmpty(preset.Id);
        if (create && preset.Revision != 0 || !create && preset.Revision < 1)
            throw FactoryLanguage.InvalidData("Ungültige Modellprofil-Revision.", "Invalid model profile revision.");
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = create
            ? "INSERT INTO model_profiles VALUES ($id,1,$name,$model,$tier,$reasoning)"
            : """
              UPDATE model_profiles SET revision=revision+1,name=$name,model=$model,tier=$tier,reasoning=$reasoning
              WHERE id=$id AND revision=$rev
              """;
        cmd.Parameters.AddWithValue("$id",create ? Guid.NewGuid().ToString("N") : preset.Id!);
        if (!create) cmd.Parameters.AddWithValue("$rev",preset.Revision);
        cmd.Parameters.AddWithValue("$name",preset.Name);
        cmd.Parameters.AddWithValue("$model",(object?)preset.Model ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$tier",(object?)preset.Tier ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$reasoning",(object?)preset.Reasoning ?? DBNull.Value);
        try { RequireChange(cmd.ExecuteNonQuery()); }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 2067)
        { throw new InvalidDataException(FactoryLanguage.Text("Dieser Modellprofilname ist bereits vergeben.", "A model profile with this name already exists."),ex); }
    }

    public void Delete(string id,int revision)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM model_profiles WHERE id=$id AND revision=$rev";
        cmd.Parameters.AddWithValue("$id",id);
        cmd.Parameters.AddWithValue("$rev",revision);
        RequireChange(cmd.ExecuteNonQuery());
    }

    private static void RequireChange(int count)
    {
        if (count != 1) throw FactoryLanguage.InvalidOperation("Modellprofil inzwischen geändert oder gelöscht. Liste neu laden.", "The model profile was changed or deleted. Reload the list.");
    }
}
