using System.Globalization;
using System.Reflection.Metadata;
using Agni.Core;
using RuntimeLocation = Agni.Runtime.SourceLocation;

namespace Agni.Emit;

internal static class ForeignWrappers
{
    private const string ChecksType = "Agni.Runtime.ForeignChecks";

    private static ClrType Int32 => ClrType.ExitCode;

    public static Outcome<IReadOnlyDictionary<string, MethodWriter>> Define(
        CoreProgram program, ReferenceCatalog catalog, CodeGenLibrary library, ClassWriter type)
    {
        var wrappers = new Dictionary<string, MethodWriter>(StringComparer.Ordinal);
        IReadOnlyList<CoreForeignTarget> targets = CoreForeignTargets.Of(program);
        if (targets.Count == 0)
        {
            return Outcome.Ok<IReadOnlyDictionary<string, MethodWriter>>(wrappers);
        }

        Outcome<ClrType> exception = catalog.FindType("System.Exception");
        Outcome<ClrType> checks = catalog.FindType(ChecksType);
        if (!exception.Succeeded || !checks.Succeeded)
        {
            return Outcome.Failed<IReadOnlyDictionary<string, MethodWriter>>(string.Join(" ", exception.Problems.Concat(checks.Problems)));
        }

        Outcome<MethodTarget> failed = catalog.FindMethod(checks.Value, "Failed", [exception.Value, ClrType.AgniText, library.SourceLocation]);
        Outcome<MethodTarget> notAbsent = catalog.FindMethod(checks.Value, "NotAbsent", [ClrType.AgniText, ClrType.AgniText, library.SourceLocation]);
        Outcome<MethodTarget> toInt32 = catalog.FindMethod(checks.Value, "ToInt32", [ClrType.AgniInt, ClrType.AgniText, Int32, library.SourceLocation]);
        if (!failed.Succeeded || !notAbsent.Succeeded || !toInt32.Succeeded)
        {
            return Outcome.Failed<IReadOnlyDictionary<string, MethodWriter>>(string.Join(" ", failed.Problems.Concat(notAbsent.Problems).Concat(toInt32.Problems)));
        }

        var problems = new List<string>();
        for (int i = 0; i < targets.Count; i++)
        {
            CoreForeignTarget target = targets[i];
            Outcome<MethodTarget> method = Find(catalog, target);
            if (!method.Succeeded)
            {
                problems.AddRange(method.Problems);
                continue;
            }

            string name = "$foreign" + i.ToString(CultureInfo.InvariantCulture) + "$" + target.MemberName;
            wrappers.Add(target.Key, Write(type, name, target, method.Value, exception.Value, library, failed.Value, notAbsent.Value, toInt32.Value));
        }

        return problems.Count == 0
            ? Outcome.Ok<IReadOnlyDictionary<string, MethodWriter>>(wrappers)
            : Outcome.Failed<IReadOnlyDictionary<string, MethodWriter>>(string.Join(" ", problems));
    }

    public static void WriteCall(MethodWriter method, CodeGenContext context, CoreForeignCall call)
    {
        RuntimeLocation location = context.Program.Locate(call.Span);
        method.LoadText(location.File);
        method.LoadInt(location.Line);
        method.LoadInt(location.Column);
        method.Call(context.ForeignWrappers[call.Target.Key]);
    }

    private static Outcome<MethodTarget> Find(ReferenceCatalog catalog, CoreForeignTarget target)
    {
        Outcome<ClrType> owner = catalog.FindType(target.TypeName);
        if (!owner.Succeeded)
        {
            return Outcome.Failed<MethodTarget>(string.Join(" ", owner.Problems));
        }

        Outcome<MethodTarget> method = catalog.FindMethod(owner.Value, target.MemberName, [.. target.ParameterTypes.Select((p, i) => target.IsNarrowed(i) ? Int32 : CodeGenerator.ClrTypeOf(p))]);
        if (!method.Succeeded)
        {
            return method;
        }

        ClrType wanted = target.NarrowedReturn ? Int32 : CodeGenerator.ClrTypeOf(target.ReturnType);
        if (!method.Value.IsStatic || !method.Value.ReturnType.Equals(wanted))
        {
            return Outcome.Failed<MethodTarget>(
                "The binding " + target.Key + " does not match the .NET method " + method.Value + ": it must be static and give back " + wanted.Key + ".");
        }

        return method;
    }

