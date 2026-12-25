using Agni.Runtime;

namespace Agni.Core;

internal sealed partial class CoreMachine
{
    private object ApplyFileRoute(CorePrimitive primitive, object?[] a)
    {
        switch (primitive.Operation)
        {
            case CoreOperation.SiteLink:
            {
                string[] pieces = Texts(a[0]);
                string shape = (string)a[1]!;
                string[] query = Texts(a[2]);
                return SiteLinks.Problem(pieces, shape, query) is { } problem
                    ? throw Stop(StopKind.WebCallRefused, primitive.Span, SiteLinks.Refused(problem))
                    : SiteLinks.Text(pieces, query);
            }

            case CoreOperation.FilesRead:
                return a[0]!;
            default:
                if (FileAccessChecks.Refusal() is { } refusal)
                {
                    throw Stop(StopKind.WebCallRefused, primitive.Span, refusal);
                }

                throw new LimitSignal(CoreRunOutcome.FileAccess, CoreFileRoutes.NotInterpreted);
        }
    }
}
