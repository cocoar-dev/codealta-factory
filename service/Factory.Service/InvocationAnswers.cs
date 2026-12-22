using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

public sealed partial class RunEngine
{
    private readonly ConcurrentDictionary<string, byte> sendingAnswers = new();
    private const string AnswerCall = "invocation.answer", AnswerAccepted = "accepted", AnswerRejected = "not-delivered";
    private const string LegacyAnswer = "invocation-answer-submitted", AnswerReleased = "invocation-answer-not-delivered";

    private sealed record Question(InvocationAnswerTarget Target, string Prefix, string Fingerprint);

    private static string AnswerFingerprint(BlockRow row) =>
        Digest(JsonSerializer.Serialize(new { row.WorkGeneration, row.Session, row.Question, row.Dialog }));

    private static string Digest(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private async Task<Question> CurrentQuestion(FactoryDb db, RunRow root, InvocationBlockRef step)
    {
        var (_, row) = await InvocationStepAt(db, root, step, BlockStatus.Asking);
        if (row.Session is not { Length: > 0 } session || row.Question == null) throw DecisionNoLongerOpen();
        if (DialogOf(row).LastOrDefault()?.WaitsOnCard == true) throw new FactoryException(DialogEntry.AnswerOnCard);
        var execution = BlockExecution.Of(row);
        var pending = await db.CallsIn(root.Id, step.Invocation).Where(c => c.Name == "agent.work" && c.EndedAt == null).ToListAsync();
        var watches = pending.Where(c => IsCurrentCall(c, execution))
            .Select(c => (Call: c, Turn: AgentModule.WaitingTurn(c.State, row.Question))).Where(w => w.Turn != null).ToArray();
        if (watches is not [var watcher]) throw DecisionNoLongerOpen();
        var request = $"{watcher.Call.Key.Replace('/', '-')}-{watcher.Call.StartedAt.Ticks:x}";
        return new(new(root.Project, session, request, watcher.Turn!), execution.Key + "/answer/", AnswerFingerprint(row));
    }

    private static Task<CallRow?> LatestAnswer(FactoryDb db, string runId, string scope, Question question) =>
        db.CallsIn(runId, scope).Where(c => c.Name == AnswerCall && c.Key.StartsWith(question.Prefix) &&
                c.Argument == question.Fingerprint && c.Result != AnswerRejected)
            .OrderByDescending(c => c.StartedAt).ThenByDescending(c => c.Key).FirstOrDefaultAsync();

    private static async Task<bool> IsLegacyReservation(FactoryDb db, string runId, InvocationBlockRef step, Question question)
    {
        var last = await db.Events.Where(e => e.RunId == runId && e.InvocationId == step.Invocation && e.BlockId == step.Block &&
            e.Round == step.Round && e.Detail == question.Fingerprint && (e.Kind == LegacyAnswer || e.Kind == AnswerReleased))
            .OrderByDescending(e => e.Id).Select(e => e.Kind).FirstOrDefaultAsync();
        return last == LegacyAnswer;
    }

    internal async Task<RunInfo> AnswerInInvocation(string runId, InvocationBlockRef step, string answer, string connection,
        Func<InvocationAnswerTarget, string, Task<InvocationAnswerDelivery>> submit)
    {
        if (string.IsNullOrWhiteSpace(answer)) throw new FactoryException(M("Eine Antwort eingeben.", "Enter an answer."));
        answer = answer.Trim();
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        Question question;
        CallRow reservation;
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var root = await OwnedRoot(db, runId, connection);
            question = await CurrentQuestion(db, root, step);
            if (await LatestAnswer(db, runId, step.Invocation, question) != null ||
                await IsLegacyReservation(db, runId, step, question)) throw AnswerUncertain();
            reservation = new()
            {
                Key = question.Prefix + Guid.NewGuid().ToString("N"), InvocationId = step.Invocation, RunId = runId,
                Name = AnswerCall, Argument = question.Fingerprint, State = Digest(answer), StartedAt = UtcNow
            };
            // Write intent before leaving the gate, so stop/continue see unsettled external work.
            db.Calls.Add(reservation);
            await db.SaveChangesAsync();
            sendingAnswers.TryAdd(reservation.Key, 0);
        }
        finally { gate.Release(); }

        try
        {
            InvocationAnswerDelivery delivery;
            try { delivery = await submit(question.Target, answer); }
            catch { delivery = InvocationAnswerDelivery.Unknown; }
            if (delivery is not (InvocationAnswerDelivery.Accepted or InvocationAnswerDelivery.Rejected)) throw AnswerUncertain();
            await using (var db = store.Open())
                await db.Calls.Where(c => c.Key == reservation.Key && c.EndedAt == null)
                    .ExecuteUpdateAsync(set => set.SetProperty(c => c.EndedAt, UtcNow).SetProperty(c => c.Result,
                        delivery == InvocationAnswerDelivery.Accepted ? AnswerAccepted : AnswerRejected));
            if (delivery != InvocationAnswerDelivery.Accepted)
                throw new FactoryException(M("Die Antwort wurde nicht zugestellt. Die Frage und ihre Session erneut prüfen.",
                    "The answer was not delivered. Check the question and its session again."));
        }
        finally { sendingAnswers.TryRemove(reservation.Key, out _); }
        return await Get(runId, false);
    }

