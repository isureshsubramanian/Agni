using Agni.Syntax;

namespace Agni.Semantics;

public sealed record ProvidedMember(InterfaceSymbol Interface, FunctionSymbol Member, MemberFunction Implementation);

public sealed record InterfaceConformance(InterfaceSymbol Interface, IReadOnlyList<ProvidedMember> Members);

public sealed record InheritedPromise(InterfaceSymbol Interface, FunctionSymbol Member, SyntaxNode Line);

public sealed partial class DataTypeSymbol
{
    public IReadOnlyList<InterfaceConformance> Conformances => Definition.DeclaredConformances;

    internal IReadOnlyList<InterfaceConformance> DeclaredConformances { get; set; } = [];
}

internal static class Conformance
{
    internal static string? SignatureDifference(FunctionSymbol wanted, FunctionSymbol given)
    {
        var differences = new List<string>();
        if (wanted.ChangesOwner != given.ChangesOwner)
        {
            differences.Add(wanted.ChangesOwner ? "it must be 'mut fn'" : "it must be 'fn' without 'mut'");
        }

        if (given.IsAsync)
        {
            differences.Add("it must be 'fn' without 'async'");
        }

        if (wanted.ReturnType != given.ReturnType)
        {
            differences.Add($"it must give back {wanted.ReturnType} instead of {given.ReturnType}");
        }

        if (wanted.Parameters.Count != given.Parameters.Count)
        {
            string noun = wanted.Parameters.Count == 1 ? "parameter" : "parameters";
            differences.Add($"it must take {wanted.Parameters.Count} {noun} instead of {given.Parameters.Count}");
        }
        else
        {
            foreach ((ParameterSymbol expected, ParameterSymbol actual) in wanted.Parameters.Zip(given.Parameters))
            {
                if (expected.Name != actual.Name || expected.Type != actual.Type || expected.Marker != actual.Marker)
                {
                    differences.Add($"the parameter '{actual.Name}' must be written '{ParameterText(expected)}'");
                }
            }
        }

        return differences.Count == 0 ? null : string.Join(", and ", differences);
    }

    internal static string Header(FunctionSymbol member) =>
        $"{(member.ChangesOwner ? "mut " : "")}fn {member.Name}({string.Join(", ", member.Parameters.Select(ParameterText))})"
        + (member.ReturnType == AgniType.Nothing ? "" : $" -> {member.ReturnType}");

    private static string ParameterText(ParameterSymbol parameter) =>
        (parameter.Marker switch { ParameterMarker.Mut => "mut ", ParameterMarker.Owned => "owned ", _ => "" })
        + $"{parameter.Name}: {parameter.Type}";
}