    private static MethodWriter Write(
        ClassWriter type,
        string name,
        CoreForeignTarget target,
        MethodTarget method,
        ClrType exception,
        CodeGenLibrary library,
        MethodTarget failed,
        MethodTarget notAbsent,
        MethodTarget toInt32)
    {
        ClrType returnType = CodeGenerator.ClrTypeOf(target.ReturnType);
        var parameters = new List<NamedParameter>();
        for (int i = 0; i < target.ParameterTypes.Count; i++)
        {
            parameters.Add(new NamedParameter("arg" + i.ToString(CultureInfo.InvariantCulture), CodeGenerator.ClrTypeOf(target.ParameterTypes[i])));
        }

        int at = parameters.Count;
        parameters.Add(new NamedParameter("file", ClrType.AgniText));
        parameters.Add(new NamedParameter("line", ClrType.AgniInt));
        parameters.Add(new NamedParameter("column", ClrType.AgniInt));
        MethodWriter writer = type.DefineMethod(name, returnType, parameters);
        LocalSlot? result = returnType.IsVoid ? null : writer.DeclareLocal(returnType, null);
        var converted = new LocalSlot?[at];
        for (int i = 0; i < at; i++)
        {
            if (!target.IsNarrowed(i))
            {
                continue;
            }

            LocalSlot slot = writer.DeclareLocal(Int32, null);
            writer.LoadArgument(i);
            writer.LoadText(target.FullMemberName);
            writer.LoadInt32(i + 1);
            LoadLocation(writer, at, library);
            writer.Call(toInt32);
            writer.StoreLocal(slot);
            converted[i] = slot;
        }

        CodeLabel tryStart = writer.DefineLabel();
        CodeLabel handler = writer.DefineLabel();
        CodeLabel end = writer.DefineLabel();

        writer.MarkLabel(tryStart);
        for (int i = 0; i < at; i++)
        {
            if (converted[i] is { } slot)
            {
                writer.LoadLocal(slot);
            }
            else
            {
                writer.LoadArgument(i);
            }
        }

        writer.Call(method);
        if (result is not null)
        {
            if (target.NarrowedReturn)
            {
                writer.Emit(ILOpCode.Conv_i8);
            }

            writer.StoreLocal(result);
        }

        writer.Branch(ILOpCode.Leave, end);

        handler.Depth = 1;
        writer.MarkLabel(handler);
        writer.LoadText(target.FullMemberName);
        LoadLocation(writer, at, library);
        writer.Call(failed);
        writer.Branch(ILOpCode.Leave, end);

        writer.MarkLabel(end);
        if (result is not null)
        {
            writer.LoadLocal(result);
            if (target.ChecksAbsentResult)
            {
                writer.LoadText(target.FullMemberName);
                LoadLocation(writer, at, library);
                writer.Call(notAbsent);
            }
        }

        writer.Return();
        writer.AddCatchRegion(new CatchRegion(tryStart, handler, handler, end, exception));
        return writer;
    }

    private static void LoadLocation(MethodWriter writer, int first, CodeGenLibrary library)
    {
        writer.LoadArgument(first);
        writer.LoadArgument(first + 1);
        writer.Emit(ILOpCode.Conv_i4);
        writer.LoadArgument(first + 2);
        writer.Emit(ILOpCode.Conv_i4);
        writer.NewObject(library.NewSourceLocation);
    }
}
