using System.Collections.Immutable;
using Agni.Runtime;

namespace Agni.Core;

internal sealed partial class CoreMachine
{
    private object ApplyWebCall(CorePrimitive primitive, object?[] a)
    {
        switch (primitive.Operation)
        {
            case CoreOperation.WebAddressText:
            {
                string site = (string)a[0]!;
                string[] pieces = Texts(a[1]);
                string[] query = Texts(a[2]);
                return WebAddressParts.WholeProblem(site, pieces, query) is { } problem
                    ? throw Stop(StopKind.WebCallRefused, primitive.Span, WebAddressParts.Refused(problem))
                    : WebAddressParts.Text(site, pieces, query);
            }

            case CoreOperation.WebCall:
                if (WebCallChecks.Refusal((string)a[0]!) is { } refusal)
                {
                    throw Stop(StopKind.WebCallRefused, primitive.Span, refusal);
                }

                return WebCallChecks.NotSent((string)a[1]!, Texts(a[2]), Texts(a[3]), (string)a[4]!, (bool)a[5]!) is not null
                    ? CallAnswer.Make(CallAnswer.NotSent, string.Empty)
                    : throw new LimitSignal(CoreRunOutcome.WebCall, CoreWebCalls.NotInterpreted);
            case CoreOperation.WebAnswerKind:
                return CallAnswer.KindOf((string)a[0]!);
            case CoreOperation.WebAnswerStatus:
                return CallAnswer.StatusOf((string)a[0]!);
            default:
                return CallAnswer.BodyOf((string)a[0]!);
        }
    }

    private static string[] Texts(object? list) => [.. ((ImmutableList<object?>)list!).Select(static item => (string)item!)];
}
