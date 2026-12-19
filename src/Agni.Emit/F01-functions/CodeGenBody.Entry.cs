using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private const string BodyPrefix = "$body$";

    public static (Dictionary<string, MethodWriter> Methods, Dictionary<string, MethodWriter> Entries) DefineFunctions(
        ClassWriter type,
        ReferenceCatalog catalog,
        CoreProgram program)
    {
        var methods = new Dictionary<string, MethodWriter>(StringComparer.Ordinal);
        var entries = new Dictionary<string, MethodWriter>(StringComparer.Ordinal);
        foreach (CoreFunction function in program.Functions)
        {
            NamedParameter[] parameters = [.. function.Parameters.Select(static p => new NamedParameter(p.Name, ParameterType(p)))];
            MethodWriter method = AsyncCode.DefineFunction(type, catalog, function, parameters);
            method.GenericParameterNames = [.. function.TypeParameters.Select(static t => t.Name)];
            method.IsAssemblyOnly = !function.IsPublic;
            if (function.EntryChecks.Count == 0)
            {
                methods.Add(function.Name, method);
                continue;
            }

            MethodWriter body = AsyncCode.DefineFunction(type, catalog, function, parameters, BodyPrefix + function.Name);
            body.GenericParameterNames = method.GenericParameterNames;
            body.IsAssemblyOnly = true;
            methods.Add(function.Name, body);
            entries.Add(function.Name, method);
        }

        return (methods, entries);
    }

    public static void WriteFunctions(CodeGenContext context, IReadOnlyDictionary<string, MethodWriter> entries)
    {
        foreach (CoreFunction function in context.Program.Functions)
        {
            MethodWriter body = context.Methods[function.Name];
            new CodeGenBody(context, function, body).Write();
            if (entries.TryGetValue(function.Name, out MethodWriter? entry))
            {
                new CodeGenBody(context, function, entry).WriteEntry(body);
            }
        }
    }

    private void WriteEntry(MethodWriter body)
    {
        foreach (CoreSet set in _function.EntryChecks.OfType<CoreSet>().Where(s => !_slots.ContainsKey(s.Local.Index)))
        {
            _slots[set.Local.Index] = _method.DeclareLocal(CodeGenerator.ClrTypeOf(set.Local.Type), null);
        }

        WriteStatements(_function.EntryChecks);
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
