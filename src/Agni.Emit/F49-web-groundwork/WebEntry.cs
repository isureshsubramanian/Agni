using System.Reflection.Metadata;
using Agni.Core;
using Agni.Runtime;

namespace Agni.Emit;

internal static partial class WebEntry
{
    public const string ClassName = "$web";

    public const string MethodName = "Answer";

    private const string CallName = "Agni.Runtime.WebCall";

    private const string AskerName = "Agni.Runtime.CurrentAsker";

    private const int Compared = 4;

    public static bool IsCall(ClrType type) => type.Kind == ClrTypeKind.Named && type.Key == CallName;

    public static string? Problem(CoreProgram program)
    {
        foreach (string name in program.Handlers)
        {
            if (program.Functions.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal)) is not { } handler)
            {
                return "The handler '" + name + "' is not a function of this program.";
            }

            if (!handler.IsPublic || handler.Kind != CoreFunctionKind.Function || handler.IsSequence || handler.IsLemma || handler.IsPromise
                || handler.TypeParameters.Count != 0 || handler.Parameters.Any(static p => p.Kind == CoreLocalKind.MutParameter)
                || IsKeeperPart(program, handler))
            {
                return "The function '" + name + "' cannot answer requests.";
            }
        }

        return null;
    }

    private static bool IsKeeperPart(CoreProgram program, CoreFunction handler) =>
        handler.Parameters.Count != 0 && string.Equals(handler.Parameters[0].Name, KeeperTypeWriter.ReceiverName, StringComparison.Ordinal)
        && program.DataTypes.Any(type => type.IsKeeper && string.Equals(type.Name, handler.Parameters[0].Type.Name, StringComparison.Ordinal));

    public static void Write(CodeGenContext context, ProgramWriter writer, ClassWriter main)
    {
        CoreProgram program = context.Program;
        if (program.Handlers.Count == 0 && program.StaticFiles.Count == 0)
        {
            return;
        }

        ReferenceCatalog catalog = context.Catalog!;
        ClrType call = Found(catalog.FindType(CallName));
        ClrType task = AsyncCode.TaskOf(catalog, ClrType.Void);
        ClassWriter type = writer.DefineStaticClass(writer.RootNamespace, ClassName, main.Document!);
        RouteTableWriter.Write(context, type);
        AccountsWriter.Write(context, type);
        var routes = new List<MethodWriter>();
        foreach (string name in program.Handlers)
        {
            routes.Add(WriteRoute(context, type, program.Functions.First(f => string.Equals(f.Name, name, StringComparison.Ordinal)), routes.Count, call, task));
        }

        MethodWriter answer = type.DefineAsyncMethod(MethodName, task, [new NamedParameter("route", ClrType.AgniInt), new NamedParameter("call", call)]);
        WriteChoice(answer, catalog, routes, 0, routes.Count);
        answer.LoadArgument(0);
        answer.Call(Found(catalog.FindMethod(call, "NoRoute", [ClrType.AgniInt])));
        answer.Return();
        WriteParts(context, type, call);
    }

    private static MethodWriter WriteRoute(CodeGenContext context, ClassWriter type, CoreFunction handler, int number, ClrType call, ClrType task)
    {
        ReferenceCatalog catalog = context.Catalog!;
        MethodWriter route = type.DefineAsyncMethod(
            "$route$" + number.ToString(System.Globalization.CultureInfo.InvariantCulture), task, [new NamedParameter("call", call)]);
        route.IsAssemblyOnly = true;
        if (number < context.Program.Routes.Count && context.Program.Routes[number] is { } shape)
        {
            route.LoadArgument(0);
            route.LoadText(CurrentAsker.RouteShape(shape.Shape.Method, shape.Shape.Pieces));
            route.Call(Found(catalog.FindMethod(Found(catalog.FindType(AskerName)), "Enter", [call, ClrType.AgniText])));
        }

        for (int i = 0; i < handler.Parameters.Count; i++)
        {
            route.LoadArgument(0);
            route.LoadInt32(i);
            route.Call(Found(catalog.FindMethod(call, "Input", [ClrType.Runtime("System", "Int32")])));
            route.UnboxAny(CodeGenerator.ClrTypeOf(handler.Parameters[i].Type));
        }

        route.Call(context.Entries.TryGetValue(handler.Name, out MethodWriter? entry) ? entry : context.Methods[handler.Name]);
        ClrType result = CodeGenerator.ClrTypeOf(handler.ReturnType);
        if (handler.IsAsync)
        {
            AsyncCode.WriteWait(route, catalog, CoreWait.Task, result);
        }

        LocalSlot given = route.DeclareLocal(ClrType.AnyObject, null);
        if (result.IsVoid)
        {
            route.Emit(ILOpCode.Ldnull);
        }
        else if (result.IsValueType)
        {
            route.Box(result);
        }

        route.StoreLocal(given);
        route.LoadArgument(0);
        route.LoadLocal(given);
        route.Call(Found(catalog.FindMethod(call, "Give", [ClrType.AnyObject])));
        route.Return();
        return route;
    }

    private static void WriteChoice(MethodWriter answer, ReferenceCatalog catalog, List<MethodWriter> routes, int first, int past)
    {
        if (past - first > Compared)
        {
            int middle = first + (past - first) / 2;
            CodeLabel upper = answer.DefineLabel();
            CodeLabel after = answer.DefineLabel();
            answer.LoadArgument(0);
            answer.LoadInt(middle);
            answer.Branch(ILOpCode.Bge, upper);
            WriteChoice(answer, catalog, routes, first, middle);
            answer.Branch(ILOpCode.Br, after);
            answer.MarkLabel(upper);
            WriteChoice(answer, catalog, routes, middle, past);
            answer.MarkLabel(after);
            return;
        }

        for (int i = first; i < past; i++)
        {
            CodeLabel next = answer.DefineLabel();
            answer.LoadArgument(0);
            answer.LoadInt(i);
            answer.Branch(ILOpCode.Bne_un, next);
            answer.LoadArgument(1);
            answer.Call(routes[i]);
            AsyncCode.WriteWait(answer, catalog, CoreWait.Task, ClrType.Void);
            answer.Return();
            answer.MarkLabel(next);
        }
    }

    private static T Found<T>(Outcome<T> outcome) where T : class =>
        outcome.Succeeded ? outcome.Value : throw new InvalidOperationException(string.Join(" ", outcome.Problems));
}
