using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Web.Tests.Groundwork;

internal static class WebEntryTests
{
    private static readonly string s_source = CompiledCode.Sample("handlers");

    private static readonly string[] s_handlers = ["hello", "add", "place", "quiet", "share", "half"];

    [Test]
    private static async Task Every_handler_is_called_with_its_own_values(CancellationToken cancellationToken)
    {
        using CompiledCode code = await CompiledCode.CompileHandlers("handlers", s_source, s_handlers, cancellationToken).ConfigureAwait(false);
        object order = code.Make("Order", "tea", 3L);
        (long Route, object?[] Inputs, string? Answer)[] rows =
        [
            (0, [], "hello"),
            (1, [2L, 3L], "5"),
            (2, [order, false], "AgniOk`2 Order tea 3"),
            (2, [order, true], "AgniErr`2 no"),
            (3, ["x"], null),
            (4, [10L, 4L], "2"),
            (5, [10L], "100"),
        ];
        foreach (var row in rows)
        {
            (ContainedStop? stop, Call call) = await Ask(code, row.Route, row.Inputs).ConfigureAwait(false);
            Check.True(stop is null && call.Given == 1, "route " + row.Route + ": " + stop?.Message);
            Check.Equal(row.Answer, call.Answer is null ? null : Shown(call.Answer), "route " + row.Route);
        }
    }

    [Test]
    private static async Task A_handler_checks_what_it_is_given(CancellationToken cancellationToken)
    {
        using CompiledCode code = await CompiledCode.CompileHandlers("checked", s_source, s_handlers, cancellationToken).ConfigureAwait(false);
        foreach ((long route, object?[] inputs, StopKind kind) in new (long, object?[], StopKind)[]
        {
            (4, [10L, 0L], StopKind.RequiresBroken),
            (5, [0L], StopKind.RangeRuleBroken),
            (2, [code.Make("Order", "tea", 1001L), false], StopKind.RangeRuleBroken),
            (1, [long.MaxValue, 1L], StopKind.Overflow),
        })
        {
            (ContainedStop? stop, Call call) = await Ask(code, route, inputs).ConfigureAwait(false);
            Check.Equal(kind, stop?.Kind, "route " + route);
            Check.Equal(0, call.Given, "answers of route " + route);
        }
    }

    [Test]
    private static async Task Only_plain_functions_can_answer(CancellationToken cancellationToken)
    {
        string route = CompiledCode.Sample("route");
        string many = string.Concat(Enumerable.Range(0, 300).Select(i => route.Replace("r0", "r" + i, StringComparison.Ordinal).Replace("return 0", "return " + i, StringComparison.Ordinal)));
        using CompiledCode code = await CompiledCode.CompileHandlers("many", many, [.. Enumerable.Range(0, 300).Select(static i => "r" + i)], cancellationToken).ConfigureAwait(false);
        for (long i = 0; i < 300; i++)
        {
            Check.Equal(i, (long)(await Ask(code, i, []).ConfigureAwait(false)).Call.Answer!, "route " + i);
        }

        foreach (long outside in new[] { -1L, 300L, long.MaxValue, long.MinValue })
        {
            string error = string.Empty;
            try
            {
                await Ask(code, outside, []).ConfigureAwait(false);
            }
            catch (ArgumentOutOfRangeException refused)
            {
                error = refused.Message;
            }

            Check.Contains("no route with this number", error);
        }

        foreach (string handler in new[] { "hidden", "any", "change", "missing", "Box.drop" })
        {
            string message = string.Empty;
            try
            {
                using CompiledCode never = await CompiledCode.CompileHandlers("refused", CompiledCode.Sample("refused"), [handler], cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException refused)
            {
                message = refused.Message;
            }

            Check.Contains("'" + handler + "'", message);
        }
    }

    [Test]
    private static Task Function_values_still_cannot_cross_the_border(CancellationToken cancellationToken)
    {
        foreach (string source in new[]
        {
            CompiledCode.Sample("border"),
            "foreign \"System.Threading.SpinWait\" {\n    fn SpinUntil(condition: fn() -> Bool)\n}\n",
        })
        {
            cancellationToken.ThrowIfCancellationRequested();
            CheckedFile file = Checker.Check(Parser.Parse(new SourceFile("border.agni", source)));
            Check.Contains("AGNI3565", DiagnosticText.Format(file.AllDiagnostics));
        }

        return Task.CompletedTask;
    }

    private static string Shown(object value) => value is string or long
        ? value.ToString()!
        : value.GetType().Name + string.Concat(value.GetType().GetProperties().Select(property => property.GetValue(value))
            .Concat(value.GetType().GetFields().Where(static field => !field.IsStatic).Select(field => field.GetValue(value))).Select(static part => " " + Shown(part!)));

    private static async Task<(ContainedStop? Stop, Call Call)> Ask(CompiledCode code, long route, object?[] inputs)
    {
        var call = new Call(inputs);
        ContainedStop? stop = await ContainedWork.Run(() => code.CallAsync("Answer", route, call)).ConfigureAwait(false);
        return (stop, call);
    }

    private sealed class Call(object?[] inputs) : WebCall
    {
        public object? Answer { get; private set; }

        public int Given { get; private set; }

        public override object? Input(int parameter) => inputs[parameter];

        public override void Give(object? answer)
        {
            Answer = answer;
            Given++;
        }
    }
}
