using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private const string BodyPrefix = "$body$";

    public static (Dictionary<string, MethodWriter> Methods, Dictionary<string, MethodWriter> Entries) DefineFunctions(
        ClassWriter type,
        ReferenceCatalog catalog,
        CoreProgram program,
        IReadOnlyDictionary<string, ClassWriter>? modules = null)
    {
        var methods = new Dictionary<string, MethodWriter>(StringComparer.Ordinal);
        var entries = new Dictionary<string, MethodWriter>(StringComparer.Ordinal);
        IReadOnlySet<CoreType> leaving = LeavingFunctions.From(program);
        IReadOnlySet<string> reachable = CheckedReach.ReachableFromDotNet(program);
        Dictionary<string, KeeperTypeWriter> keepers = type.Program.Keepers.ToDictionary(static k => k.Name, StringComparer.Ordinal);
        foreach (CoreFunction function in program.Functions)
        {
            NamedParameter[] parameters = [.. function.Parameters.Select(static p => new NamedParameter(p.Name, ParameterType(p)))];
            if (KeeperTypeWriter.IsKeeperFunction(function, keepers, out KeeperTypeWriter keeper))
            {
                DefineKeeperFunction(keeper, function, parameters, methods, entries);
                continue;
            }

            ClassWriter owner = modules is null ? type : modules[program.Modules!.FunctionModules[function.Name]];
            string prefix = owner.Name + ".";
            string name = modules is not null && function.Name.StartsWith(prefix, StringComparison.Ordinal)
                ? function.Name[prefix.Length..]
                : function.Name;
            if (function.IsRecordFunction && function.IsPublic)
            {
                name = CodeGenerator.PublicRecordFunctionName(name);
            }

            MethodWriter method = AsyncCode.DefineFunction(owner, catalog, function, parameters, name);
            method.GenericParameterNames = [.. function.TypeParameters.Select(static t => t.Name)];
            method.GenericParameterLimits = InterfaceLimits(function.TypeParameters);
            method.IsAssemblyOnly = !function.IsPublic;
            bool crossesBoundary = function.IsPublic || (leaving.Count > 0 && Leaves(function, leaving)) || reachable.Contains(function.Name);
            if (function.SequenceEntryChecks.Count == 0 && !(crossesBoundary && function.EntryChecks.Count + function.CallbackChecks.Count > 0)
                && !(crossesBoundary && function.Parameters.Any(p => MayHoldText(p.Type) || MayBeNull(p.Type) || p.Kind == CoreLocalKind.MutParameter))
                && !(crossesBoundary && GivenOut(function.ReturnType))
                && !(crossesBoundary && TakesKeeper(function, program)))
            {
                methods.Add(function.Name, method);
                continue;
            }

            MethodWriter body = AsyncCode.DefineFunction(owner, catalog, function, parameters, BodyPrefix + name);
            body.GenericParameterNames = method.GenericParameterNames;
            body.GenericParameterLimits = method.GenericParameterLimits;
            body.IsAssemblyOnly = true;
            methods.Add(function.Name, body);
            entries.Add(function.Name, method);
        }

        return (methods, entries);
    }

    public static void WriteFunctions(CodeGenContext context, IReadOnlyDictionary<string, MethodWriter> entries, IReadOnlyDictionary<string, MethodTarget> imports)
    {
        foreach (CoreFunction function in context.Program.Functions)
        {
            MethodWriter body = context.Methods[function.Name];
            if (imports.TryGetValue(function.Name, out MethodTarget? imported))
            {
                for (int i = 0; i < function.Parameters.Count; i++)
                {
                    body.LoadArgument(i);
                }

                body.Call(imported);
                if (function.IsAsync)
                {
                    AsyncCode.WriteWait(
                        body,
                        context.Catalog ?? throw new InvalidOperationException("The code generator needs the reference libraries to wait."),
                        CoreWait.Task,
                        CodeGenerator.ClrTypeOf(function.ReturnType));
                }

                body.Return();
                continue;
            }

            var generator = new CodeGenBody(context, function, body);
            if (function.IsSequence)
            {
                generator.WriteSequenceFactory();
            }
            else
            {
                generator.Write();
            }
            if (entries.TryGetValue(function.Name, out MethodWriter? entry))
            {
                new CodeGenBody(context, function, entry).WriteEntry(body);
            }
        }
    }

    private static bool Leaves(CoreFunction function, IReadOnlySet<CoreType> leaving)
    {
        CoreType signature = CoreType.FunctionOf(
            [.. function.Parameters.Where(static p => p.Type.Kind != CoreTypeKind.Captures).Select(static p => p.Type)],
            function.ReturnType);
        return LeavingFunctions.Leaves(leaving, signature);
    }

    private static bool MayHoldText(CoreType type) =>
        type.IsData || type.Kind == CoreTypeKind.Interface || type.Kind is CoreTypeKind.Text or CoreTypeKind.Function or CoreTypeKind.TypeParameter or CoreTypeKind.Seq
        || type.Arguments.Any(MayHoldText);

    private static bool TakenAsCopy(CoreType type) =>
        type.Kind != CoreTypeKind.Captures
        && (type.IsCollection || type.IsData || type.IsComposite || type.Kind is CoreTypeKind.Interface or CoreTypeKind.TypeParameter);

    internal static bool BridgeChecks(CoreType type) => MayBeNull(type) && type.Kind != CoreTypeKind.TypeParameter;

    private static bool MayBeNull(CoreType type) =>
        type.IsData || type.IsComposite
        || type.Kind is CoreTypeKind.Text or CoreTypeKind.Function or CoreTypeKind.Interface or CoreTypeKind.TypeParameter
            or CoreTypeKind.Seq or CoreTypeKind.ForeignObject or CoreTypeKind.Database;

    private void WriteNullChecks()
    {
        foreach (CoreLocal parameter in _function.Parameters.Where(p => MayBeNull(p.Type) && !MayHoldText(p.Type) && !IsKeeperType(p.Type, _context.Program)))
        {
            Load(parameter);
            BoxIfValue(parameter.Type);
            _method.LoadText(_context.Program.ShownName(_function.Name));
            _method.LoadText(parameter.Name);
            CallChecked(
                _context.Runtime.Method(
                    ClrType.Runtime("Agni.Runtime", "EntryNulls"),
                    "Check",
                    ClrType.AnyObject,
                    ClrType.AgniText,
                    ClrType.AgniText,
                    _context.Library.SourceLocation),
                parameter.Span);
        }
    }

    private void WriteEntry(MethodWriter body)
    {
        foreach (CoreSet set in _function.EntryChecks.Concat(_function.CallbackChecks).Concat(_function.SequenceEntryChecks).OfType<CoreSet>().Where(s => !_slots.ContainsKey(s.Local.Index)))
        {
            _slots[set.Local.Index] = _method.DeclareLocal(CodeGenerator.ClrTypeOf(set.Local.Type), null);
        }

        ClrType handoff = ClrType.Runtime("Agni.Runtime", "Handoff");
        ClrType boundary = ClrType.Runtime("Agni.Runtime", "TextBoundary");
        _entryLocals = [];
        foreach (CoreLocal parameter in _function.Parameters.Where(p => p.Kind == CoreLocalKind.MutParameter && !IsKeeperType(p.Type, _context.Program)))
        {
            ClrType type = CodeGenerator.ClrTypeOf(parameter.Type);
            LocalSlot own = _method.DeclareLocal(type, null);
            _method.LoadArgument(parameter.Index);
            _method.LoadIndirect(type);
            _method.StoreLocal(own);
            _entryLocals[parameter.Index] = own;
        }

        foreach (CoreLocal parameter in _function.Parameters.Where(p => (MayHoldText(p.Type) || TakenAsCopy(p.Type)) && !IsKeeperType(p.Type, _context.Program)))
        {
            Load(parameter);
            BoxIfValue(parameter.Type);
            _method.LoadText(_context.Program.ShownName(_function.Name));
            _method.LoadText(parameter.Name);
            CallChecked(
                _context.Runtime.Method(boundary, "TakeGiven", ClrType.AnyObject, ClrType.AgniText, ClrType.AgniText, _context.Library.SourceLocation),
                parameter.Span);
            _method.UnboxAny(CodeGenerator.ClrTypeOf(parameter.Type));
            Store(parameter);
        }

        WriteNullChecks();
        if (_context.Program.Interfaces.Count > 0)
        {
            foreach (CoreLocal parameter in _function.Parameters.Where(p => MayHoldText(p.Type) && p.Type.Kind != CoreTypeKind.Text))
            {
                Load(parameter);
                BoxIfValue(parameter.Type);
                _method.Call(_context.Runtime.Method(ClrType.Runtime("Agni.Runtime", "InterfaceBoundary"), "Validate", ClrType.AnyObject));
            }
        }

        WriteKeeperEntryChecks();
        WriteStatements(_function.EntryChecks);
        WriteStatements(_function.CallbackChecks);
        WriteStatements(_function.SequenceEntryChecks);
        for (int i = 0; i < _function.Parameters.Count; i++)
        {
            if (_entryLocals.TryGetValue(i, out LocalSlot? own))
            {
                _method.LoadLocalAddress(own);
            }
            else
            {
                _method.LoadArgument(i);
            }
        }

        if (_function.TypeParameters.Count > 0)
        {
            _method.Call(body, [.. _function.TypeParameters.Select(static (_, i) => ClrType.MethodParameter(i))]);
        }
        else
        {
            _method.Call(body);
        }

        if (_function.IsAsync)
        {
            AsyncCode.WriteWait(
                _method,
                _context.Catalog ?? throw new InvalidOperationException("The code generator needs the reference libraries to wait."),
                CoreWait.Task,
                CodeGenerator.ClrTypeOf(_function.ReturnType));
        }

        if (_function.ReturnType.Kind != CoreTypeKind.Nothing && GivenOut(_function.ReturnType))
        {
            BoxIfValue(_function.ReturnType);
            _method.Call(_context.Runtime.Method(handoff, "Copy", ClrType.AnyObject));
            _method.UnboxAny(CodeGenerator.ClrTypeOf(_function.ReturnType));
        }

        foreach ((int index, LocalSlot own) in _entryLocals)
        {
            CoreLocal parameter = _function.Parameters[index];
            ClrType type = CodeGenerator.ClrTypeOf(parameter.Type);
            _method.LoadArgument(index);
            _method.LoadLocal(own);
            if (GivenOut(parameter.Type))
            {
                BoxIfValue(parameter.Type);
                _method.Call(_context.Runtime.Method(handoff, "Copy", ClrType.AnyObject));
                _method.UnboxAny(type);
            }

            _method.StoreIndirect(type);
        }

        _entryLocals = null;
        _method.Return();
    }

    internal static bool GivenOut(CoreType type) =>
        type.IsCollection || type.IsData || type.IsComposite
        || type.Kind is CoreTypeKind.Interface or CoreTypeKind.TypeParameter or CoreTypeKind.Seq or CoreTypeKind.Function;
}
