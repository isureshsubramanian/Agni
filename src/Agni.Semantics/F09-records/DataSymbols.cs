using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed partial class DataTypeSymbol : Symbol
{
    private readonly List<CaseSymbol> _cases = [];
    private readonly List<MemberFunction> _members = [];

    internal DataTypeSymbol(string name, AgniType type, bool isPublic, SyntaxNode? declaration, TextSpan nameSpan)
        : base(name, SymbolKind.DataType, type, declaration, nameSpan)
    {
        Definition = this;
        IsPublic = isPublic;
        type.Attach(this);
    }

    public bool IsChoice => Type.Kind is TypeKind.Choice or TypeKind.Option or TypeKind.Result;

    public bool IsBuiltIn => Type.IsBuiltInData;

    public bool IsPublic { get; }

    public bool IsKeeper { get; internal init; }

    public IReadOnlyList<CaseSymbol> Cases => Definition == this ? _cases : Definition.HasExpandingFields ? [] : AppliedCases();

    public IReadOnlyList<AgniType> Arguments => Definition == this ? TypeParameters : TypeArguments;

    public IReadOnlyList<MemberFunction> Members => Definition._members;

    public CaseSymbol? FindCase(string name) => Cases.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));

    public MemberFunction? FindMember(string name) =>
        Members.FirstOrDefault(m => string.Equals(m.Function.Name, name, StringComparison.Ordinal));

    internal void Add(CaseSymbol symbol) => _cases.Add(symbol);

    internal void Add(MemberFunction member) => _members.Add(member);
}

public sealed class CaseSymbol : Symbol
{
    private readonly List<FieldSymbol> _fields = [];

    internal CaseSymbol(string name, DataTypeSymbol owner, int index, SyntaxNode? declaration, TextSpan nameSpan)
        : base(name, SymbolKind.Case, owner.Type, declaration, nameSpan)
    {
        Owner = owner;
        Index = index;
    }

    public DataTypeSymbol Owner { get; }

    public int Index { get; }

    public ChoiceHttpStatus? HttpStatus
    {
        get => Owner == Owner.Definition ? field : Owner.Definition.Cases[Index].HttpStatus;
        internal set;
    }

    internal bool ConvertsFailure
    {
        get => Owner == Owner.Definition ? field : Owner.Definition.Cases[Index].ConvertsFailure;
        set;
    }

    public IReadOnlyList<FieldSymbol> Fields => _fields;

    public string JsonName { get => field ?? Name; internal set; }

    public bool HasJsonMark { get; internal set; }

    public FieldSymbol? FindField(string name) => _fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));

    internal void Add(FieldSymbol field) => _fields.Add(field);
}

public sealed class FieldSymbol : Symbol
{
    internal FieldSymbol(string name, AgniType type, CaseSymbol owner, int index, SyntaxNode? declaration, TextSpan nameSpan)
        : base(name, SymbolKind.Field, type, declaration, nameSpan)
    {
        Owner = owner;
        Index = index;
    }

    public CaseSymbol Owner { get; }

    public int Index { get; }

    public string JsonName { get => field ?? Name; internal set; }

    public bool HasJsonMark { get; internal set; }

    public bool IsJsonText { get; internal set; }
}

public sealed class MemberFunction
{
    internal MemberFunction(FunctionSymbol function, DataTypeSymbol owner, SyntaxNode declaration)
    {
        Function = function;
        Owner = owner;
        Declaration = declaration;
    }

    public FunctionSymbol Function { get; }

    public DataTypeSymbol Owner { get; }

    public SyntaxNode Declaration { get; }

    public string QualifiedName => Owner.Name + "." + Function.Name;
}
