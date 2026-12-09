using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

// Minimal 5-field UTC cron expression evaluator (minute hour day-of-month month day-of-week).
// Supports *, */step, a, a-b, a-b/step, and comma-separated lists.
public sealed class CronSchedule
{
    private readonly bool[] minutes;
    private readonly bool[] hours;
    private readonly bool[] daysOfMonth;
    private readonly bool[] months;
    private readonly bool[] daysOfWeek;

    private CronSchedule(bool[] minutes, bool[] hours, bool[] daysOfMonth, bool[] months, bool[] daysOfWeek) =>
        (this.minutes, this.hours, this.daysOfMonth, this.months, this.daysOfWeek) = (minutes, hours, daysOfMonth, months, daysOfWeek);

    public static bool TryParse(string? expression, out CronSchedule? schedule)
    {
        schedule = null;
        if (string.IsNullOrWhiteSpace(expression)) return false;
        var fields = expression.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5) return false;
        if (!TryField(fields[0], 0, 59, out var min) ||
            !TryField(fields[1], 0, 23, out var hr) ||
            !TryField(fields[2], 1, 31, out var dom) ||
            !TryField(fields[3], 1, 12, out var mon) ||
            !TryField(fields[4], 0, 6, out var dow, wrapSevenToZero: true))
            return false;
        schedule = new CronSchedule(min, hr, dom, mon, dow);
        return true;
    }

    private static bool TryField(string field, int min, int max, out bool[] allowed, bool wrapSevenToZero = false)
    {
        allowed = new bool[max + 1];
        foreach (var part in field.Split(','))
        {
            if (part.Length == 0) return false;
            var slash = part.Split('/');
            if (slash.Length > 2) return false;
            var step = 1;
            if (slash.Length == 2 && (!int.TryParse(slash[1], NumberStyles.None, CultureInfo.InvariantCulture, out step) || step <= 0))
                return false;
            int from, to;
            var sunday = false;
            if (slash[0] == "*")
            {
                (from, to) = (min, max);
            }
            else if (slash[0].Contains('-'))
            {
                var range = slash[0].Split('-');
                if (range.Length != 2 ||
                    !int.TryParse(range[0], NumberStyles.None, CultureInfo.InvariantCulture, out from) ||
                    !int.TryParse(range[1], NumberStyles.None, CultureInfo.InvariantCulture, out to))
                    return false;
                // Sunday is 0 or 7: a range that ends at 7 (such as 5-7) takes in Sunday when its step reaches 7.
                if (wrapSevenToZero && to == 7)
                {
                    sunday = from <= 7 && (7 - from) % step == 0;
                    to = 6;
                }
                if (from < min || to > max || from > to) return false;
            }
            else
            {
                if (!int.TryParse(slash[0], NumberStyles.None, CultureInfo.InvariantCulture, out from)) return false;
                if (wrapSevenToZero && from == 7) from = 0;
                if (from < min || from > max) return false;
                to = slash.Length == 2 ? max : from;
            }
            for (var v = from; v <= to; v += step) allowed[v] = true;
            if (sunday) allowed[0] = true;
        }
        return allowed.Any(v => v);
    }

    public bool Matches(DateTime utc) =>
        minutes[utc.Minute] && hours[utc.Hour] && daysOfMonth[utc.Day] && months[utc.Month] && daysOfWeek[(int)utc.DayOfWeek];

    // True when at least one matching minute falls strictly after 'since' and up to 'now'.
    public bool IsDue(DateTime? since, DateTime now)
    {
        var currentMinute = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, DateTimeKind.Utc);
        if (since == null) return Matches(currentMinute);
        var start = new DateTime(since.Value.Year, since.Value.Month, since.Value.Day, since.Value.Hour, since.Value.Minute, 0, DateTimeKind.Utc).AddMinutes(1);
        // Cap lookback at 7 days so a service offline for months doesn't loop forever.
        var floor = currentMinute.AddDays(-7);
        if (start < floor) start = floor;
        for (var t = start; t <= currentMinute; t = t.AddMinutes(1))
            if (Matches(t)) return true;
        return false;
    }
}

