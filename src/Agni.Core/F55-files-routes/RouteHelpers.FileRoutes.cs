using Agni.Semantics;

namespace Agni.Core;

internal sealed partial class RouteHelpers
{
    private CoreRouteAnswer FileAnswer(RouteAnswerKind kind, AgniType answer, CoreType type)
    {
        string made = answer.Name;
        string target = Add("target", type, CoreType.Text, value => new CoreGetField(value, made, 0, CoreType.Text, default));
        return kind == RouteAnswerKind.Download
            ? new CoreRouteAnswer(kind, type) { At = target, Detail = Add("shown", type, CoreType.Text, value => new CoreGetField(value, made, 1, CoreType.Text, default)) }
            : new CoreRouteAnswer(kind, type) { At = target };
    }
}
