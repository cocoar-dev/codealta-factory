namespace Factory.Tests;

// The temporary folders and files of the tests. All of them lie in one folder per test process, which goes when the
// process ends. On Windows a service or a SQLite pool can hold a file a little longer than the test: what could not be
// deleted then goes at the start of a later test run, once it is an hour old (younger folders may belong to a test
// process that runs at the same time).
public static class TestFolders
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "codealta-factory-tests");
    private static readonly string Run = Start();

    // A new path in the folder of this test process, such as "<run>/home-<guid>": the caller creates the folder or file.
    public static string New(string name) => Path.Combine(Run, name + "-" + Guid.NewGuid().ToString("N"));

    private static string Start()
    {
        Directory.CreateDirectory(Root);
        foreach (var earlier in Directory.EnumerateDirectories(Root))
            if (Directory.GetLastWriteTimeUtc(earlier) < DateTime.UtcNow.AddHours(-1)) Delete(earlier, tries: 1);
        var run = Directory.CreateDirectory(Path.Combine(Root, Environment.ProcessId + "-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Delete(run, tries: 5);
        return run;
    }

    // Deletes a folder of a test as far as it can: a file still open stays, for a later run to remove.
    public static void Delete(string folder) => Delete(folder, tries: 3);

    private static void Delete(string folder, int tries)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // git makes its object files read-only, which Directory.Delete refuses on Windows.
                foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                    if (File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(folder, true);
                return;
            }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (attempt >= tries) return;
                Thread.Sleep(200);
            }
        }
    }
}
