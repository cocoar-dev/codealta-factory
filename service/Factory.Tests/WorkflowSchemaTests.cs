using System.Text.Json;
using System.Text.Json.Nodes;
using Factory.Contracts;
using Factory.Service;
using Json.Schema;

namespace Factory.Tests;

public class WorkflowSchemaTests
{
    private static string ReadSchema(int format = WorkflowFormatsPolicy.Current) => WorkflowFormatsPolicy.Schema(format);

    // Each format has its own limit of loops: maxRounds for a block in format 2, maxReturns for a connection from format 3.
    [Theory]
    [InlineData(2, "maxReturns")]
    [InlineData(3, "maxRounds")]
    [InlineData(4, "maxRounds")]
    public void Schema_has_exactly_the_writable_file_fields_before_resolution(int format, string ofAnotherFormat)
    {
        using var document = JsonDocument.Parse(ReadSchema(format));
        var root = document.RootElement;
        var definitions = root.GetProperty("$defs");
        Assert.Equal(format, root.GetProperty("properties").GetProperty("version").GetProperty("const").GetInt32());

        var options = new JsonSerializerOptions(WorkflowDefinition.FileJson);
        options.MakeReadOnly(populateMissingResolver: true);
        Fields<WorkflowDefinition>(root, "subflows", "resolvedFlows", ofAnotherFormat);
        Fields<BlockDefinition>(definitions.GetProperty("block"), format == 4 ? ["script", "useVersion", "outputs"] : ["script", "useVersion", "outputs", "arguments", "returns"]);
        Fields<BlockAppearance>(definitions.GetProperty("appearance"));
        Fields<CheckDefinition>(definitions.GetProperty("check"));
        Fields<ConnectionDefinition>(definitions.GetProperty("connection"), ofAnotherFormat);
        Fields<WorkflowInput>(definitions.GetProperty("input"));
        Fields<WorkflowRepo>(definitions.GetProperty("repo"));

        void Fields<T>(JsonElement schema, params string[] resolvedOnly)
        {
            var fields = options.GetTypeInfo(typeof(T)).Properties
                .Where(p => p.Get != null && p.Set != null).Select(p => p.Name).Except(resolvedOnly);
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(fields.Order(), schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Only_a_wait_can_choose_a_decision_mode_and_skip_needs_a_port(int format)
    {
        var schema = JsonSchema.FromText(ReadSchema(format));
        var block = new JsonObject { ["id"] = "choose", ["type"] = "wait", ["ports"] = new JsonArray("approve") };
        var flow = new { version = format, blocks = new[] { block }, connections = new[] {
            new { from = "start", port = "next", to = "choose" }, new { from = "choose", port = "approve", to = "end" } } };
        bool Valid() => schema.Evaluate(JsonSerializer.SerializeToElement(flow)).IsValid;
        Assert.True(Valid());
        block["decisionMode"] = "auto";
        Assert.False(Valid());
        block["decisionMode"] = "skip";
        Assert.False(Valid());
        block["skipPort"] = "approve";
        Assert.True(Valid());
        block["decisionMode"] = "agent";
        block["decisionInstructions"] = "Verify the result.";
        Assert.True(Valid());
        block["shows"] = new JsonArray("review.findings");
        block["portDescriptions"] = new JsonObject { ["approve"] = "Publishes it." };
        Assert.True(Valid());
        block["type"] = "agent";
        block["prompt"] = "Work";
        Assert.False(Valid());
    }

    [Fact]
    public void Samples_and_released_files_match_the_embedded_schema()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "plugin", "factory", "samples"))) root = root.Parent;
        Assert.NotNull(root);
        var schemas = new Dictionary<int, JsonSchema>();
        Check("plugin/factory/samples/workflows", "workflow.json");
        // Unmodified plugin/factory/samples/workflows/<name>/workflow.json from the tag in each filename.
        Check("service/Factory.Tests/Fixtures/workflow-2", "*.json");

