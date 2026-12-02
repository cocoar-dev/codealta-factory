using CodeAlta.Plugins.Abstractions;

public sealed partial class FactoryPlugin
{
    private EmbeddedElsa? elsa;
    private string? elsaOwner;

    public override async ValueTask OnActivatedAsync(CancellationToken cancellationToken=default)
    {
        elsa=EmbeddedElsa.Create();
        var db=Services.Database;
        if(!db.HasDatabase) return;
        var ownerTable=db.TablePrefix+"elsa_host";
        var projectTable=db.TablePrefix+"elsa_projects";
        await db.MigrateAsync(1,async (connection,_,_,token)=>{
            using var cmd=connection.CreateCommand();
            cmd.CommandText=$"""
                CREATE TABLE IF NOT EXISTS {ownerTable}(singleton INTEGER PRIMARY KEY CHECK(singleton=1),owner TEXT NOT NULL);
                INSERT OR IGNORE INTO {ownerTable} VALUES(1,$owner);
                CREATE TABLE IF NOT EXISTS {projectTable}(project TEXT NOT NULL,space TEXT NOT NULL,directory TEXT NOT NULL,PRIMARY KEY(project,space));
                """;
            cmd.Parameters.AddWithValue("$owner",Guid.NewGuid().ToString("N"));
            await cmd.ExecuteNonQueryAsync(token);
        },cancellationToken);
        elsaOwner=await db.ReadAsync(async (connection,token)=>{
            using var cmd=connection.CreateCommand();
            cmd.CommandText=$"SELECT owner FROM {ownerTable} WHERE singleton=1";
            return (string)(await cmd.ExecuteScalarAsync(token))!;
        },cancellationToken);
        var projects=await db.ReadAsync(async (connection,token)=>{
            var rows=new List<(string Project,string? Space,string Directory)>();
            using var cmd=connection.CreateCommand();
            cmd.CommandText=$"SELECT project,space,directory FROM {projectTable}";
            using var reader=await cmd.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
                rows.Add((reader.GetString(0),reader.GetString(1) is {Length:>0} space?space:null,reader.GetString(2)));
            return rows;
        },cancellationToken);
        foreach(var project in projects)
        {
            var folder=Path.Combine(project.Directory,".alta","factory","state");
            if(File.Exists(Path.Combine(folder,"runs.db")))
                Attach(project.Project,project.Space,new Store(folder),restoreElsa:true);
        }
    }

    private async Task RegisterElsaProject(string project,string? space,string directory,CancellationToken token)
    {
        if(elsaOwner==null) throw FactoryLanguage.InvalidOperation("Für einen Elsa-Lauf wird der lokale Desktop-Speicher benötigt.", "An Elsa run requires local Desktop storage.");
        var db=Services.Database;
        await db.WriteAsync(async (connection,ct)=>{
            using var cmd=connection.CreateCommand();
            cmd.CommandText=$"""
                INSERT INTO {db.TablePrefix}elsa_projects(project,space,directory) VALUES($project,$space,$directory)
                ON CONFLICT(project,space) DO UPDATE SET directory=excluded.directory
                """;
            cmd.Parameters.AddWithValue("$project",project);
            cmd.Parameters.AddWithValue("$space",space??"");
            cmd.Parameters.AddWithValue("$directory",directory);
            await cmd.ExecuteNonQueryAsync(ct);
        },token);
    }

    public override async ValueTask DisposeAsync()
    {
        if(elsa!=null) await elsa.DisposeAsync();
        elsa=null;
    }
}
