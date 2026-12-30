using Agni.TestRunner;
using Agni.Workflows;

namespace Agni.Tests.Bounded;

internal static class WorkflowRows
{
    internal static void CheckBounds(CancellationToken cancellationToken)
    {
        string[] states = ["open", "waiting", "closed", "done"];
        WorkflowStep wait = new("open", "wait", "waiting");
        WorkflowStep close = new("open", "close", "closed");
        WorkflowStep finish = new("closed", "finish", "done");
        WorkflowStep back = new("waiting", "back", "open");
        WorkflowStep later = new("waiting", "later", "closed");
        WorkflowRule closed = new("closed-is-final", "closed", "finish");
        WorkflowRule never = new("never-done", "done");
        var limits = WorkflowLimits.Default;
        (string Case, WorkflowStep[] Edges, WorkflowRule Rule, WorkflowLimits Bounds, WorkflowOutcome Expected,
            int Reached, int Examined, string[] Witness)[] rows =
        [
            ("shortest", [wait, later, close, finish], closed, limits, WorkflowOutcome.RuleBroken, 3, 4, ["close", "finish"]),
            ("forbidden destination", [wait, later, close, finish], never, limits, WorkflowOutcome.RuleBroken, 4, 4, ["close", "finish"]),
            ("initial", [], new("invalid-start", "open"), limits, WorkflowOutcome.RuleBroken, 1, 0, []),
            ("return to start", [wait, back], new("no-return", "waiting", "back"), limits, WorkflowOutcome.RuleBroken, 2, 2, ["wait", "back"]),
            ("tie in supplied order", [wait, close, new("waiting", "end", "done"), finish], never, limits,
                WorkflowOutcome.RuleBroken, 4, 3, ["wait", "end"]),
            ("cycle and unreachable action", [wait, back, wait, finish], closed, limits with { MaxStates = 2, MaxTransitions = 2 },
                WorkflowOutcome.NoViolationFound, 2, 2, []),
            ("state limit", [wait, later, finish], never, limits with { MaxStates = 2 }, WorkflowOutcome.LimitReached, 2, 2, []),
            ("transition limit", [wait, back, later, finish], never, limits with { MaxTransitions = 1 },
                WorkflowOutcome.LimitReached, 2, 1, []),
            ("unknown state", [new("open", "move", "unknown")], never, limits, WorkflowOutcome.InvalidModel, 0, 0, []),
            ("unknown action", [wait], closed, limits, WorkflowOutcome.InvalidModel, 0, 0, []),
            ("invalid action", [new("open", "move\n", "done")], never, limits, WorkflowOutcome.InvalidModel, 0, 0, []),
            ("invalid bounds", [], never, limits with { MaxStates = 0 }, WorkflowOutcome.InvalidModel, 0, 0, []),
            ("invalid time limit", [], never, limits with { TimeLimit = TimeSpan.Zero }, WorkflowOutcome.InvalidModel, 0, 0, []),
        ];

        foreach (var row in rows)
        {
            var result = Workflow.Check("open", states, row.Edges, [row.Rule], row.Bounds, cancellationToken);
            Check.Equal(row.Expected, result.Outcome, row.Case);
            Check.Equal(row.Bounds, result.Limits, row.Case);
            Check.Equal((row.Reached, row.Examined), (result.StatesReached, result.TransitionsExamined), row.Case);
            Check.SameItems(row.Witness, result.Steps.Select(step => step.Action), row.Case);
            Check.Equal(row.Expected == WorkflowOutcome.RuleBroken ? row.Rule.Name : null, result.BrokenRule, row.Case);
            Check.Equal(row.Expected is WorkflowOutcome.LimitReached or WorkflowOutcome.InvalidModel, result.Reason is not null, row.Case);
        }

        Check.Equal(WorkflowOutcome.InvalidModel, Workflow.Check("open", states, [], [], limits, cancellationToken).Outcome);
        Check.Equal(WorkflowOutcome.InvalidModel, Workflow.Check("open", states, [], [never, never], limits, cancellationToken).Outcome);
        Check.Equal(WorkflowOutcome.LimitReached, Workflow.Check("open", states, new WorkflowStep[16385], [never], limits, cancellationToken).Outcome);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.Cancel();
        try
        {
            Workflow.Check("open", states, [], [never], limits, stop.Token);
            Check.Fail("cancelled model check returned a result");
        }
        catch (OperationCanceledException error)
        {
            Check.Equal(stop.Token, error.CancellationToken);
        }
    }
}
