namespace Agni.Semantics;

sealed class OwnerExpression(string kind, string text = "", params OwnerExpression[] operands)
{
    public string Kind => kind;
    public string Text => text;
    public OwnerExpression[] Operands => operands;

    public string? Type;
    public OwnerExpression[] ValueSources = [];
    public string? Qualifier;
    public OwnerQuery? Query;
    public OwnerSource? From;
    public string? Column;
}
