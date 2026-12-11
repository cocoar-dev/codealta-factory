using System.Text.Json;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// What the editor asks of the service: read a workflow, save it, and learn what is wrong with it.
public class WorkflowFileTests
{
    private const string Two = """
        { "version": 2,
          "blocks": [ { "id": "judge", "type": "script", "file": "judge.ts", "ports": ["many", "few"] } ],
          "connections": [ { "from": "start", "port": "next", "to": "judge" }, { "from": "judge", "port": "many", "to": "end" } ],
          "layout": { "start": [0, 80], "judge": [220, 80], "end": [460, 80] } }
        """;

    [Fact]
    public async Task A_workflow_of_the_first_stage_without_ports_stays_valid()
    {
        await using var factory = new TestFactory();
        factory.Workflow("old", [Script("review")], ["start.next -> review", "review.next -> end"], ("review.ts", "export const result = { port: 'next' };"));
        var (definition, errors, _, _) = WorkflowFiles.Read(WorkflowFiles.FolderOf(factory.Project, "old"));
        Assert.Empty(errors);
        Assert.Equal(["next"], definition.PortsOf(definition.Block("review")));
    }

    [Fact]
    public async Task Saving_writes_a_workflow_that_still_has_faults_and_names_them()
    {
        await using var factory = new TestFactory();
        var saved = WorkflowFiles.Save(factory.Project, "draft", Two, "");
        Assert.False(saved.Conflict);
        Assert.Contains(saved.Errors, e => e.En == "judge.few: connect the port." && e.De == "judge.few: Den Port verbinden.");

        var folder = WorkflowFiles.FolderOf(factory.Project, "draft");
        var written = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "workflow.json"))).RootElement;
        Assert.Equal(220, written.GetProperty("layout").GetProperty("judge")[0].GetDouble());
        Assert.False(written.GetProperty("blocks")[0].TryGetProperty("script", out _));
        // What the service works out of the settings, such as the label of questions, is not written.
        Assert.False(written.TryGetProperty("questionLabel", out _));
        // The new script block got its file, and the declarations of the modules lie beside the workflows.
        Assert.Contains("port: \"many\"", File.ReadAllText(Path.Combine(folder, "judge.ts")));
        Assert.Contains("declare module 'cli'", File.ReadAllText(Path.Combine(WorkflowFiles.Root(factory.Project), "modules.d.ts")));
        Assert.True(File.Exists(Path.Combine(WorkflowFiles.Root(factory.Project), "tsconfig.json")));
        Assert.Equal(["draft"], WorkflowFiles.Names(factory.Project));
        Assert.Throws<WorkflowException>(() => factory.Load("draft"));
    }

    [Fact]
    public async Task A_file_that_changed_since_it_was_read_is_not_overwritten()
    {
        await using var factory = new TestFactory();
        var first = WorkflowFiles.Save(factory.Project, "shared", Two, "");
        var folder = WorkflowFiles.FolderOf(factory.Project, "shared");
        File.WriteAllText(Path.Combine(folder, "judge.ts"), "// written by a person");

        Assert.True(WorkflowFiles.Save(factory.Project, "shared", Two.Replace("220", "300"), "").Conflict);
        Assert.False(WorkflowFiles.Save(factory.Project, "shared", Two, "").Conflict);   // the same again, after a lost answer
        File.AppendAllText(Path.Combine(folder, "workflow.json"), " ");
        var late = WorkflowFiles.Save(factory.Project, "shared", Two.Replace("220", "300"), first.Version);
        Assert.True(late.Conflict);
        Assert.NotEqual(first.Version, late.Version);
        Assert.DoesNotContain("300", File.ReadAllText(Path.Combine(folder, "workflow.json")));

        var forced = WorkflowFiles.Save(factory.Project, "shared", Two.Replace("220", "300"), null);
        Assert.False(forced.Conflict);
        Assert.Contains("300", File.ReadAllText(Path.Combine(folder, "workflow.json")));
        Assert.Equal("// written by a person", File.ReadAllText(Path.Combine(folder, "judge.ts")));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("")]
    public async Task A_name_that_is_not_a_folder_name_is_refused(string name)
    {
        await using var factory = new TestFactory();
        Assert.Throws<WorkflowException>(() => WorkflowFiles.Save(factory.Project, name, Two, null));
        Assert.Throws<WorkflowException>(() => WorkflowFiles.FolderOf(factory.Project, name));
    }

    [Fact]
    public async Task A_script_file_outside_the_folder_is_a_fault_and_is_not_written()
    {
        await using var factory = new TestFactory();
        var saved = WorkflowFiles.Save(factory.Project, "escape", Two.Replace("judge.ts", "../escape.ts"), "");
        Assert.Contains(saved.Errors, e => e.En.Contains("a file name ending in .ts or .js"));
        Assert.False(File.Exists(Path.Combine(WorkflowFiles.Root(factory.Project), "escape.ts")));
    }

    [Fact]
    public void The_declarations_say_what_scripts_can_import()
    {
        var text = ModuleTypes.Declarations;
        Assert.Contains("declare module 'cli' {", text);
        Assert.Contains("declare module 'source' {", text);
        Assert.Contains("export function Run(command: string, options?: Record<string, any>): Promise<CliResult>;", text);
        Assert.Contains("export const Repos: any;", text);
        Assert.Contains("Ask(prompt: string, options?: Record<string, any>): Promise<AgentAnswer>;", text);
        Assert.Contains("export const Outputs: any;", text);
        Assert.Contains("interface CliResult {\n    exitCode: number;\n    stdout: string;\n    stderr: string;\n}", text);
        Assert.Contains("needsInput: string | null;", text);
        Assert.DoesNotContain("interface Cli {", text);
        Assert.DoesNotContain("constructor(", text);
        Assert.DoesNotContain("Factory.Service.", text);
    }

    [Fact]
    public async Task Workflows_can_be_renamed_duplicated_and_deleted_and_finished_runs_can_be_deleted()
    {
        await using var factory = new TestFactory();
        WorkflowFiles.Save(factory.Project, "old-flow", Two, "");
        WorkflowFiles.Rename(factory.Project, "old-flow", "new-flow");
        Assert.DoesNotContain("old-flow", WorkflowFiles.Names(factory.Project));
        Assert.Contains("new-flow", WorkflowFiles.Names(factory.Project));

        File.WriteAllText(Path.Combine(WorkflowFiles.FolderOf(factory.Project, "new-flow"), "step.ts"), "export const result = {};");
        Assert.Equal("new-flow-copy", WorkflowFiles.Duplicate(factory.Project, "new-flow"));
        Assert.Equal("new-flow-copy-2", WorkflowFiles.Duplicate(factory.Project, "new-flow"));
        Assert.True(File.Exists(Path.Combine(WorkflowFiles.FolderOf(factory.Project, "new-flow-copy"), "step.ts")));
        Assert.Contains("new-flow-copy", WorkflowFiles.Names(factory.Project));

        WorkflowFiles.Delete(factory.Project, "new-flow");
        Assert.DoesNotContain("new-flow", WorkflowFiles.Names(factory.Project));

        factory.Workflow("quick", [TestFactory.Command("ok", "echo ok")], ["start.next -> ok", "ok.pass -> end"]);
        var run = await factory.Start("quick");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "run finishes");
        await factory.Core.Engine.DeleteRun(run.Id);
        Assert.Empty(await factory.Core.Engine.List("project-1"));
    }
}
