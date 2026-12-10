using System.Reflection;
using Factory.Installer;

var version = typeof(Installation).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";
const string usage = """
    Usage: codealta-factory install [--plugin-only]
           codealta-factory --version

    install        Installs the plugin of the Factory into the plugins of CodeAlta ($ALTA_PLUGINS, else ~/.alta/plugins)
                   and its service into $FACTORY_HOME/bin (else ~/.alta/factory/bin); a running service is stopped first.
                   Runs, workflows and settings stay. Afterwards, in CodeAlta: alta plugin reload factory
    --plugin-only  Installs only the plugin.
    """;

switch (args)
{
    case ["install", .. var options] when options.All(o => o == "--plugin-only"):
        try
        {
            var payload = Path.Combine(AppContext.BaseDirectory, "payload");
            await Installation.Install(payload, Places.FromEnvironment(), options.Length > 0, Console.WriteLine);
            Console.WriteLine($"Factory {version} is installed. Now run in CodeAlta: alta plugin reload factory");
            return 0;
        }
        catch (Exception error) when (error is InstallException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    case ["--version"]:
        Console.WriteLine(version);
        return 0;
    case [] or ["--help"] or ["-h"]:
        Console.WriteLine(usage);
        return 0;
    default:
        Console.Error.WriteLine(usage);
        return 2;
}
