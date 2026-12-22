using System.Collections.Concurrent;
using System.Security.Cryptography;
using CodeAlta.Plugins.Abstractions;
using Factory.Contracts;

public sealed partial class FactoryPlugin
{
    private sealed record LocalReview(string Action, string Run, string? Invocation, string? Subject, CancellationToken Closed)
    {
        public bool Accepts(HumanReviewPrompt prompt) =>
            !Closed.IsCancellationRequested && Action == prompt.Action && Run == prompt.RunId &&
            (Invocation == prompt.Invocation || Action is "merge-applied" or "merge-not-applied")
                && (Subject == null || Subject == prompt.Subject);
    }

    // Not an approval. A short-lived, single-use link to an actual local UI request.
    // A service RPC alone cannot open a review prompt or supply a positive answer.
    private readonly ConcurrentDictionary<string, LocalReview> localReviews = new();

    private async Task<T> InLocalReview<T>(string action, string run, string? invocation, string? subject, Func<string, Task<T>> call,
        CancellationToken closed = default)
    {
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        localReviews[id] = new(action, run, invocation, subject, closed);
        try { return await call(id); }
        finally { localReviews.TryRemove(id, out _); }
    }

    private static bool FromAgent(PluginAltaCommandContext context) => context.SourceSessionId != null || context.SourceAgentId != null;

    private static void RequireLocalReviewer(PluginAltaCommandContext context)
    {
        if (FromAgent(context)) throw Refused("Diese Prüfung kann keine Agenten-Session anfordern.",
            "An agent or agent session cannot request this review.");
    }

    private Task<RunInfo> LocalInvocationDecision(IFactoryService factory, string run, InvocationBlockRef step, string port, string? note,
        CancellationToken closed) =>
        InLocalReview("invocation-decision", run, step.Invocation,
            $"{step.Block}, round {step.Round}, attempt {step.Attempt}: {port}",
            ticket => factory.DecideInInvocation(run, step, port, note, ticket), closed);

    private Task<RunInfo> LocalAnswerReview(IFactoryService factory, string run, InvocationBlockRef step, CancellationToken closed) =>
        InLocalReview("invocation-answer", run, step.Invocation,
            $"{step.Block}, round {step.Round}, attempt {step.Attempt}, generation {step.Generation}",
            ticket => factory.ReviewInvocationAnswer(run, step, ticket), closed);
}
