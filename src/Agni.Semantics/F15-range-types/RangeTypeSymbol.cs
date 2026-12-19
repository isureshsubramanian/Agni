using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed class RangeTypeSymbol : Symbol
{
    public const string HelperSuffix = "$rule";

    public const string ConversionName = "from";

    internal RangeTypeSymbol(string name, AgniType type, bool isPublic, SyntaxNode declaration, TextSpan nameSpan, SyntaxNode rule, string ruleText, RangeTypeSymbol? parent = null)
        : base(name, SymbolKind.DataType, type, declaration, nameSpan)
    {
        IsPublic = isPublic;
        Rule = rule;
        RuleText = ruleText;
        Parent = parent;
        Value = new ParameterSymbol("value", type.Base!, ParameterMarker.None, null, rule.Span);
    }

    public AgniType Base => Type.Base!;

    public bool IsPublic { get; }

    public RangeTypeSymbol? Parent { get; }

    public IReadOnlyList<RangeTypeSymbol> Chain
    {
        get
        {
            var chain = new List<RangeTypeSymbol>();
            for (RangeTypeSymbol? current = this; current is not null; current = current.Parent)
            {
                chain.Insert(0, current);
            }

            return chain;
        }
    }

    public bool Descends(RangeTypeSymbol ancestor)
    {
        for (RangeTypeSymbol? current = this; current is not null; current = current.Parent)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    public SyntaxNode Rule { get; }

    public string RuleText { get; }

    public ParameterSymbol Value { get; }

    public string Helper => Name + HelperSuffix;

    public string FailureText => "the value does not fit " + Name + " where " + RuleText;
}
