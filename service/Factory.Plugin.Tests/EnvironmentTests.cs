using Factory.Contracts;

namespace Factory.Plugin.Tests;

// The environment of a block, with the references of CodeAlta put in by the plugin.
public class EnvironmentTests
{
    [Fact]
    public void Text_stays_and_a_secret_that_is_not_there_gives_the_problem_instead_of_values()
    {
        var plugin = Bridge.Unconnected();
        var plain = plugin.ResolveEnvironment("project-1", null, new() { ["MODE"] = "dry" }, "Factory run r1 · publish");
        Assert.Equal(new Dictionary<string, string> { ["MODE"] = "dry" }, plain.Values);
        Assert.Empty(plain.Secrets);

        var missing = plugin.ResolveEnvironment("project-1", null, new() { ["NPM_TOKEN"] = "${secret:FACTORY_TEST_NOT_SET}" }, "Factory run r1 · publish");
        Assert.Null(missing.Values);
        Assert.StartsWith("NPM_TOKEN: ", missing.Problem);
        Assert.Contains("FACTORY_TEST_NOT_SET", missing.Problem);
    }
}
