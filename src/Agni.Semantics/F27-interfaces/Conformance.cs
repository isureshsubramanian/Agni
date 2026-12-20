using Agni.Syntax;

namespace Agni.Semantics;

public sealed record ProvidedMember(InterfaceSymbol Interface, FunctionSymbol Member, MemberFunction Implementation);

public sealed record InterfaceConformance(InterfaceSymbol Interface, IReadOnlyList<ProvidedMember> Members);

public sealed record InheritedPromise(InterfaceSymbol? Interface, FunctionSymbol Member, SyntaxNode Line)
{
    public CheckedFile? SimpleModule { get; init; }
}

public sealed partial class DataTypeSymbol
{
    public IReadOnlyList<InterfaceConformance> Conformances => Definition.DeclaredConformances;

    internal IReadOnlyList<InterfaceConformance> DeclaredConformances { get; set; } = [];
}

internal static class Conformance
{
    internal static string? SignatureDifference(FunctionSymbol wanted, FunctionSymbol given, bool refinement = false)
    {
        var differences = new List<string>();
        if (wanted.ChangesOwner != given.ChangesOwner)
        {
            differences.Add(wanted.ChangesOwner ? "it must be 'mut fn'" : "it must be 'fn' without 'mut'");
        }

        if (given.IsAsync != (refinement && wanted.IsAsync))
        {
            differences.Add(wanted.IsAsync && refinement ? "it must be 'async fn'" : "it must be 'fn' without 'async'");
        }

        var bindings = new Dictionary<AgniType, AgniType>();
        if (refinement)
        {
            if (wanted.TypeParameters.Count != given.TypeParameters.Count
                || wanted.TypeParameters.Zip(given.TypeParameters).Any(pair =>
                    pair.First.Limit?.Name != pair.Second.Limit?.Name || pair.First.Limit?.Interface != pair.Second.Limit?.Interface))
            {
                return "it must take the same type parameters with the same limits";
            }

            foreach ((AgniType expected, AgniType actual) in wanted.TypeParameters.Zip(given.TypeParameters))
            {
                bindings.Add(expected, actual);
            }
        }

        AgniType InGiven(AgniType type) => bindings.Count == 0
            ? type : GenericData.Replace(type, parameter => bindings.GetValueOrDefault(parameter, parameter));

        if (InGiven(wanted.ReturnType) != given.ReturnType)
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
                if (expected.Name != actual.Name || InGiven(expected.Type) != actual.Type || expected.Marker != actual.Marker)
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
