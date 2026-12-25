using System.Reflection.Metadata;
using Agni.Core;

namespace Agni.Emit;

internal static class AsyncCode
{
    private const string TaskName = "System.Threading.Tasks.Task";
    private const string ValueTaskName = "System.Threading.Tasks.ValueTask";
    private const string HelpersName = "System.Runtime.CompilerServices.AsyncHelpers";

    public static MethodWriter DefineFunction(ClassWriter type, ReferenceCatalog catalog, CoreFunction function, NamedParameter[] parameters, string? name = null) =>
        function.IsAsync
            ? type.DefineAsyncMethod(name ?? function.Name, TaskOf(catalog, CodeGenerator.ClrTypeOf(function.ReturnType)), parameters)
            : type.DefineMethod(name ?? function.Name, CodeGenerator.ClrTypeOf(function.ReturnType), parameters);

    public static ClrType TaskOf(ReferenceCatalog catalog, ClrType result) => WaitTypeOf(catalog, CoreWait.Task, result);

    public static ClrType WaitTypeOf(ReferenceCatalog catalog, CoreWait wait, ClrType result)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(result);
        string name = wait == CoreWait.ValueTask ? ValueTaskName : TaskName;
        Outcome<ClrType> type = result.IsVoid ? catalog.FindType(name) : catalog.FindGenericType(name, [result]);
        return type.Succeeded ? type.Value : throw new InvalidOperationException(string.Join(" ", type.Problems));
    }

    public static ClrType StartedOf(CoreType started)
    {
        ArgumentNullException.ThrowIfNull(started);
        ClrType result = CodeGenerator.ClrTypeOf(started.Arguments[0]);
        return result.IsVoid
            ? ClrType.Runtime("System.Threading.Tasks", "Task")
            : ClrType.GenericInstance(ClrType.Runtime("System.Threading.Tasks", "Task`1"), [result]);
    }

    public static ClrType WorkOf(ReferenceCatalog catalog, ClrType result) =>
        ClrType.GenericInstance(ClrType.Runtime("System", "Func`1"), [TaskOf(catalog, result)]);

    public static MethodTarget StartMethod(ReferenceCatalog catalog, bool waits, ClrType result)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(result);
        Outcome<ClrType> owner = catalog.FindType("Agni.Runtime.AgniParallel");
        if (!owner.Succeeded)
        {
            throw new InvalidOperationException(string.Join(" ", owner.Problems));
        }

        string name = waits ? "StartAsync" : "Start";
        if (result.IsVoid)
        {
            ClrType work = waits ? WorkOf(catalog, result) : ClrType.Runtime("System", "Action");
            return Find(catalog, owner.Value, name, [work]);
        }

        ClrType open = ClrType.MethodParameter(0);
        ClrType given = waits ? TaskOf(catalog, open) : open;
        ClrType openWork = ClrType.GenericInstance(ClrType.Runtime("System", "Func`1"), [given]);
        Outcome<MethodTarget> start = catalog.FindGenericMethod(owner.Value, name, [result], [openWork]);
        return start.Succeeded ? start.Value : throw new InvalidOperationException(string.Join(" ", start.Problems));
    }

    public static void WriteWait(MethodWriter method, ReferenceCatalog catalog, CoreWait wait, ClrType result, bool endsWithRequest = false)
    {
        ArgumentNullException.ThrowIfNull(method);
        ClrType started = WaitTypeOf(catalog, wait, result);
        if (wait == CoreWait.ValueTask)
        {
            LocalSlot slot = method.DeclareLocal(started, null);
            method.StoreLocal(slot);
            method.LoadLocalAddress(slot);
            method.Call(Find(catalog, started, "AsTask", []));
            started = TaskOf(catalog, result);
        }

        if (endsWithRequest)
        {
            method.Call(RequestWaits.UntilMethod(catalog, result));
        }

        ClrType task = TaskOf(catalog, ClrType.Void);
        if (result.IsVoid)
        {
            method.Call(Find(catalog, Helpers(catalog), "Await", [task]));
            return;
        }

        method.Emit(ILOpCode.Dup);
        method.Call(Find(catalog, Helpers(catalog), "Await", [task]));
        method.Call(Find(catalog, started, "get_Result", []));
    }

    public static void WriteEntry(ClassWriter type, ReferenceCatalog catalog, CodeGenLibrary library, MethodWriter main, ProgramWriter writer)
    {
        Outcome<ClrType> program = catalog.FindType("Agni.Runtime.AsyncProgram");
        if (!program.Succeeded)
        {
            throw new InvalidOperationException(string.Join(" ", program.Problems));
        }

        MethodWriter entry = type.DefineMethod("Main", ClrType.Void, []);
        entry.Call(library.UseUtf8);
        entry.Call(main);
        entry.Call(Find(catalog, program.Value, "Wait", [TaskOf(catalog, ClrType.Void)]));
        entry.Return();
        writer.SetEntryPoint(entry);
    }

    public static void WriteWaitForExitCode(MethodWriter entry, ReferenceCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Outcome<ClrType> program = catalog.FindType("Agni.Runtime.AsyncProgram");
        if (!program.Succeeded)
        {
            throw new InvalidOperationException(string.Join(" ", program.Problems));
        }

        entry.Call(Find(catalog, program.Value, "WaitForExitCode", [TaskOf(catalog, ClrType.AgniInt)]));
    }

    public static void WriteWaitForTest(MethodWriter entry, ReferenceCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Outcome<ClrType> program = catalog.FindType("Agni.Runtime.AsyncProgram");
        if (!program.Succeeded)
        {
            throw new InvalidOperationException(string.Join(" ", program.Problems));
        }

        entry.Call(Find(catalog, program.Value, "Wait", [TaskOf(catalog, ClrType.Void)]));
    }

    private static ClrType Helpers(ReferenceCatalog catalog)
    {
        Outcome<ClrType> helpers = catalog.FindType(HelpersName);
        return helpers.Succeeded ? helpers.Value : throw new InvalidOperationException(string.Join(" ", helpers.Problems));
    }

    private static MethodTarget Find(ReferenceCatalog catalog, ClrType owner, string name, IReadOnlyList<ClrType> parameters)
    {
        Outcome<MethodTarget> method = catalog.FindMethod(owner, name, parameters);
        return method.Succeeded ? method.Value : throw new InvalidOperationException(string.Join(" ", method.Problems));
    }
}