    internal async Task<RunInfo> ReviewInvocationAnswer(string runId, InvocationBlockRef step, string connection,
        Func<HumanReviewPrompt, Task<string?>> verifyPerson)
    {
        var (question, reservation) = await Snapshot();
        var subject = $"{step.Block}, round {step.Round}, attempt {step.Attempt}, generation {step.Generation}";
        var reason = await verifyPerson(new("invocation-answer", runId, step.Invocation, subject,
            [$"Session: {question.Target.Session}", $"Question turn: {question.Target.QuestionTurn}", reservation ?? "Legacy reservation"], true));
        if (string.IsNullOrWhiteSpace(reason)) throw ReviewDenied();
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var (fresh, key) = await Read(db);
            if (fresh != question || key != reservation) throw ReviewDenied();
            await using var write = await db.Database.BeginTransactionAsync();
            if (key != null && await db.Calls.Where(c => c.Key == key && c.EndedAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.EndedAt, UtcNow).SetProperty(c => c.Result, AnswerRejected)) != 1)
                throw ReviewDenied();
            Record(db, runId, AnswerReleased, step.Block, step.Round, new("human-host", connection), question.Fingerprint, step.Invocation);
            Record(db, runId, "invocation-answer-reviewed", step.Block, step.Round, new("human-host", connection),
                JsonSerializer.Serialize(new { reservation, session = question.Target.Session, turn = question.Target.QuestionTurn, reason = reason.Trim() }),
                step.Invocation);
            await db.SaveChangesAsync();
            await write.CommitAsync();
        }
        finally { gate.Release(); }
        return await Get(runId, false);

        async Task<(Question, string?)> Snapshot()
        {
            await using var db = store.Open();
            return await Read(db);
        }

        async Task<(Question, string?)> Read(FactoryDb db)
        {
            var root = await OwnedRoot(db, runId, connection);
            var current = await CurrentQuestion(db, root, step);
            var call = await LatestAnswer(db, runId, step.Invocation, current);
            if (call is { EndedAt: null } && !sendingAnswers.ContainsKey(call.Key)) return (current, call.Key);
            if (call == null && await IsLegacyReservation(db, runId, step, current)) return (current, null);
            throw ReviewDenied();
        }
    }

    private async Task ObserveInvocationAnswer(BlockExecution execution, string fingerprint, string answer)
    {
        await using var db = store.Open();
        var prefix = execution.Key + "/answer/";
        var digest = Digest(answer.Trim());
        await db.CallsIn(execution.RunId, execution.InvocationId)
            .Where(c => c.Name == AnswerCall && c.Key.StartsWith(prefix) && c.EndedAt == null &&
                c.Argument == fingerprint && c.State == digest)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.EndedAt, UtcNow).SetProperty(c => c.Result, AnswerAccepted));
    }

    private static FactoryException AnswerUncertain() => new(M("Die Zustellung dieser Antwort ist nicht erneut zulässig. Die Session prüfen.",
        "Do not send this answer again without checking its delivery in the session."));
}