// What is wrong with a triggers.json: the faults of the file itself stop every rule of the project, the faults of
// a rule (keyed by its id) stop only that rule.
public sealed record TriggerFaults(Message[] File, IReadOnlyDictionary<string, Message[]> Rules)
{
    public static readonly TriggerFaults None = new([], new Dictionary<string, Message[]>());

    public Message[] All => File.Concat(Rules.Values.SelectMany(m => m)).Distinct().ToArray();

    public bool Stops(TriggerRule rule) => File.Length > 0 || Rules.ContainsKey(rule.Id ?? "");
}

// Reads, validates and writes .alta/factory/triggers.json for a project.
public static partial class TriggerFiles
{
    public const string DefaultQuestionTag = "needs-info";

    // The kinds of rule that fire: the plugin polls GitHub issues and pull requests, the service keeps the schedules.
    public static readonly string[] Kinds = ["github.issue", "github.pr", "schedule"];

    public static readonly TimeSpan DefaultPoll = TimeSpan.FromMinutes(2);

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]*$")]
    private static partial Regex RuleId();

    private static Message M(string de, string en) => new(de, en);

    public static string PathIn(string projectDirectory) => Path.Combine(projectDirectory, ".alta", "factory", "triggers.json");

    private static string VersionOf(byte[] content) => Convert.ToHexString(SHA256.HashData(content))[..16].ToLowerInvariant();

    public static string QuestionTagOf(string projectDirectory)
    {
        var file = PathIn(projectDirectory);
        if (!File.Exists(file)) return DefaultQuestionTag;
        try
        {
            var config = JsonSerializer.Deserialize<TriggerConfig>(File.ReadAllText(file), WorkflowDefinition.Json);
            return string.IsNullOrWhiteSpace(config?.QuestionTag) ? DefaultQuestionTag : config.QuestionTag.Trim();
        }
        catch (Exception) { return DefaultQuestionTag; }
    }

    public static (TriggerConfig Config, TriggerFaults Faults, string Version, string Text) Read(
        string projectDirectory, string? sharedRoot = null, IReadOnlySet<string>? modelProfiles = null)
    {
        var file = PathIn(projectDirectory);
        if (!File.Exists(file))
        {
            var empty = new TriggerConfig(1, null, DefaultQuestionTag, []);
            return (empty, TriggerFaults.None, "", JsonSerializer.Serialize(empty, WorkflowDefinition.FileJson) + "\n");
        }
        var content = File.ReadAllBytes(file);
        var text = Encoding.UTF8.GetString(content);
        TriggerConfig config;
        try { config = JsonSerializer.Deserialize<TriggerConfig>(text, WorkflowDefinition.Json) ?? new TriggerConfig(); }
        catch (JsonException error)
        {
            return (new TriggerConfig(), new TriggerFaults([Message.Same("triggers.json: " + error.Message)], new Dictionary<string, Message[]>()), VersionOf(content), text);
        }
        return (config, Check(projectDirectory, config, sharedRoot, modelProfiles), VersionOf(content), text);
    }

    public static SaveResult Save(string projectDirectory, string definitionJson, string? expectedVersion,
        string? sharedRoot = null, IReadOnlySet<string>? modelProfiles = null)
    {
        var file = PathIn(projectDirectory);
        TriggerConfig config;
        try { config = JsonSerializer.Deserialize<TriggerConfig>(definitionJson, WorkflowDefinition.Json) ?? new TriggerConfig(); }
        catch (JsonException error) { throw new WorkflowException([Message.Same("triggers.json: " + error.Message)]); }

        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(config, WorkflowDefinition.FileJson) + "\n");
        var written = File.Exists(file) ? File.ReadAllBytes(file) : null;
        if (written == null || !written.AsSpan().SequenceEqual(bytes))
        {
            var current = written == null ? "" : VersionOf(written);
            if (expectedVersion != null && expectedVersion != current) return new SaveResult(current, [], true);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, bytes);
        }
        var (_, faults, version, _) = Read(projectDirectory, sharedRoot, modelProfiles);
        return new SaveResult(version, faults.All, false);
    }

    public static Message[] Validate(string projectDirectory, TriggerConfig config, string? sharedRoot = null, IReadOnlySet<string>? modelProfiles = null) =>
        Check(projectDirectory, config, sharedRoot, modelProfiles).All;

    public static TriggerFaults Check(string projectDirectory, TriggerConfig config, string? sharedRoot = null, IReadOnlySet<string>? modelProfiles = null)
    {
        var file = new List<Message>();
        if (config.Version != 1) file.Add(M("Trigger-Formatversion 1 verwenden.", "Use trigger format version 1."));
        if (config.Poll != null && (!TimeSpan.TryParse(config.Poll, CultureInfo.InvariantCulture, out var poll) || poll < TimeSpan.FromSeconds(10)))
            file.Add(M("poll muss eine Zeitspanne ab 00:00:10 sein.", "poll must be a duration of at least 00:00:10."));
        var questionTag = string.IsNullOrWhiteSpace(config.QuestionTag) ? DefaultQuestionTag : config.QuestionTag.Trim();
        var rules = config.Triggers ?? [];
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ruleFaults = new Dictionary<string, List<Message>>(StringComparer.OrdinalIgnoreCase);

        foreach (var rule in rules)
        {
            var errors = ruleFaults.TryGetValue(rule.Id ?? "", out var known) ? known : ruleFaults[rule.Id ?? ""] = [];
            if (string.IsNullOrWhiteSpace(rule.Id) || !RuleId().IsMatch(rule.Id))
                errors.Add(M($"Trigger-ID '{rule.Id}': Buchstaben, Ziffern, '-' und '_' verwenden, mit einem Buchstaben beginnen.",
                    $"Trigger id '{rule.Id}': use letters, digits, '-' and '_', starting with a letter."));
            else if (!seenIds.Add(rule.Id))
                errors.Add(M($"Trigger '{rule.Id}' kommt mehrfach vor.", $"Trigger '{rule.Id}' is declared more than once."));

            var knownKind = rule.Kind != null && Kinds.Contains(rule.Kind, StringComparer.OrdinalIgnoreCase);
            if (!knownKind)
                errors.Add(M($"{rule.Id}: Trigger-Art (kind) '{rule.Kind}' gibt es nicht: github.issue, github.pr oder schedule verwenden.",
                    $"{rule.Id}: there is no trigger kind '{rule.Kind}': use github.issue, github.pr or schedule."));

            if (string.IsNullOrWhiteSpace(rule.Workflow))
            {
                errors.Add(M($"{rule.Id}: Ziel-Workflow angeben.", $"{rule.Id}: name the target workflow."));
            }
            else
            {
                var address = ResolveAddress(projectDirectory, rule.Workflow);
                try
                {
                    var folder = WorkflowFiles.Folder(address, projectDirectory, sharedRoot);
                    var (_, faults, _, _) = WorkflowFiles.Read(folder, modelProfiles, sharedRoot, WorkflowFiles.Root(projectDirectory));
                    if (faults.Length > 0)
                        errors.Add(M($"{rule.Id}: Der Workflow '{rule.Workflow}' hat Fehler.", $"{rule.Id}: the workflow '{rule.Workflow}' has faults."));
                }
                catch (WorkflowException)
                {
                    errors.Add(M($"{rule.Id}: Den Workflow '{rule.Workflow}' gibt es nicht.", $"{rule.Id}: there is no workflow '{rule.Workflow}'."));
                }
            }

            if (string.Equals(rule.Kind, "schedule", StringComparison.OrdinalIgnoreCase))
            {
                var hasCron = !string.IsNullOrWhiteSpace(rule.Cron);
                var hasInterval = !string.IsNullOrWhiteSpace(rule.Interval);
                if (hasCron == hasInterval)
                    errors.Add(M($"{rule.Id}: Entweder cron oder interval angeben.", $"{rule.Id}: provide either cron or interval."));
                else if (hasCron && !CronSchedule.TryParse(rule.Cron, out _))
                    errors.Add(M($"{rule.Id}: Ungültiger Cron-Ausdruck '{rule.Cron}' (5 Felder: Min Std Tag Mon WT).",
                        $"{rule.Id}: invalid cron expression '{rule.Cron}' (5 fields: min hour dom month dow)."));
                else if (hasInterval && (!TimeSpan.TryParse(rule.Interval, CultureInfo.InvariantCulture, out var interval) || interval < TimeSpan.FromMinutes(1)))
                    errors.Add(M($"{rule.Id}: interval muss mindestens 00:01:00 sein.", $"{rule.Id}: interval must be at least 00:01:00."));
            }
            else if (knownKind)
            {
                if (string.IsNullOrWhiteSpace(rule.Tag))
                    errors.Add(M($"{rule.Id}: Tag angeben, der den Workflow auslöst.", $"{rule.Id}: name the tag that triggers the workflow."));
                else if (string.Equals(rule.Tag.Trim(), questionTag, StringComparison.OrdinalIgnoreCase))
                    errors.Add(M($"{rule.Id}: Das Rückfrage-Tag '{questionTag}' darf kein Trigger-Tag sein.",
                        $"{rule.Id}: the question tag '{questionTag}' cannot also be a trigger tag."));
            }
        }
        return new TriggerFaults(file.Distinct().ToArray(), ruleFaults.Where(f => f.Value.Count > 0)
            .ToDictionary(f => f.Key, f => f.Value.Distinct().ToArray(), StringComparer.OrdinalIgnoreCase));
    }

    public static string ResolveAddress(string projectDirectory, string workflow) =>
        workflow.Contains('/') ? workflow : $"projects/{Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory)))}/{workflow}";
}

