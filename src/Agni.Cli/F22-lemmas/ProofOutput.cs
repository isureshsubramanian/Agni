using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Obligations;
using Agni.Semantics;

namespace Agni.Cli;

internal static class ProofOutput
{
    public static string Count(VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.ProofSteps.Count == 0)
        {
            return string.Empty;
        }

        int proved = report.ProofSteps.Count(static s => s.Proved);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"; {proved} of {report.ProofSteps.Count} proof {(report.ProofSteps.Count == 1 ? "step" : "steps")} proved");
    }

    public static string Text(VerificationReport report, IReadOnlyList<HoleView> holes)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(holes);
        var text = new StringBuilder();
        foreach (ProofStepVerdict step in report.ProofSteps)
        {
            text.Append(step.Proved ? VerifyCommand.ProvedWord + "    " : VerifyCommand.NotSureWord + "  ").Append(step.Function).Append("  ").Append(step.Text).Append('\n');
            if (step.Kind == ProofStepKind.Hole && holes.FirstOrDefault(h => h.Span == step.Span) is { } hole)
            {
                text.Append("          goal: ").Append(hole.Goal.Count == 0 ? "nothing is promised here (no 'ensures' line)" : string.Join(" and ", hole.Goal)).Append('\n');
                foreach (string fact in hole.Known)
                {
                    text.Append("          known: ").Append(fact).Append('\n');
                }

                if (hole.Known.Count == 0)
                {
                    text.Append("          known: nothing yet\n");
                }

                continue;
            }

            if (!step.Proved)
            {
                text.Append("          ").Append(step.Reason).Append('\n');
            }
        }

        return text.ToString();
    }

    public static void WriteJson(Utf8JsonWriter writer, CoreProgram program, VerificationReport report, IReadOnlyList<HoleView> holes)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(holes);
        writer.WriteStartArray("proofSteps");
        foreach (ProofStepVerdict step in report.ProofSteps)
        {
            writer.WriteStartObject();
            writer.WriteString("function", step.Function);
            writer.WriteString("id", VerifyCommand.StableId(program, step.Function));
            writer.WriteString("kind", step.Kind switch
            {
                ProofStepKind.CalcStep => "calc-step",
                ProofStepKind.Assert => "assert",
                ProofStepKind.Hole => "hole",
                _ => "lemma-call",
            });
            if (step.Position > 0)
            {
                writer.WriteNumber("position", step.Position);
            }

            writer.WriteString("text", step.Text);
            LinePosition position = program.Source.GetPosition(Math.Min(step.Span.Start, program.Source.Text.Length));
            writer.WriteNumber("line", position.Line);
            writer.WriteNumber("column", position.Column);
            writer.WriteString("verdict", step.Proved ? VerifyCommand.ProvedWord : VerifyCommand.NotSureWord);
            writer.WriteString("reason", step.Reason);
            VerifyCommand.WriteReasonCode(writer, step.Reason);
            if (step.Kind == ProofStepKind.Hole && holes.FirstOrDefault(h => h.Span == step.Span) is { } hole)
            {
                writer.WriteStartArray("goal");
                foreach (string goal in hole.Goal)
                {
                    writer.WriteStringValue(goal);
                }

                writer.WriteEndArray();
                writer.WriteStartArray("known");
                foreach (string fact in hole.Known)
                {
                    writer.WriteStringValue(fact);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }
}
