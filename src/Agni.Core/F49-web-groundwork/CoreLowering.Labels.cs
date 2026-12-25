using Agni.Semantics;

namespace Agni.Core;

public static partial class CoreLowering
{
    private static FunctionLabels? InterfaceLabels(CheckedProgram program, PackageContractModule package, string member)
    {
        string shared = package.Alias + "." + member[..member.LastIndexOf('.')];
        if (program.Contracts.Values.Any(other => other.ExternalInterfaces.Contains(shared, StringComparer.Ordinal)))
        {
            return null;
        }

        return package.InterfaceLabels.TryGetValue(member, out FunctionLabels labels) ? labels : null;
    }
}
