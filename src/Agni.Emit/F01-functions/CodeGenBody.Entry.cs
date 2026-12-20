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
            bool crossesBoundary = function.IsPublic || (leaving.Count > 0 && Leaves(function, leaving));
            if (function.SequenceEntryChecks.Count == 0 && function.EntryChecks.Count == 0 && !(crossesBoundary && function.Parameters.Any(p => MayHoldText(p.Type)))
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
        type.IsData || type.Kind == CoreTypeKind.Interface || type.Kind is CoreTypeKind.Text or CoreTypeKind.Function or CoreTypeKind.TypeParameter
        || type.Arguments.Any(MayHoldText);

    private void WriteEntry(MethodWriter body)
    {
        foreach (CoreSet set in _function.EntryChecks.Concat(_function.SequenceEntryChecks).OfType<CoreSet>().Where(s => !_slots.ContainsKey(s.Local.Index)))
        {
            _slots[set.Local.Index] = _method.DeclareLocal(CodeGenerator.ClrTypeOf(set.Local.Type), null);
        }

        foreach (CoreLocal parameter in _function.Parameters.Where(p => MayHoldText(p.Type) && !IsKeeperType(p.Type, _context.Program)))
        {
            ClrType type = CodeGenerator.ClrTypeOf(parameter.Type);
            bool byReference = parameter.Kind == CoreLocalKind.MutParameter;
            if (byReference)
            {
                _method.LoadArgument(parameter.Index);
            }

            Load(parameter);
            BoxIfValue(parameter.Type);
            _method.Call(_context.Runtime.Method(ClrType.Runtime("Agni.Runtime", "TextBoundary"), "Repair", ClrType.AnyObject));
            _method.UnboxAny(type);
            if (byReference)
            {
                _method.StoreIndirect(type);
            }
            else
            {
                Store(parameter);
            }
        }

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
        WriteStatements(_function.SequenceEntryChecks);
        for (int i = 0; i < _function.Parameters.Count; i++)
        {
            _method.LoadArgument(i);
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

        _method.Return();
    }
}
