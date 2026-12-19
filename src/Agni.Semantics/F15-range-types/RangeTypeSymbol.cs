using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed class RangeTypeSymbol : Symbol
{
    public const string HelperSuffix = "$rule";

    public const string ConversionName = "from";

    internal RangeTypeSymbol(string name, AgniType type, bool isPublic, SyntaxNode declaration, TextSpan nameSpan, SyntaxNode rule, string ruleText)
        : base(name, SymbolKind.DataType, type, declaration, nameSpan)
    {
        IsPublic = isPublic;
        Rule = rule;
        RuleText = ruleText;
        Value = new ParameterSymbol("value", type.Base!, ParameterMarker.None, null, rule.Span);
    }

    public AgniType Base => Type.Base!;

    public bool IsPublic { get; }

    public SyntaxNode Rule { get; }

    public string RuleText { get; }

    public ParameterSymbol Value { get; }

    public string Helper => Name + HelperSuffix;

    public string FailureText => "the value does not fit " + Name + " where " + RuleText;
}
