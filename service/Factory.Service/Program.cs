using Factory.Service;

var home = Environment.GetEnvironmentVariable("FACTORY_HOME") is { Length: > 0 } custom
    ? custom
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".alta", "factory");
var port = int.TryParse(Environment.GetEnvironmentVariable("FACTORY_PORT"), out var chosen) ? chosen : 5187;

await using var app = FactoryApp.Create(home, port);
await app.StartAsync();
Console.WriteLine($"Factory service listens on {FactoryApp.Address(app)}; its address and token are in {ServiceFile.PathIn(home)}");
await app.WaitForShutdownAsync();
