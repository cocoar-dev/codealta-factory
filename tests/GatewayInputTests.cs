using System.Diagnostics;

public static class GatewayInputTests
{
    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    private static async Task ExpectFailure(Func<Task> read)
    {
        try { await read(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { return; }
        throw new Exception("Expected the Git comparison to fail.");
    }

    public static async Task Run()
    {
        string? Match(string path, string pattern) => GatewayInput.MatchPath([path], pattern);
        Check(Match("root.css", "**/*.css") == "root.css", "Root globstar");
        Check(Match("src/ui/deep/theme.css", "docs/**\r\n**/*.css") != null, "Nested globstar");
        Check(Match("src/.x.css", "src/**/?.css") == null, "Question mark consumes exactly one character");
        Check(Match("src/a.css", "src/**/?.css") != null, "Empty globstar directory");
        Check(Match("ui/a.css", "*.css") == null && Match("ab/c", "ab?c") == null, "Segment boundaries");
        Check(Match("docs/[new].md", "docs/[new].md") != null, "Literal regex characters");
        Check(Match("old.css.bak", "**/*.css") == null && Match("OLD.CSS", "**/*.css") == null, "Anchored case-sensitive glob");
        Check(Match("abc", "\r\n") == null, "Empty patterns");

        var dir = Directory.CreateTempSubdirectory("gateway-input-").FullName;
        async Task<string> Git(params string[] args)
        {
            var start = new ProcessStartInfo("git") {
                WorkingDirectory = dir, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(dir, "absent-global-config");
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await Task.WhenAll(output, error, process.WaitForExitAsync());
            Check(process.ExitCode == 0, $"Git fixture setup failed: {error.Result}");
            return output.Result.TrimEnd();
        }

        Task<GatewayInput> Read(string from, string to, CancellationToken token = default) =>
            GatewayInput.ReadAsync(dir, from, to, token);
        try
        {
            await Git("init", "-b", "base");
            await Git("config", "user.name", "Factory Tests");
            await Git("config", "user.email", "test@example.invalid");
            File.WriteAllText(Path.Combine(dir, "old name.css"), "before rename\n");
            await Git("add", ".");
            await Git("commit", "-m", "shared ancestor");
            await Git("branch", "topic");

            File.WriteAllText(Path.Combine(dir, "base-only"), "base branch change\n");
            await Git("add", ".");
            await Git("commit", "-m", "advance base");
            string baseCommit = await Git("rev-parse", "HEAD");
            await Git("switch", "topic");
            await Git("mv", "old name.css", "renamed.css");
            string added = OperatingSystem.IsWindows() ? "-added file.txt" : "-added\nfile.txt";
            File.WriteAllText(Path.Combine(dir, added), "committed line\n");
            File.WriteAllText(Path.Combine(dir, ".gitattributes"), "*.txt diff=fixture\n");
            await Git("add", ".");
            await Git("commit", "-m", "rename and add");
            string headCommit = await Git("rev-parse", "HEAD");
            File.WriteAllText(Path.Combine(dir, added), "uncommitted line\n");
            await Git("config", "diff.external", "no-such-external-diff");
            await Git("config", "diff.fixture.textconv", "no-such-textconv");

            // Simulate origin/main with a local remote. Keep a divergent checkout
            // and an uncommitted edit while fetching and pinning the target.
            await Git("remote","add","origin",dir);
            var target = await TargetRepository.FetchCommit(dir,"base",CancellationToken.None);
            Check(target==baseCommit && await Git("rev-parse","HEAD")==headCommit,"Zielbranch statt Projekt-HEAD");
            Check(File.ReadAllText(Path.Combine(dir,added))=="uncommitted line\n","Hauptcheckout bleibt unverändert");
            await ExpectFailure(()=>TargetRepository.FetchCommit(dir,"does-not-exist",CancellationToken.None));
            await ExpectFailure(()=>TargetRepository.FetchCommit(dir,"--help",CancellationToken.None));
            var pinned=new Run {Project="p",Graph=new(1,1,[],[]),Task="gate",Profiles=[],Node="gate",TargetCommit=baseCommit};
            var checkout=await QualityGate.ResolveDirectory(dir,pinned,default);
            Check(pinned.Worktree==checkout && checkout!=dir && !File.Exists(Path.Combine(checkout,added)),
                "Deterministisches Gate am Zielcommit");
            Check(await Git("-C",checkout,"rev-parse","HEAD")==baseCommit && await Git("rev-parse","HEAD")==headCommit,
                "Ziel-Worktree unabhängig vom Projekt-HEAD");
            pinned.Worktree=null;
            Check(await QualityGate.ResolveDirectory(dir,pinned,default)==checkout,"Worktree-Beleg nach Neustart");
            await Git("worktree","remove",checkout);
            var input = await Read("base", "topic");
            Check(input.BaseCommit == baseCommit && input.HeadCommit == headCommit, "Pinned branch tips");
            Check(input.Paths.ToHashSet().SetEquals(["old name.css", "renamed.css", added, ".gitattributes"]), "PR changed paths");
            Check(input.Diff!.Contains("+committed line\n") && input.Diff!.Contains("rename from old name.css") &&
                !input.Diff!.Contains("uncommitted") && !input.Diff!.Contains("base-only"), "Committed three-dot patch");
            var empty = await Read("topic", headCommit);
            Check(empty.Paths.Length == 0 && empty.Diff == "", "Empty comparison");
            await ExpectFailure(() => Read("absent-ref", "topic"));
            await ExpectFailure(() => Read("--help", "topic"));
            try
            {
                await Read("topic", "topic", new CancellationToken(true));
                throw new Exception("Expected cancellation");
            }
            catch (OperationCanceledException) { }

            File.WriteAllBytes(Path.Combine(dir, "binary"), [0, 1, 2]);
            await Git("add", "binary");
            await Git("commit", "-m", "binary addition");
            var pathOnly = await GatewayInput.ReadAsync(dir,headCommit,"HEAD",CancellationToken.None,includePatch:false);
            Check(pathOnly.Paths.SequenceEqual(["binary"]) && pathOnly.Diff == null,"Binary file in path-only comparison");
            await ExpectFailure(() => Read(headCommit, "HEAD"));

            File.WriteAllText(Path.Combine(dir, "large.txt"), new string('X', 1024 * 1024));
            await Git("add", "large.txt");
            await Git("commit", "-m", "oversize patch");
            await ExpectFailure(() => Read("HEAD^", "HEAD"));
        }
        finally { Directory.Delete(dir, true); }
    }
}
