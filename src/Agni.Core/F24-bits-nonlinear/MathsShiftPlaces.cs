using Agni.Semantics;

namespace Agni.Core;

public static class MathsShiftPlaces
{
    public static bool Has(string function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return IsPromiseLine(function) || IsInvariant(function) || IsTypeRule(function);
    }

    public static string Where(CoreProgram program, string function)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(function);
        string owner = program.ShownName(function);
        return IsInvariant(function) ? "a loop invariant in " + owner
            : IsTypeRule(function) ? "the rule of " + owner
            : "the promise of " + owner;
    }

    private static bool IsPromiseLine(string function) =>
        function.Contains("$requires$", StringComparison.Ordinal) || function.Contains("$ensures$", StringComparison.Ordinal);

    private static bool IsInvariant(string function) => function.Contains("$invariant$", StringComparison.Ordinal);

    private static bool IsTypeRule(string function) =>
        function.EndsWith(RangeTypeSymbol.HelperSuffix, StringComparison.Ordinal) && function.IndexOf('$', StringComparison.Ordinal) == function.Length - RangeTypeSymbol.HelperSuffix.Length;
}
