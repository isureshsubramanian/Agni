using Agni.Core;

namespace Agni.Emit;

internal static class LibraryLinks
{
    public static Outcome<IReadOnlyDictionary<string, MethodTarget>> Resolve(CoreProgram program, ProgramWriter writer)
    {
        ReferenceCatalog catalog = writer.Libraries;
        CoreDataType[] importedTypes = [.. program.DataTypes.Where(d => program.LibraryTypes.ContainsKey(d.Name))];
        foreach (CoreDataType dataType in importedTypes)
        {
            Agni.Semantics.PackageContractType imported = program.LibraryTypes[dataType.Name];
            string key = DataTypes.ClrTypeOf(dataType.Name, 0).Key;
            IEnumerable<(string Key, string Name)> types = [(key, imported.Name)];
            if (dataType.IsChoice)
            {
                types = types.Concat(dataType.Cases.Select(c => (key + "/" + c.Name, imported.Name + "+" + c.Name)));
            }

            foreach (var (typeKey, typeName) in types)
            {
                Outcome<ClrType> resolved = catalog.FindType(typeName);
                if (!resolved.Succeeded || resolved.Value.Library?.Name != imported.Assembly)
                {
                    return Outcome.Failed<IReadOnlyDictionary<string, MethodTarget>>($"AGNI3627: The DLL type '{typeName}' could not be resolved.");
                }

                writer.ExternalTypes.Add(typeKey, resolved.Value);
            }
        }

        foreach (CoreInterface iface in program.Interfaces.Where(i => program.LibraryTypes.ContainsKey(i.Name)))
        {
            Agni.Semantics.PackageContractType imported = program.LibraryTypes[iface.Name];
            Outcome<ClrType> resolved = catalog.FindType(imported.Name);
            if (!resolved.Succeeded || resolved.Value.Library?.Name != imported.Assembly)
            {
                return Outcome.Failed<IReadOnlyDictionary<string, MethodTarget>>($"AGNI3627: The DLL interface '{imported.Name}' could not be resolved.");
            }

            writer.ExternalTypes.Add(DataTypes.ClrTypeOf(iface.Name, 0).Key, resolved.Value);
        }

        foreach (CoreDataType type in importedTypes)
        {
            string key = DataTypes.ClrTypeOf(type.Name, 0).Key;
            if (type.IsChoice && !catalog.HasClosedChoice(writer.ExternalTypes[key], type.Cases.Select(static c => c.Name)))
            {
                return Outcome.Failed<IReadOnlyDictionary<string, MethodTarget>>($"AGNI3627: The DLL cases of '{writer.ExternalTypes[key].Key}' differ from its contract.");
            }

            foreach (CoreCase made in type.Cases)
            {
                ClrType owner = writer.ExternalTypes[type.IsChoice ? key + "/" + made.Name : key];
                ClrType[] fields = [.. made.Fields.Select(f => writer.ResolveExternalType(CodeGenerator.ClrTypeOf(f.Type)))];
                Outcome<MethodTarget> constructor = catalog.FindConstructor(owner, fields);
                if (!constructor.Succeeded || constructor.Value.IsStatic || !constructor.Value.ReturnType.IsVoid
                    || made.Fields.Where((field, index) => !catalog.HasImmutableField(owner, field.Name, fields[index])).Any())
                {
                    return Outcome.Failed<IReadOnlyDictionary<string, MethodTarget>>(
                        $"AGNI3627: The DLL data layout of '{owner.Key}' differs from its contract.");
                }
            }
        }

        var imports = new Dictionary<string, MethodTarget>(StringComparer.Ordinal);
        foreach (CoreFunction function in program.Functions.Where(static f => f.Library is not null))
        {
            CoreLibraryFunction imported = function.Library!;
            if (imported.ThroughInterface)
            {
                string memberName = imported.Member[(imported.Member.LastIndexOf('.') + 1)..];
                Outcome<ClrType> contract = catalog.FindType(imported.Owner);
                Outcome<MethodTarget> slot = contract.Succeeded
                    ? catalog.FindMethod(contract.Value, memberName, function.Parameters.Skip(1).Select(p => writer.ResolveExternalType(CodeGenerator.ClrTypeOf(p.Type))).ToArray())
                    : Outcome.Failed<MethodTarget>(string.Join(" ", contract.Problems));
                if (!contract.Succeeded || contract.Value.Library?.Name != imported.Assembly || !slot.Succeeded || slot.Value.IsStatic)
                {
                    return Outcome.Failed<IReadOnlyDictionary<string, MethodTarget>>($"AGNI3627: The DLL interface member {imported.Owner}.{memberName} of {imported.Package} could not be resolved.");
                }

                imports.Add(function.Name, slot.Value);
                continue;
            }

            Outcome<ClrType> owner = catalog.FindType(imported.Owner);
            if (!owner.Succeeded || owner.Value.Library?.Name != imported.Assembly)
            {
                return Outcome.Failed<IReadOnlyDictionary<string, MethodTarget>>($"AGNI3627: The DLL owner of {imported.Package}.{imported.Member} could not be resolved.");
            }

            Outcome<MethodTarget> method = catalog.FindMethod(owner.Value, imported.ClrMember, function.Parameters.Select(p => writer.ResolveExternalType(CodeGenerator.ClrTypeOf(p.Type))).ToArray());
            ClrType answer = writer.ResolveExternalType(CodeGenerator.ClrTypeOf(function.ReturnType));
            if (!method.Succeeded || !method.Value.IsStatic || !method.Value.ReturnType.Equals(function.IsAsync ? AsyncCode.TaskOf(catalog, answer) : answer))
            {
                return Outcome.Failed<IReadOnlyDictionary<string, MethodTarget>>($"AGNI3627: The DLL signature of {imported.Package}.{imported.Member} differs from its contract.");
            }

            imports.Add(function.Name, method.Value);
        }

        return Outcome.Ok<IReadOnlyDictionary<string, MethodTarget>>(imports);
    }
}