// Polls watched projects for source-agnostic triggers (tag triggers via the plugin channel + schedule triggers in UTC)
// and applies onStart / onFinish channel actions.
public sealed class TriggerEngine(FactoryStore store, RunEngine engine, ModelProfiles models, IClientTransport transport, string sharedRoot, TimeProvider? clock = null)
{
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, (string Connection, TriggerWatch Watch)> watched = new();
    private readonly SemaphoreSlim pollGate = new(1, 1);

    public void Watch(string connection, TriggerWatch[] projects)
    {
        foreach (var existing in watched.Where(e => e.Value.Connection == connection).Select(e => e.Key).ToList())
            watched.TryRemove(existing, out _);
        foreach (var project in projects)
            watched[project.Project] = (connection, project);
    }

    public void WatchOne(string connection, TriggerWatch project) => watched[project.Project] = (connection, project);

    public async Task<TriggerList> List(string project, string? projectDirectory = null)
    {
        var dir = projectDirectory;
        if (dir == null && watched.TryGetValue(project, out var entry)) dir = entry.Watch.ProjectDirectory;
        if (dir == null)
        {
            await using var lookup = store.Open();
            dir = await lookup.Runs.AsNoTracking().Where(r => r.Project == project).OrderByDescending(r => r.CreatedAt).Select(r => r.ProjectDirectory).FirstOrDefaultAsync();
        }
        if (dir == null) return new TriggerList([], []);
        var (config, faults, _, _) = TriggerFiles.Read(dir, sharedRoot, await models.Names());
        await using var db = store.Open();
        var latest = (await db.TriggerEvents.AsNoTracking().Where(e => e.Project == project).OrderByDescending(e => e.Id).ToListAsync())
            .GroupBy(e => e.TriggerId).ToDictionary(g => g.Key, g => g.First());
        return new TriggerList((config.Triggers ?? []).Select(rule =>
        {
            latest.TryGetValue(rule.Id, out var ev);
            return new TriggerStatus(project, rule.Id, rule.Kind, rule.Workflow, rule.Tag, rule.Cron ?? rule.Interval,
                ev?.TriggeredAt.ToString("O"), ev?.RunId, rule.Enabled, faults.Rules.TryGetValue(rule.Id ?? "", out var errors) ? errors : []);
        }).ToArray(), faults.File);
    }