        void Check(string folder, string pattern)
        {
            var files = Directory.GetFiles(Path.Combine(root.FullName, folder), pattern, SearchOption.AllDirectories);
            Assert.NotEmpty(files);
            foreach (var file in files)
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                var version = document.RootElement.GetProperty("version").GetInt32();
                if (!schemas.TryGetValue(version, out var schema)) schemas[version] = schema = JsonSchema.FromText(ReadSchema(version));
                Assert.True(schema.Evaluate(document.RootElement).IsValid, file);
            }
        }
    }

    [Fact]
    public void Preset_shorthand_and_canvas_geometry_are_file_data_but_resolved_fields_are_not()
    {
        var schema = JsonSchema.FromText(ReadSchema());
        var workflow = JsonNode.Parse("""
            {
              "version": 4,
              "inputs": [{"name":"target", "choices":["test","prod"]}],
              "repos": [{"name":"docs", "branch":"main"}],
              "blocks": [{"id":"plan", "use":"planner", "appearance":{"width":300,"icon":"search"}}],
              "connections": [
                {"from":"start","port":"next","to":"plan","toSide":"top","toOffset":0.5,"waypoints":[[0,2]]},
                {"from":"plan","port":"next","to":"end"}
              ],
              "layout": {"plan":[1,2]}
            }
            """)!;
        bool Valid() => schema.Evaluate(JsonSerializer.SerializeToElement(workflow)).IsValid;
        Assert.True(Valid());
        void Reject(JsonNode node, string key, string json)
        {
            var previous = node[key];
            node[key] = JsonNode.Parse(json);
            Assert.False(Valid(), key);
            node.AsObject().Remove(key);
            if (previous != null) node[key] = previous;
        }
        Reject(workflow, "version", "2");
        Reject(workflow, "maxRounds", "3");
        Reject(workflow, "subflows", "[]");
        Reject(workflow, "resolvedFlows", "{}");
        Reject(workflow["layout"]!, "plan", "[1]");
        var connection = workflow["connections"]![0]!;
        Reject(connection, "fromOffset", "0.2");
        Reject(connection, "toOffset", "1.1");
        Reject(connection, "waypoints", "[[0]]");
        Reject(connection, "maxReturns", "-1");
        connection["maxReturns"] = 0;
        Assert.True(Valid());
        var block = workflow["blocks"]![0]!;
        Reject(block, "script", "\"code\"");
        Reject(block, "useVersion", "\"hash\"");
        Reject(block, "outputs", "[]");
        Reject(block, "timeLimit", "\"00:01:00\"");
        Reject(block, "type", "\"command\"");
        Reject(block, "ports", "[\"ok\",\"ok\"]");
        block.AsObject().Remove("use");
        Assert.False(Valid());
        block["type"] = "wait";
        Assert.False(Valid());
        block["ports"] = new JsonArray("ok");
        Assert.True(Valid());
    }

    [Theory]
    [InlineData("""{"id":"call","type":"flow","flow":"shared/check","ports":["pass"],"arguments":{"suite":"{input.suite}"},"timeout":"00:20:00","lock":"check"}""", true)]
    [InlineData("""{"id":"call","type":"flow","flow":"check","ports":["error"]}""", false)]
    [InlineData("""{"id":"call","type":"flow","flow":"../check","ports":["pass"]}""", false)]
    [InlineData("""{"id":"call","type":"flow","flow":"check","ports":["pass"],"arguments":{"suite":2}}""", false)]
    [InlineData("""{"id":"out","type":"exit","returns":{"details":"{checks.checks}"}}""", true)]
    [InlineData("""{"id":"error","type":"exit"}""", false)]
    [InlineData("""{"id":"out","type":"exit","returns":{"not.a.name":"result"}}""", false)]
    [InlineData("""{"id":"out","type":"exit","arguments":{}}""", false)]
    [InlineData("""{"id":"out","type":"wait","ports":["approve"],"returns":{}}""", false)]
    public void The_schema_checks_contract_field_kinds_and_the_reserved_error_port(string block, bool valid)
    {
        var schema = JsonSchema.FromText(ReadSchema(4));
        using var document = JsonDocument.Parse($$"""{"version":4,"blocks":[{{block}}],"connections":[{"from":"start","port":"next","to":"out"}]}""");
        Assert.Equal(valid, schema.Evaluate(document.RootElement).IsValid);
    }
}
