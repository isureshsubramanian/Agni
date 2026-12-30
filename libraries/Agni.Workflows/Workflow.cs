using System.Collections.ObjectModel;
using System.Diagnostics;

namespace Agni.Workflows;

public readonly record struct WorkflowStep(string From, string Action, string To);

public readonly record struct WorkflowRule(string Name, string State, string? Action = null);

public sealed record WorkflowLimits(int MaxStates, int MaxTransitions, TimeSpan TimeLimit)
{
    public static WorkflowLimits Default { get; } = new(4096, 16384, TimeSpan.FromSeconds(1));
}

public enum WorkflowOutcome { InvalidModel, LimitReached, RuleBroken, NoViolationFound }

public sealed record WorkflowResult(WorkflowOutcome Outcome, WorkflowLimits Limits, int StatesReached,
    int TransitionsExamined, TimeSpan Elapsed, string? Reason, string? BrokenRule, IReadOnlyList<WorkflowStep> Steps);

public static class Workflow
{
    public static WorkflowResult Check(string initial, ReadOnlySpan<string> states, ReadOnlySpan<WorkflowStep> transitions,
        ReadOnlySpan<WorkflowRule> rules, WorkflowLimits? limits = null, CancellationToken cancellationToken = default)
    {
        long start = Stopwatch.GetTimestamp();
        cancellationToken.ThrowIfCancellationRequested();
        WorkflowLimits ceiling = WorkflowLimits.Default;
        limits ??= ceiling;
        int reached = 0, examined = 0;

        WorkflowResult Result(WorkflowOutcome outcome, string? reason = null, string? brokenRule = null,
            IReadOnlyList<WorkflowStep>? steps = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
            if (outcome != WorkflowOutcome.InvalidModel && elapsed >= limits.TimeLimit)
            {
                return new(WorkflowOutcome.LimitReached, limits, reached, examined, elapsed, "Time limit reached.", null, []);
            }

            return new(outcome, limits, reached, examined, elapsed, reason, brokenRule, steps ?? []);
        }

        bool Expired()
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Stopwatch.GetElapsedTime(start) >= limits.TimeLimit;
        }

        if (limits.MaxStates < 1 || limits.MaxStates > ceiling.MaxStates
            || limits.MaxTransitions < 1 || limits.MaxTransitions > ceiling.MaxTransitions
            || limits.TimeLimit <= TimeSpan.Zero || limits.TimeLimit > ceiling.TimeLimit)
        {
            return Result(WorkflowOutcome.InvalidModel, "Limits must be positive and within the supported maximums.");
        }

        if (states.Length > ceiling.MaxStates || transitions.Length > ceiling.MaxTransitions || rules.Length > ceiling.MaxStates)
        {
            return Result(WorkflowOutcome.LimitReached, "Model exceeds 4096 states, 16384 transitions or 4096 rules.");
        }

        var outgoing = new Dictionary<string, List<WorkflowStep>>(StringComparer.Ordinal);
        foreach (string state in states)
        {
            if (Expired())
            {
                return Result(WorkflowOutcome.LimitReached);
            }

            if (!Valid(state) || !outgoing.TryAdd(state, []))
            {
                return Result(WorkflowOutcome.InvalidModel, "State names must be valid and unique.");
            }
        }

        if (!Valid(initial) || !outgoing.ContainsKey(initial) || rules.IsEmpty)
        {
            return Result(WorkflowOutcome.InvalidModel, "Supply a known initial state and at least one rule.");
        }

        var actions = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<WorkflowStep>();
        foreach (WorkflowStep edge in transitions)
        {
            if (Expired())
            {
                return Result(WorkflowOutcome.LimitReached);
            }

            if (!Valid(edge.From) || !Valid(edge.Action) || !Valid(edge.To)
                || !outgoing.TryGetValue(edge.From, out var next) || !outgoing.ContainsKey(edge.To))
            {
                return Result(WorkflowOutcome.InvalidModel, "A transition needs two known states and a valid action.");
            }

            actions.Add(edge.Action);
            if (seen.Add(edge))
            {
                next.Add(edge);
            }
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var forbidden = new Dictionary<(string State, string? Action), string>();
        foreach (WorkflowRule rule in rules)
        {
            if (Expired())
            {
                return Result(WorkflowOutcome.LimitReached);
            }

            if (!Valid(rule.Name) || !names.Add(rule.Name) || !Valid(rule.State) || !outgoing.ContainsKey(rule.State)
                || rule.Action is not null && (!Valid(rule.Action) || !actions.Contains(rule.Action))
                || !forbidden.TryAdd((rule.State, rule.Action), rule.Name))
            {
                return Result(WorkflowOutcome.InvalidModel, "Rules must be unique and refer to known states and actions.");
            }
        }

        var parent = new Dictionary<string, WorkflowStep>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(initial);
        reached = 1;
        if (forbidden.TryGetValue((initial, null), out string? broken))
        {
            return Result(WorkflowOutcome.RuleBroken, brokenRule: broken);
        }

        while (queue.TryDequeue(out string? state))
        {
            foreach (WorkflowStep edge in outgoing[state])
            {
                if (Expired() || examined == limits.MaxTransitions)
                {
                    return Result(WorkflowOutcome.LimitReached, "Transition limit reached.");
                }

                examined++;
                if (forbidden.TryGetValue((state, edge.Action), out broken))
                {
                    return Result(WorkflowOutcome.RuleBroken, brokenRule: broken, steps: Path(parent, edge, cancellationToken));
                }

                if (edge.To == initial || parent.ContainsKey(edge.To))
                {
                    continue;
                }

                if (reached == limits.MaxStates)
                {
                    return Result(WorkflowOutcome.LimitReached, "State limit reached.");
                }

                parent.Add(edge.To, edge);
                reached++;
                if (forbidden.TryGetValue((edge.To, null), out broken))
                {
                    return Result(WorkflowOutcome.RuleBroken, brokenRule: broken, steps: Path(parent, edge, cancellationToken));
                }

                queue.Enqueue(edge.To);
            }
        }

        return Result(WorkflowOutcome.NoViolationFound);
    }

    private static bool Valid(string? name) => name is { Length: > 0 and <= 64 }
        && name.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

    private static ReadOnlyCollection<WorkflowStep> Path(Dictionary<string, WorkflowStep> parent, WorkflowStep last,
        CancellationToken cancellationToken)
    {
        List<WorkflowStep> steps = [last];
        while (parent.TryGetValue(last.From, out last))
        {
            cancellationToken.ThrowIfCancellationRequested();
            steps.Add(last);
        }

        steps.Reverse();
        return steps.AsReadOnly();
    }
}
