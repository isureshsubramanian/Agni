using Agni.Runtime;

namespace Agni.Core;

internal sealed partial class CoreMachine
{
    private static object ApplyWebTest(CoreOperation operation, object?[] a) => operation switch
    {
        CoreOperation.WebTestStatus => WebTestAnswer.StatusOf((string)a[0]!),
        CoreOperation.WebTestText => WebTestAnswer.TextOf((string)a[0]!),
        CoreOperation.WebTestHeaders => WebTestAnswer.HeadersOf((string)a[0]!),
        CoreOperation.WebTestHeader => WebTestAnswer.Header((string)a[0]!, (string)a[1]!),
        CoreOperation.WebTestProblem => WebTestAnswer.Problem((string)a[0]!),
        _ => throw new LimitSignal(CoreRunOutcome.WebCall, CoreWebTests.NotInterpreted),
    };
}
