using Agni.Core;
using Agni.Runtime;

namespace Agni.Emit;

internal static class RouteTableWriter
{
    public const string MethodName = "RouteTable";

    public static void Write(CodeGenContext context, ClassWriter type)
    {
        CoreProgram program = context.Program;
        if (program.Routes.Count == 0)
        {
            return;
        }

        MethodWriter routes = type.DefineMethod(MethodName, ClrType.AgniText, []);
        routes.LoadText(Text(program));
        routes.Return();
    }

    public static string Text(CoreProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        return new WebRouteTable([.. program.Routes.Select(route => route.Shape with { Place = program.Locate(route.Span) })]).Write();
    }
}