    public async Task<int> PollOnceAsync(CancellationToken cancellation = default)
    {
        if (!await pollGate.WaitAsync(0, cancellation)) return 0;
        var started = 0;
        try
        {
            var now = time.GetUtcNow().UtcDateTime;
            var profileNames = await models.Names();
            foreach (var (_, (connection, project)) in watched.ToArray())
            {
                if (cancellation.IsCancellationRequested) break;
                if (!transport.IsConnected(connection)) continue;
                var file = TriggerFiles.PathIn(project.ProjectDirectory);
                if (!File.Exists(file)) continue;
                var (config, faults, _, _) = TriggerFiles.Read(project.ProjectDirectory, sharedRoot, profileNames);
                if (faults.File.Length > 0) continue;
                var questionTag = string.IsNullOrWhiteSpace(config.QuestionTag) ? TriggerFiles.DefaultQuestionTag : config.QuestionTag.Trim();
                // A rule with a fault waits until it is fixed; the other rules of the project go on.
                var enabled = (config.Triggers ?? []).Where(t => t.Enabled && !faults.Stops(t)).ToArray();

                // 1. Tag-based source triggers (grouped by kind: github.issue, github.pr, ...).
                foreach (var group in enabled.Where(t => !string.Equals(t.Kind, "schedule", StringComparison.OrdinalIgnoreCase)).GroupBy(t => t.Kind, StringComparer.OrdinalIgnoreCase))
                {
                    var tags = group.Select(t => t.Tag!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    var sources = await transport.PollTaggedSources(connection, project.ProjectDirectory, group.Key, tags);
                    foreach (var source in sources)
                    {
                        if (source.Labels.Contains(questionTag, StringComparer.OrdinalIgnoreCase)) continue;
                        var tried = new HashSet<string?>(StringComparer.Ordinal);
                        foreach (var rule in group.Where(r => source.Labels.Contains(r.Tag!, StringComparer.OrdinalIgnoreCase)))
                        {
                            if (await Fire(connection, project, rule, source, questionTag, now, profileNames, tried))
                                started++;
                        }
                    }
                }

                // 2. Schedule triggers (cron or interval).
                foreach (var rule in enabled.Where(t => string.Equals(t.Kind, "schedule", StringComparison.OrdinalIgnoreCase)))
                {
                    await using var db = store.Open();
                    var last = await db.TriggerEvents.AsNoTracking()
                        .Where(e => e.Project == project.Project && e.TriggerId == rule.Id)
                        .OrderByDescending(e => e.Id).FirstOrDefaultAsync(cancellation);
                    if (last != null)
                    {
                        var lastRun = await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == last.RunId, cancellation);
                        if (lastRun is { Status: RunStatus.Running or RunStatus.Blocked }) continue;
                    }
                    var due = false;
                    if (CronSchedule.TryParse(rule.Cron, out var cron))
                        due = cron!.IsDue(last?.TriggeredAt, now);
                    else if (TimeSpan.TryParse(rule.Interval, CultureInfo.InvariantCulture, out var interval))
                        due = last == null || now - last.TriggeredAt >= interval;
                    if (!due) continue;
                    if (await Fire(connection, project, rule, null, questionTag, now, profileNames))
                        started++;
                }
            }
        }
        finally { pollGate.Release(); }
        return started;
    }

