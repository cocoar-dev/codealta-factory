namespace Factory.Tests;

// The command lines of the tests for the shell a command block runs in: /bin/sh -c on macOS and Linux, cmd.exe on
// Windows. A line both read alike (exit 0, exit N, echo, &&, >>) needs no form of its own; the others name both.
public static class TestShell
{
    public static bool Windows => OperatingSystem.IsWindows();

    public static string Of(string posix, string windows) => Windows ? windows : posix;

    // Prints the folder the command runs in.
    public static string Folder => Of("pwd", "cd");

    // Ends with 0 when the file is there, else with 1.
    public static string Exists(string file) => Of($"test -f {file}", $"if exist {file} (exit 0) else (exit 1)");

    // The value of an environment variable, in the line.
    public static string Variable(string name) => Of("$" + name, $"%{name}%");

    // Prints the text first, then waits for a while: the command is ended long before.
    public static string PrintThenWait(string text, int seconds) => Of($"echo {text}; sleep {seconds}", $"echo {text}&& ping -n {seconds + 1} 127.0.0.1 > nul");

    // Writes the process id of the command to pid.txt, then waits, so the test can see the command end.
    public static string WritePidThenWait(int seconds) =>
        Of($"echo $$ > pid.txt; sleep {seconds}", $"powershell -NoProfile -Command \"$PID | Set-Content pid.txt; Start-Sleep {seconds}\"");
}
