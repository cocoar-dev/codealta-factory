using System.Diagnostics;
using System.Text.Json;

internal static class QualityToolTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static async Task Run()
    {
        var checkout = Directory.CreateTempSubdirectory("quality tool ");
        try
        {
            string python = OperatingSystem.IsWindows() ? "python" : "python3";
            Task<ToolResult> RunPython(string script, params string[] args) =>
                QualityTool.ExecuteAsync(checkout.FullName, python, ["-c", script, .. args], 10, default);

            string[] literals = ["", "two words", "\"quoted\"", "$(echo expanded); &|*%", "trailing\\", "line\nbreak"];
            File.WriteAllText(Path.Combine(checkout.FullName, "cwd-marker"), "cwd-ok");
            var result = await RunPython("""
                import json, pathlib, sys
                assert pathlib.Path('cwd-marker').read_text() == 'cwd-ok'
                assert sys.stdin.read() == ''
                print(json.dumps(sys.argv[1:]))
                sys.stderr.write('diagnostic')
                sys.exit(23)
                """, literals);
            Check(result.ExitCode == 23 && result.Stderr == "diagnostic" && !result.Truncated,
                "Exit code, stderr or truncation flag differed");
            Check(JsonSerializer.Deserialize<string[]>(result.Stdout)!.SequenceEqual(literals), "argv changed");

            if (!OperatingSystem.IsWindows())
            {
                string executable = Path.Combine(checkout.FullName, "local tool");
                File.WriteAllText(executable, "#!/bin/sh\nprintf local");
                File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                var relative = await QualityTool.ExecuteAsync(checkout.FullName, "./local tool", [], 10, default);
                Check(relative == new ToolResult(0, "local", "", false), "Checkout-relative executable");
            }

            var large = await RunPython("""
                import sys
                for i in range(128):
                    sys.stdout.buffer.write(b'x' * 8192)
                    sys.stderr.buffer.write(b'y' * 8192)
                sys.stdout.buffer.write(b'out-end')
                sys.stderr.buffer.write(b'err-end')
                """);
            Check(large.ExitCode == 0 && large.Truncated, "Large output should be truncated");
            Check(large.Stdout.Length is > 7 and < 1048576 && large.Stderr.Length is > 7 and < 1048576 &&
                large.Stdout == new string('x', large.Stdout.Length - 7) + "out-end" &&
                large.Stderr == new string('y', large.Stderr.Length - 7) + "err-end", "Output tails differed");

            try
            {
                await QualityTool.ExecuteAsync(checkout.FullName, "./quality-tool-does-not-exist", [], 10, default);
                throw new Exception("Missing executable started");
            }
            catch (IOException e) when (e.Message.Contains("quality-tool-does-not-exist")) { }

            await CheckInterrupt(checkout.FullName, python, cancel: false);
            await CheckInterrupt(checkout.FullName, python, cancel: true);
            await CheckInheritedPipe(checkout.FullName, python);
        }
        finally { checkout.Delete(recursive: true); }
    }

    private static async Task CheckInheritedPipe(string checkout, string python)
    {
        const string writer = """
            import os, pathlib, time
            try:
                for _ in range(500):
                    os.write(1, b'checking pipe')
                    time.sleep(0.02)
            except BrokenPipeError:
                pathlib.Path('pipe-closed').touch()
            """;
        const string launcher = """
            import subprocess, sys
            subprocess.Popen([sys.executable, '-c', sys.argv[1]])
            """;
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        try
        {
            await QualityTool.ExecuteAsync(checkout, python, ["-c", launcher, writer], 1, default)
                .WaitAsync(guard.Token);
            throw new Exception("Inherited stdout should reach the deadline");
        }
        catch (TimeoutException e) when (e.Message.Contains(python)) { }
        while (!File.Exists(Path.Combine(checkout, "pipe-closed"))) await Task.Delay(20, guard.Token);
    }

    private static async Task CheckInterrupt(string checkout, string python, bool cancel)
    {
        string pidPath = Path.Combine(checkout, "child.pid");
        File.Delete(pidPath);
        using var source = new CancellationTokenSource();
        var run = QualityTool.ExecuteAsync(checkout, python, ["-c", """
            import os, pathlib, subprocess, sys, time
            child = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(20)'])
            path = pathlib.Path('child.tmp')
            path.write_text(str(child.pid))
            os.replace(path, 'child.pid')
            time.sleep(20)
            """], cancel ? 10 : 2, source.Token);

        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while (!File.Exists(pidPath)) await Task.Delay(20, guard.Token);
        using var child = Process.GetProcessById(int.Parse(File.ReadAllText(pidPath)));
        try
        {
            if (cancel) source.Cancel();
            await run.WaitAsync(guard.Token);
            throw new Exception("Sleeping tool completed");
        }
        catch (OperationCanceledException e) when (cancel && e.CancellationToken == source.Token) { }
        catch (TimeoutException e) when (!cancel && e.Message.Contains(python)) { }
        finally
        {
            try { await child.WaitForExitAsync(guard.Token); }
            finally { if (!child.HasExited) child.Kill(); }
        }
    }
}