    private async Task<bool> Fire(string connection, TriggerWatch project, TriggerRule rule, RunSource? source,
        string questionTag, DateTime now, IReadOnlySet<string> profileNames, HashSet<string?>? tried = null)
    {
        try
        {
            var address = TriggerFiles.ResolveAddress(project.ProjectDirectory, rule.Workflow);
            var folder = WorkflowFiles.Folder(address, project.ProjectDirectory, sharedRoot);
            var definition = WorkflowFiles.Load(folder, profileNames, sharedRoot, WorkflowFiles.Root(project.ProjectDirectory));
            var sourceKey = RunEngine.SourceKeyOf(source);
            // In one poll the first matching rule for each source and key takes precedence.
            if (tried != null && !tried.Add(RunEngine.ConcurrencyKeyOf(definition.ConcurrencyKey, sourceKey))) return false;
            var german = project.Language == "de";
            var task = !string.IsNullOrWhiteSpace(rule.Task) ? rule.Task.Trim()
                : source != null ? (german ? $"Bearbeite {source.Kind} #{source.Id}: {source.Title} ({source.Url})." : $"Work on {source.Kind} #{source.Id}: {source.Title} ({source.Url}).")
                : (german ? $"Geplanter Lauf: {rule.Id}" : $"Scheduled run: {rule.Id}");
            // A pull request goes to its base branch, as when it is started by hand.
            var targetBranch = !string.IsNullOrWhiteSpace(rule.TargetBranch) ? rule.TargetBranch
                : definition.Worktree == true && source is { Kind: "issue" or "pr" } ? source.BaseBranch ?? project.DefaultBranch : null;
            var request = new StartRunRequest(address, project.Project, project.ProjectDirectory, task, project.Space, project.Language, source, targetBranch);
            var run = await engine.Start(definition, request, connection, rule.Id, questionTag);
            await using (var db = store.Open())
            {
                db.TriggerEvents.Add(new TriggerEventRow
                {
                    Project = project.Project, TriggerId = rule.Id, SourceKey = sourceKey ?? (source == null ? "schedule:" + rule.Id : ""),
                    RunId = run.Id, TriggeredAt = now
                });
                await db.SaveChangesAsync();
            }
            if (source != null && rule.OnStart is { } onStart)
            {
                var add = onStart.AddTags ?? [];
                var remove = onStart.RemoveTags ?? [];
                if (add.Length > 0 || remove.Length > 0)
                    await transport.UpdateSourceTags(connection, source, add, remove);
            }
            return true;
        }
        catch (Exception) { return false; }
    }

