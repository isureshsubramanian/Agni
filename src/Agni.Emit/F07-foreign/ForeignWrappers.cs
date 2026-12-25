using System.Globalization;
using System.Reflection.Metadata;
using Agni.Core;
using Agni.Metadata.Foreign;
using Agni.Semantics;
using RuntimeLocation = Agni.Runtime.SourceLocation;

namespace Agni.Emit;

internal static class ForeignWrappers
{
    private const string ChecksType = "Agni.Runtime.ForeignChecks";

    private const string CancelName = "System.Threading.CancellationToken";

    private static ClrType IntegerType(string? name) => ClrType.FromPrimitive(Enum.Parse<PrimitiveTypeCode>((name ?? "System.Int32").Split('.')[^1]));

    private static ClrType Int32 => ClrType.ExitCode;

    public static Outcome<IReadOnlyDictionary<string, MethodWriter>> Define(
        CoreProgram program, ReferenceCatalog catalog, CodeGenLibrary library, ClassWriter type, RuntimeData data)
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
        Outcome<MethodTarget> errorKind = catalog.FindMethod(checks.Value, "ErrorKind", [exception.Value]);
        if (!failed.Succeeded || !notAbsent.Succeeded || !toInt32.Succeeded || !errorKind.Succeeded)
        {
            return Outcome.Failed<IReadOnlyDictionary<string, MethodWriter>>(
                string.Join(" ", failed.Problems.Concat(notAbsent.Problems).Concat(toInt32.Problems).Concat(errorKind.Problems)));
        }

