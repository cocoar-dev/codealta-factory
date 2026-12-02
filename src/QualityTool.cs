using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Threading;

public sealed record ToolResult(int ExitCode, string Stdout, string Stderr, bool Truncated);

public static class QualityTool
{
    private const int TailBytes = 32 * 1024;

    public static async Task<ToolResult> ExecuteAsync(string checkout, string program, string[] arguments,
        int timeoutSeconds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(program);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutSeconds);
        checkout = Path.GetFullPath(checkout);
        if (program.Contains('\0')) throw new ArgumentException(FactoryLanguage.Text("Der Toolname enthält ein NUL-Zeichen.", "Tool name contains NUL."), nameof(program));
        var start = new ProcessStartInfo {
            WorkingDirectory = checkout,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            if (argument is null || argument.Contains('\0'))
                throw new ArgumentException(FactoryLanguage.Text("Toolargumente müssen Zeichenfolgen ohne NUL-Zeichen sein.", "Tool arguments must be non-null strings without NUL characters."), nameof(arguments));
            start.ArgumentList.Add(argument);
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        using var process = new Process { StartInfo = start };
        Start(process, checkout, program);

        using var stdout = process.StandardOutput;
        using var stderr = process.StandardError;
        try
        {
            process.StandardInput.Close();
            var output = ReadTail(stdout.BaseStream, deadline.Token);
            var errors = ReadTail(stderr.BaseStream, deadline.Token);
            // EOF can arrive after the direct child exits if a descendant inherits either pipe.
            var completed = Task.WhenAll(output, errors, process.WaitForExitAsync(deadline.Token));
            await completed.WaitAsync(deadline.Token).ConfigureAwait(false);
            return new(process.ExitCode, output.Result.Text, errors.Result.Text,
                output.Result.Truncated || errors.Result.Truncated);
        }
        catch
        {
            Exception? cleanupError = null;
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    using var reap = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await process.WaitForExitAsync(reap.Token).ConfigureAwait(false);
                }
            }
            catch (InvalidOperationException) when (process.HasExited) { }
            catch (Exception error) when (error is Win32Exception or AggregateException or OperationCanceledException)
            {
                cleanupError = error;
            }

            if (token.IsCancellationRequested)
                throw new OperationCanceledException(FactoryLanguage.Text($"Tool '{program}' wurde abgebrochen.", $"Tool '{program}' was cancelled."), cleanupError, token);
            if (deadline.IsCancellationRequested)
                throw new FactoryMessage($"Tool '{program}' hat das Zeitlimit von {timeoutSeconds} Sekunden überschritten.", $"Tool '{program}' timed out after {timeoutSeconds} seconds.").AsException(m=>new TimeoutException(m,cleanupError));
            throw;
        }
    }

    private static void Start(Process process, string checkout, string program)
    {
        var explicitPath = program.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0;
        var path = Environment.GetEnvironmentVariable("PATH");
        var directories = explicitPath ? new[] { checkout } : path?.Split(Path.PathSeparator) ?? [];
        Win32Exception? lastError = null;
        foreach (string directory in directories)
        {
            var candidate = Path.GetFullPath(Path.Combine(directory, program), checkout);
            if (OperatingSystem.IsWindows())
            {
                var extension = Path.GetExtension(candidate);
                if (extension.Length == 0) candidate += ".exe";
                if (extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".bat", StringComparison.OrdinalIgnoreCase))
                    throw new FactoryMessage($"Tool '{program}' benötigt eine Shell. Ein direkt ausführbares Programm angeben.", $"Tool '{program}' requires a command shell. Specify a direct executable.").AsException(m=>new IOException(m));
            }
            if (!explicitPath && !File.Exists(candidate)) continue;
            process.StartInfo.FileName = candidate;
            try
            {
                process.Start();
                return;
            }
            catch (Win32Exception error)
            {
                lastError = error;
                // PATH may contain an inaccessible file before the executable.
                if (explicitPath || error.NativeErrorCode != (OperatingSystem.IsWindows() ? 5 : 13)) break;
            }
        }
        throw new FactoryMessage($"'{program}' konnte in '{checkout}' nicht gestartet werden: {lastError?.Message ?? "Programm nicht im PATH gefunden"}.",
            $"Could not start '{program}' in '{checkout}': {lastError?.Message ?? "executable missing from PATH"}.")
            .AsException(m=>new IOException(m,lastError));
    }

    private static async Task<(string Text, bool Truncated)> ReadTail(Stream stream, CancellationToken token)
    {
        // A continuously readable pipe must not delay starting the other drain.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        byte[] ring = new byte[TailBytes];
        int next = 0, length = 0;
        bool truncated = false;
        while (true)
        {
            int read = await stream.ReadAsync(ring.AsMemory(next), token).ConfigureAwait(false);
            if (read == 0) break;
            truncated |= length + read > ring.Length;
            length = Math.Min(length + read, ring.Length);
            next = (next + read) % ring.Length;
        }

        if (truncated)
        {
            // Rotate the tail before decoding so a UTF-8 character may straddle the wrap.
            var tail = new byte[ring.Length];
            ring.AsSpan(next).CopyTo(tail);
            ring.AsSpan(0, next).CopyTo(tail.AsSpan(ring.Length - next));
            ring = tail;
        }
        return (Encoding.UTF8.GetString(ring, 0, length), truncated);
    }
}