    // Called when any run reaches Finished: applies OnFinish tag transitions and optional marked comment.
    public async Task OnRunFinished(RunRow run)
    {
        if (string.IsNullOrEmpty(run.TriggerId)) return;
        var source = RunEngine.SourceOf(run);
        if (source == null) return;
        var (config, faults, _, _) = TriggerFiles.Read(run.ProjectDirectory, sharedRoot);
        var rule = (config.Triggers ?? []).FirstOrDefault(t => t.Id == run.TriggerId);
        if (rule == null || faults.Stops(rule) || rule.OnFinish is not { } onFinish) return;
        if (!string.IsNullOrWhiteSpace(onFinish.CommentMarker))
        {
            await using var db = store.Open();
            var rows = await db.Blocks.AsNoTracking().Where(b => b.RunId == run.Id && b.Status == BlockStatus.Done).OrderBy(b => b.Id).ToListAsync();
            var report = CompletionReport.Of(run, JsonSerializer.Deserialize<WorkflowDefinition>(run.Definition, WorkflowDefinition.Json)!,
                rows.GroupBy(b => b.BlockId).Select(g => g.Last()).OrderBy(b => b.Id).ToList());
            var body = new StringBuilder();
            foreach (var section in report.Sections)
            {
                body.Append("## ").Append(section.Heading.In(run.Language)).Append('\n');
                foreach (var line in section.Lines) body.Append(section.Lines.Length == 1 ? "" : "- ").Append(line).Append('\n');
                body.Append('\n');
            }
            await transport.PostSourceComment(run.Connection, source, $"{onFinish.CommentMarker} run={run.Id}", body.ToString().Trim());
        }
        var add = onFinish.AddTags ?? [];
        var remove = onFinish.RemoveTags ?? [];
        if (add.Length > 0 || remove.Length > 0)
            await transport.UpdateSourceTags(run.Connection, source, add, remove);
    }
}