        var helpers = new Helpers(exception.Value, library, failed.Value, notAbsent.Value, toInt32.Value, errorKind.Value, data) { Catalog = catalog, AnswersRequests = program.Handlers.Count > 0 };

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
            wrappers.Add(target.Key, Write(type, name, target, method.Value, helpers));
        }

        return problems.Count == 0
            ? Outcome.Ok<IReadOnlyDictionary<string, MethodWriter>>(wrappers)
            : Outcome.Failed<IReadOnlyDictionary<string, MethodWriter>>(string.Join(" ", problems));
    }

    public static void WriteCall(MethodWriter method, CodeGenContext context, CoreForeignCall call, RuntimeLocation location)
    {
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

        if (target.Generic is { } generic)
        {
            return FindGeneric(catalog, owner.Value, generic);
        }

        var parameters = new List<ClrType>();
        for (int i = target.IsInstance ? 1 : 0; i < target.ParameterTypes.Count; i++)
        {
            if (target.DelegateParameter(i) is { } callback)
            {
                Outcome<ClrType> parameter = DelegateTypeOf(catalog, callback);
                if (!parameter.Succeeded)
                {
                    return Outcome.Failed<MethodTarget>(string.Join(" ", parameter.Problems));
                }

                parameters.Add(parameter.Value);
            }
            else
            {
                CoreType parameter = target.ParameterTypes[i];
                if (target.ClrValueParameter(i) is { } value)
                {
                    Outcome<ClrType> resolved = DelegateTypeOf(catalog, value);
                    if (!resolved.Succeeded)
                    {
                        return Outcome.Failed<MethodTarget>(string.Join(" ", resolved.Problems));
                    }

                    parameters.Add(resolved.Value);
                }
                else
                {
                    parameters.Add(target.IsNarrowed(i) ? IntegerType(target.ClrParameters?[i])
                        : parameter.Kind == CoreTypeKind.ForeignObject ? owner.Value : CodeGenerator.ClrTypeOf(parameter));
                }
            }
        }
        if (target.PassesNoCancel)
        {
            Outcome<ClrType> cancel = catalog.FindType(CancelName);
            if (!cancel.Succeeded)
            {
                return Outcome.Failed<MethodTarget>(string.Join(" ", cancel.Problems));
            }

            parameters.Add(cancel.Value);
        }

        Outcome<MethodTarget> method = catalog.FindMethod(owner.Value, target.ClrMemberName ?? target.MemberName, parameters);
        if (!method.Succeeded)
        {
            return method;
        }

        Outcome<ClrType> resolvedAnswer = target.ClrValueReturn is { } valueReturn
            ? DelegateTypeOf(catalog, valueReturn)
            : Outcome.Ok(ClrAnswer(target, owner.Value));
        if (!resolvedAnswer.Succeeded)
        {
            return Outcome.Failed<MethodTarget>(string.Join(" ", resolvedAnswer.Problems));
        }

        ClrType answer = resolvedAnswer.Value;
        ClrType wanted = target.Wait == CoreWait.None ? answer : AsyncCode.WaitTypeOf(catalog, target.Wait, answer);
        if (method.Value.IsStatic == (target.IsInstance || target.IsConstructor)
            || !method.Value.ReturnType.Equals(target.IsConstructor ? ClrType.Void : wanted))
        {
            return Outcome.Failed<MethodTarget>(
                "The binding " + target.Key + " does not match the .NET method " + method.Value + ": its calling convention or return type differs.");
        }

        return method;
    }

    private static Outcome<MethodTarget> FindGeneric(ReferenceCatalog catalog, ClrType owner, ForeignGenericBinding binding)
    {
        static ClrType Argument(AgniType type) => ClrType.FromPrimitive(ForeignGenericBinding.ArgumentType(type)!.Code);

        ForeignMember member = binding.Member;
        if (binding.OwnerArguments.Count > 0)
        {
            owner = ClrType.GenericInstance(owner, [.. binding.OwnerArguments.Select(Argument)]);
        }

        Outcome<ClrType> returned = DelegateTypeOf(catalog, member.ReturnType);
        Outcome<ClrType>[] parameters = [.. member.Parameters.Select(p => DelegateTypeOf(catalog, p.Type))];
        if (!returned.Succeeded || parameters.Any(p => !p.Succeeded))
        {
            return Outcome.Failed<MethodTarget>(string.Join(" ", returned.Problems.Concat(parameters.SelectMany(p => p.Problems))));
        }

        return Outcome.Ok(new MethodTarget(owner, member.Name, member.IsStatic, returned.Value, [.. parameters.Select(p => p.Value)])
        {
            TypeArguments = [.. binding.MethodArguments.Select(Argument)],
        });
    }

    private static ClrType ClrAnswer(CoreForeignTarget target, ClrType owner) =>
        target.NarrowedReturn ? IntegerType(target.ClrReturn)
        : target.ReturnType.Kind == CoreTypeKind.ForeignObject ? owner : CodeGenerator.ClrTypeOf(target.ReturnType);

    private static Outcome<ClrType> DelegateTypeOf(ReferenceCatalog catalog, ForeignType type)
    {
        switch (type)
        {
            case PrimitiveType primitive:
                return Outcome.Ok(ClrType.FromPrimitive(primitive.Code));
            case GenericParameterType slot:
                return Outcome.Ok(slot.BelongsToMethod ? ClrType.MethodParameter(slot.Index) : ClrType.TypeParameter(slot.Index));
            case NamedType named:
                return catalog.FindType(named.FullName);
            case GenericInstanceType generic:
                Outcome<ClrType> definition = catalog.FindType(generic.Definition.FullName);
                if (!definition.Succeeded)
                {
                    return definition;
                }

                var arguments = new List<ClrType>();
                foreach (ForeignType item in generic.Arguments)
                {
                    Outcome<ClrType> argument = DelegateTypeOf(catalog, item);
                    if (!argument.Succeeded)
                    {
                        return argument;
                    }

                    arguments.Add(argument.Value);
                }

                return Outcome.Ok(ClrType.GenericInstance(definition.Value, arguments));
            case ArrayType { IsSingleDimensionZeroBased: true } array:
                Outcome<ClrType> element = DelegateTypeOf(catalog, array.Element);
                return element.Succeeded ? Outcome.Ok(ClrType.ArrayOf(element.Value)) : element;
            default:
                return Outcome.Failed<ClrType>("Unsupported .NET delegate type: " + type.Describe());
        }
    }

    private static MethodWriter Write(ClassWriter type, string name, CoreForeignTarget target, MethodTarget method, Helpers helpers)
    {
        CodeGenLibrary library = helpers.Library;
        bool endsWithRequest = helpers.AnswersRequests && target.Wait != CoreWait.None;
        CoreWait wait = target.Wait;
        bool passesCancel = target.PassesNoCancel;
        if (endsWithRequest && !passesCancel && RequestWaits.CancelOverload(helpers.Catalog!, method, wait) is { } overload)
        {
            (method, wait) = overload;
            passesCancel = true;
        }

        ClrType rawType = CodeGenerator.ClrTypeOf(target.ReturnType);
        ClrType givesBack = CodeGenerator.ClrTypeOf(target.GivesBack);
        var parameters = new List<NamedParameter>();
        for (int i = 0; i < target.ParameterTypes.Count; i++)
        {
            parameters.Add(new NamedParameter("arg" + i.ToString(CultureInfo.InvariantCulture), CodeGenerator.ClrTypeOf(target.ParameterTypes[i])));
        }

        int at = parameters.Count;
        parameters.Add(new NamedParameter("file", ClrType.AgniText));
        parameters.Add(new NamedParameter("line", ClrType.AgniInt));
        parameters.Add(new NamedParameter("column", ClrType.AgniInt));
        MethodWriter writer = target.Wait == CoreWait.None
            ? type.DefineMethod(name, givesBack, parameters)
            : type.DefineAsyncMethod(name, AsyncCode.TaskOf(helpers.Catalog!, givesBack), parameters);
        bool returnsArray = target.Generic is { ReturnsArray: true };
        ClrType heldType = returnsArray ? ClrType.ArrayOf(CodeGenerator.ClrTypeOf(target.ReturnType.Arguments[0])) : rawType;
        LocalSlot? raw = rawType.IsVoid ? null : writer.DeclareLocal(heldType, null);
        LocalSlot? result = target.CatchesFailure ? writer.DeclareLocal(givesBack, null) : null;
        var converted = new LocalSlot?[at];
        for (int i = 0; i < at; i++)
        {
            if (target.DelegateParameter(i) is not null)
            {
                ClrType delegateType = method.Parameters[i - (target.IsInstance ? 1 : 0)];
                LocalSlot adapted = writer.DeclareLocal(delegateType, null);
                writer.LoadArgument(i);
                writer.Call(new MethodTarget(
                    ClrType.Runtime("Agni.Runtime", "ForeignCallbacks"), "ConvertTo", isStatic: true,
                    ClrType.MethodParameter(0), [helpers.Catalog!.FindType("System.Delegate").Value])
                {
                    TypeArguments = [delegateType],
                });
                writer.StoreLocal(adapted);
                converted[i] = adapted;
                continue;
            }

            if (!target.IsNarrowed(i))
            {
                continue;
            }

            LocalSlot slot = writer.DeclareLocal(IntegerType(target.ClrParameters?[i]), null);
            writer.LoadArgument(i);
            writer.LoadText(target.FullMemberName);
            writer.LoadInt32(i + 1);
            LoadLocation(writer, at, library);
            writer.Call(helpers.Catalog!.FindMethod(helpers.Catalog.FindType(ChecksType).Value, "To" + (target.ClrParameters?[i] ?? "System.Int32").Split('.')[^1], [ClrType.AgniInt, ClrType.AgniText, Int32, library.SourceLocation]).Value);
            writer.StoreLocal(slot);
            converted[i] = slot;
        }

        for (int i = 0; i < at; i++)
        {
            CoreType lent = target.ParameterTypes[i];
            if (converted[i] is not null || !(lent.IsCollection || lent.IsData || lent.IsComposite || lent.Kind is CoreTypeKind.Interface or CoreTypeKind.Seq or CoreTypeKind.Function))
            {
                continue;
            }

            writer.LoadArgument(i);
            writer.Call(helpers.Data.Method(ClrType.Runtime("Agni.Runtime", "Handoff"), "Copy", ClrType.AnyObject));
            writer.UnboxAny(parameters[i].Type);
            writer.StoreArgument(i);
        }

        LocalSlot? cancel = passesCancel ? writer.DeclareLocal(helpers.Catalog!.FindType(CancelName).Value, null) : null;
        if (endsWithRequest)
        {
            writer.Call(RequestWaits.ContinueMethod(helpers.Catalog!));
            if (cancel is not null)
            {
                writer.Call(RequestWaits.TokenMethod(helpers.Catalog!));
                writer.StoreLocal(cancel);
            }
        }

        CodeLabel tryStart = writer.DefineLabel();
        CodeLabel handler = writer.DefineLabel();
        CodeLabel afterTry = writer.DefineLabel();

        LocalSlot? receiverCopy = target.IsInstance && method.DeclaringType.IsValueType
            ? writer.DeclareLocal(method.DeclaringType, null) : null;
        writer.MarkLabel(tryStart);
        if (receiverCopy is not null)
        {
            writer.LoadArgument(0);
            writer.UnboxAny(method.DeclaringType);
            writer.StoreLocal(receiverCopy);
            writer.LoadLocalAddress(receiverCopy);
        }

        for (int i = receiverCopy is null ? 0 : 1; i < at; i++)
        {
            if (converted[i] is { } slot)
            {
                writer.LoadLocal(slot);
            }
            else
            {
                writer.LoadArgument(i);
                if (target.ParameterTypes[i].Kind == CoreTypeKind.ForeignObject)
                {
                    ClrType parameter = target.ClrValueParameter(i) is not null
                        ? method.Parameters[i - (target.IsInstance ? 1 : 0)] : method.DeclaringType;
                    writer.UnboxAny(parameter);
                }
            }
        }

        if (cancel is not null)
        {
            writer.LoadLocal(cancel);
        }

        if (target.IsConstructor)
        {
            writer.NewObject(method);
        }
        else
        {
            writer.Call(method);
        }
        ClrType answer = target.ClrValueReturn is not null
            ? target.IsConstructor ? method.DeclaringType
                : target.Wait == CoreWait.None ? method.ReturnType : method.ReturnType.Arguments[0]
            : ClrAnswer(target, method.DeclaringType);
        if (target.Wait != CoreWait.None)
        {
            AsyncCode.WriteWait(writer, helpers.Catalog!, wait, returnsArray ? heldType : answer, endsWithRequest);
        }

        if (raw is not null)
        {
            if (target.NarrowedReturn)
            {
                writer.Emit(target.ClrReturn == "System.UInt32" ? ILOpCode.Conv_u8 : ILOpCode.Conv_i8);
            }

            if (target.ClrValueReturn is not null)
            {
                writer.Box(answer);
            }

            writer.StoreLocal(raw);
        }

        writer.Branch(ILOpCode.Leave, afterTry);

        handler.Depth = 1;
        writer.MarkLabel(handler);
        CodeLabel? end = result is null ? null : writer.DefineLabel();
        if (result is not null && end is not null)
        {
            LocalSlot kind = writer.DeclareLocal(ClrType.AgniText, null);
            writer.Call(helpers.ErrorKind);
            writer.StoreLocal(kind);
            writer.LoadText(target.FullMemberName);
            writer.LoadLocal(kind);
            writer.NewData(helpers.Case(CoreBuiltInData.ForeignErrorType, CoreBuiltInData.ForeignErrorName));
            writer.NewData(helpers.Case(target.GivesBack, BuiltInTypes.Err));
            writer.StoreLocal(result);
            writer.Branch(ILOpCode.Leave, end);
        }
        else
        {
            writer.LoadText(target.FullMemberName);
            LoadLocation(writer, at, library);
            writer.Call(helpers.Failed);
            writer.Branch(ILOpCode.Leave, afterTry);
        }

        writer.MarkLabel(afterTry);
        if (endsWithRequest)
        {
            writer.Call(RequestWaits.ContinueMethod(helpers.Catalog!));
        }

        if (raw is not null && rawType.Equals(ClrType.AgniText))
        {
            writer.LoadLocal(raw);
            writer.Call(helpers.Data.Method(ClrType.Runtime("Agni.Runtime", "TextBoundary"), "Repair", ClrType.AnyObject));
            writer.UnboxAny(rawType);
            writer.StoreLocal(raw);
        }

        if (raw is not null && target.ChecksAbsentResult && !returnsArray)
        {
            writer.LoadLocal(raw);
            writer.LoadText(target.FullMemberName);
            LoadLocation(writer, at, library);
            MethodTarget check = target.ReturnType.Kind == CoreTypeKind.ForeignObject
                ? helpers.Data.Method(ClrType.Runtime("Agni.Runtime", "ForeignChecks"), "NotAbsentObject",
                    ClrType.AnyObject, ClrType.AgniText, library.SourceLocation)
                : helpers.NotAbsent;
            writer.Call(check);
            writer.StoreLocal(raw);
        }

        if (returnsArray)
        {
            writer.LoadLocal(raw!);
            writer.LoadText(target.FullMemberName);
            LoadLocation(writer, at, library);
            ClrType item = ClrType.MethodParameter(0);
            writer.Call(new MethodTarget(ClrType.Runtime("Agni.Runtime", "ForeignChecks"), "CopyArray", true,
                RuntimeData.Generic("AgniList", item), [ClrType.ArrayOf(item), ClrType.AgniText, library.SourceLocation])
            {
                TypeArguments = [heldType.Element!],
            });
        }
        else if (target.MayGiveAbsent && raw is not null)
        {
            CoreType option = CoreBuiltInData.OptionType(target.ReturnType);
            CodeLabel none = writer.DefineLabel();
            CodeLabel made = writer.DefineLabel();
            writer.LoadLocal(raw);
            writer.Branch(ILOpCode.Brfalse, none);
            writer.LoadLocal(raw);
            writer.NewData(helpers.Case(option, BuiltInTypes.Some));
            writer.Branch(ILOpCode.Br, made);
            writer.MarkLabel(none);
            writer.NewData(helpers.Case(option, BuiltInTypes.None));
            writer.MarkLabel(made);
        }
        else if (raw is not null)
        {
            writer.LoadLocal(raw);
        }

        if (result is not null && end is not null)
        {
            writer.NewData(helpers.Case(target.GivesBack, BuiltInTypes.Ok));
            writer.StoreLocal(result);
            writer.MarkLabel(end);
            writer.LoadLocal(result);
        }

        writer.Return();
        writer.AddCatchRegion(new CatchRegion(tryStart, handler, handler, afterTry, helpers.Exception));
        return writer;
    }

    private sealed record Helpers(
        ClrType Exception,
        CodeGenLibrary Library,
        MethodTarget Failed,
        MethodTarget NotAbsent,
        MethodTarget ToInt32,
        MethodTarget ErrorKind,
        RuntimeData Data)
    {
        public ReferenceCatalog? Catalog { get; init; }

        public bool AnswersRequests { get; init; }

        public DataCaseWriter Case(CoreType type, string caseName) => Data.Case(type, caseName);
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
