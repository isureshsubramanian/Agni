using System.Globalization;
using System.Text;

namespace Agni.Core;

public static partial class CorePrinter
{
    public static string Print(CoreProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        var text = new StringBuilder();
        DataTypes(text, program);
        foreach (CoreFunction function in program.Functions.Concat(program.Tests))
        {
            text.Append(Print(function)).Append('\n');
        }

        return text.ToString();
    }

    public static string Print(CoreFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        var text = new StringBuilder();
        string head = function.Kind == CoreFunctionKind.Test ? "test \"" + function.Name + "\""
            : (function.IsAsync ? "async fn " : "fn ") + function.Name
                + (function.TypeParameters.Count > 0 ? "<" + string.Join(", ", function.TypeParameters.Select(static t => t.Name)) + ">" : "");
        text.Append(head).Append('(')
            .AppendJoin(", ", function.Parameters.Select(ParameterText))
            .Append(") -> ").Append(function.ReturnType).Append('\n');
        foreach (CoreLocal local in function.Locals.Skip(function.Parameters.Count))
        {
            text.Append("  local ").Append(local.Kind.ToString().ToLowerInvariant()).Append(' ')
                .Append(local.Name).Append(": ").Append(local.Type).Append('\n');
        }

        Statements(text, function.Body, 1);
        return text.ToString();
    }

    public static string Print(CoreStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);
        var text = new StringBuilder();
        Statement(text, statement, 0);
        return text.ToString().TrimEnd('\n');
    }

    public static string Print(CoreExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var text = new StringBuilder();
        Expression(text, expression);
        return text.ToString();
    }

    private static void Statements(StringBuilder text, IReadOnlyList<CoreStatement> statements, int depth)
    {
        foreach (CoreStatement statement in statements)
        {
            Statement(text, statement, depth);
        }
    }

    private static void Statement(StringBuilder text, CoreStatement statement, int depth)
    {
        text.Append(' ', depth * 2);
        switch (statement)
        {
            case CoreSet set:
                text.Append("set ").Append(set.Local.Name).Append(" = ");
                Expression(text, set.Value);
                text.Append('\n');
                break;
            case CoreDo run:
                text.Append("do ");
                Expression(text, run.Value);
                text.Append('\n');
                break;
            case CoreIf choice:
                text.Append("if ");
                Expression(text, choice.Condition);
                text.Append('\n');
                Statements(text, choice.Then, depth + 1);
                if (choice.Else.Count > 0)
                {
                    text.Append(' ', depth * 2).Append("else\n");
                    Statements(text, choice.Else, depth + 1);
                }

                break;
            case CoreYield item:
                text.Append("yield ");
                Expression(text, item.Value);
                text.Append('\n');
                break;
            case CoreSequenceLoop loop:
                text.Append("for #").Append(loop.Id.ToString(CultureInfo.InvariantCulture)).Append(' ')
                    .Append(loop.Item?.Name ?? "_").Append(" in ");
                Expression(text, loop.Source);
                text.Append('\n');
                Statements(text, loop.Before, depth + 1);
                Statements(text, loop.Body, depth + 1);
                break;
            case CoreLoop loop:
                text.Append("loop #").Append(loop.Id.ToString(CultureInfo.InvariantCulture)).Append('\n');
                if (loop.Before.Count > 0)
                {
                    text.Append(' ', (depth + 1) * 2).Append("before\n");
                    Statements(text, loop.Before, depth + 2);
                }

                text.Append(' ', (depth + 1) * 2).Append("while ");
                Expression(text, loop.Condition);
                text.Append('\n');
                Statements(text, loop.Body, depth + 1);
                if (loop.Next.Count > 0)
                {
                    text.Append(' ', (depth + 1) * 2).Append("next\n");
                    Statements(text, loop.Next, depth + 2);
                }

                break;
            case CoreJump jump:
                text.Append(jump.Kind.ToString().ToLowerInvariant());
                if (jump.Loop is { } id)
                {
                    text.Append(" #").Append(id.ToString(CultureInfo.InvariantCulture));
                }

                if (jump.Value is not null)
                {
                    text.Append(' ');
                    Expression(text, jump.Value);
                }

                text.Append('\n');
                break;
            case CoreCheck check:
                text.Append(check.Proved ? "check proved " : "check ").Append(check.Kind.ToString().ToLowerInvariant()).Append(' ');
                Expression(text, check.Condition);
                text.Append('\n');
                break;
            case CoreProof proof:
                text.Append("proof ").Append(proof.Kind.ToString().ToLowerInvariant()).Append(' ').Append(proof.Text).Append('\n');
                Statements(text, proof.Steps, depth + 1);
                break;
            default:
                throw new ArgumentException($"Unknown core statement {statement.GetType().Name}.", nameof(statement));
        }
    }

    private static void Expression(StringBuilder text, CoreExpression expression)
    {
        switch (expression)
        {
            case CoreConstant constant:
                text.Append(constant.Type.Kind == CoreTypeKind.Text
                    ? "\"" + ((string)constant.Value).Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal) + "\""
                    : CoreText.Of(constant.Value, constant.Type));
                break;
            case CoreRead read:
                text.Append(read.Local.Name);
                break;
            case CorePrimitive primitive:
                text.Append('(').Append(primitive.Operation);
                foreach (CoreExpression argument in primitive.Arguments)
                {
                    text.Append(' ');
                    Expression(text, argument);
                }

                text.Append(')');
                break;
            case CoreInterfaceCall dispatch:
                text.Append("(interface-call ").Append(dispatch.Interface).Append('.').Append(dispatch.Member).Append(' ');
                Expression(text, dispatch.Target);
                foreach (CoreExpression argument in dispatch.Arguments)
                {
                    text.Append(' ');
                    Expression(text, argument);
                }

                text.Append(')');
                break;
            case CoreCall call:
                text.Append("(call ").Append(call.Function);
                if (call.TypeArguments.Count > 0)
                {
                    text.Append('<').AppendJoin(", ", call.TypeArguments.Select(static t => t.Name)).Append('>');
                }

                foreach (CoreExpression argument in call.Arguments)
                {
                    text.Append(' ');
                    Expression(text, argument);
                }

                text.Append(')');
                break;
            case CoreForeignCall foreign:
                text.Append("(foreign ").Append(foreign.Target.FullMemberName);
                foreach (CoreExpression argument in foreign.Arguments)
                {
                    text.Append(' ');
                    Expression(text, argument);
                }

                text.Append(')');
                break;
            case CoreFunctionValue made:
                text.Append("(fn ").Append(made.Function);
                if (made.TypeArguments.Count > 0)
                {
                    text.Append('<').AppendJoin(", ", made.TypeArguments.Select(static t => t.Name)).Append('>');
                }

                if (made.Captures is not null)
                {
                    text.Append(' ');
                    Expression(text, made.Captures);
                }

                text.Append(')');
                break;
            case CoreChoose choose:
                text.Append("(choose ");
                Expression(text, choose.Condition);
                text.Append(' ');
                Expression(text, choose.WhenTrue);
                text.Append(' ');
                Expression(text, choose.WhenFalse);
                text.Append(')');
                break;
            default:
                if (!DataExpression(text, expression) && !ReferenceExpression(text, expression) && !AwaitExpression(text, expression)
                    && !DatabaseExpression(text, expression))
                {
                    throw new ArgumentException($"Unknown core expression {expression.GetType().Name}.", nameof(expression));
                }

                break;
        }
    }
}
