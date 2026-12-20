using System.Numerics;

namespace Agni.Kernel.Second;

internal static class RuleFormula
{
    internal static Node Le(Node a, Node b) => Node.Make("<=", a, b);
    internal static Node Lt(Node a, Node b) => Node.Make("<", a, b);
    internal static Node Eq(Node a, Node b) => Node.Make("=", a, b);
    internal static Node Or(Node a, Node b) => Node.Make("or", a, b);
    internal static Node Not(Node formula) => Node.Make("not", formula);
    internal static Node Implies(Node a, Node b) => Node.Make("implies", a, b);
    internal static Node ForAll(Node variable, Node formula) => new("forall", variable.Name, BigInteger.Zero, false, formula);

    internal static Node And(params Node[] formulas)
    {
        Node result = formulas[^1];
        for (int index = formulas.Length - 2; index >= 0; index--)
        {
            result = Node.Make("and", formulas[index], result);
        }
        return result;
    }
}
