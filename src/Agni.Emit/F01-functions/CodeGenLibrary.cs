namespace Agni.Emit;

internal sealed class CodeGenLibrary
{
    private readonly ReferenceCatalog _catalog;
    private readonly List<string> _problems = [];

    private CodeGenLibrary(ReferenceCatalog catalog)
    {
        _catalog = catalog;
        ClrType text = ClrType.AgniText;
        ClrType whole = ClrType.AgniInt;
        ClrType real = ClrType.AgniFloat;
        ClrType truth = ClrType.AgniBool;
        ClrType int32 = ClrType.ExitCode;
        SourceLocation = Type("Agni.Runtime.SourceLocation");
        ClrType checkedInt = Type("Agni.Runtime.CheckedInt");
        ClrType checkedProgram = Type("Agni.Runtime.CheckedProgram");
        ClrType agniText = Type("Agni.Runtime.AgniText");
        QuoteText = Method(Type("Agni.Runtime.DataText"), "Quote", text);

        WriteLine = Method(Type("Agni.Runtime.ProgramOutput"), "Print", text);
        UseUtf8 = Method(Type("Agni.Runtime.ProgramOutput"), "UseUtf8");
        Concat = Method(Type("Agni.Runtime.SizeLimit"), "ConcatAt", text, text, SourceLocation);
        TextEquals = Method(text, "Equals", text, text);
        IntText = Method(agniText, "OfInt", whole);
        CompareText = Method(agniText, "Compare", text, text);
        TextLength = Method(agniText, "Length", text);
        TextPart = Method(agniText, "Part", text, whole, whole, text, SourceLocation);
        TextAt = Method(agniText, "At", text, whole, text, SourceLocation);
        TextContains = Method(agniText, "Contains", text, text);
        TextStartsWith = Method(agniText, "StartsWith", text, text);
        TextEndsWith = Method(agniText, "EndsWith", text, text);
        ByteText = Method(agniText, "OfByte", ClrType.AgniByte);
        BoolText = Method(agniText, "OfBool", truth);
        FloatText = Method(agniText, "OfFloat", real);
        Add = Method(checkedInt, "Add", whole, whole, SourceLocation);
        Subtract = Method(checkedInt, "Subtract", whole, whole, SourceLocation);
        Multiply = Method(checkedInt, "Multiply", whole, whole, SourceLocation);
        Divide = Method(checkedInt, "Divide", whole, whole, SourceLocation);
        Remainder = Method(checkedInt, "Remainder", whole, whole, SourceLocation);
        Negate = Method(checkedInt, "Negate", whole, SourceLocation);
        FloatIsNaN = Method(real, nameof(double.IsNaN), real);
        FloatIsFinite = Method(real, nameof(double.IsFinite), real);
        Round = Method(checkedProgram, "Round", real, SourceLocation);
        RoundFloat = Method(Type("System.Math"), nameof(Math.Round), real, Type("System.MidpointRounding"));
        ShiftLeft = Method(checkedProgram, "ShiftLeft", whole, whole, SourceLocation);
        ShiftRight = Method(checkedProgram, "ShiftRight", whole, whole, SourceLocation);
        PromiseShiftLeft = Method(checkedProgram, "PromiseShiftLeft", whole, whole, text, SourceLocation);
        Assert = Method(checkedProgram, "Assert", truth, text, SourceLocation);
        Present = Method(checkedProgram, "Present", truth, SourceLocation);
        Failed = Method(checkedProgram, "Failed", text, SourceLocation);
        ClrType promiseChecks = Type("Agni.Runtime.PromiseChecks");
        Requires = Method(promiseChecks, "Requires", truth, text, text, SourceLocation);
        Ensures = Method(promiseChecks, "Ensures", truth, text, text, SourceLocation);
        Invariant = Method(promiseChecks, "Invariant", truth, text, text, SourceLocation);
        ClrType ranges = Type("Agni.Runtime.RangeChecks");
        RangeRule = Method(ranges, "Rule", truth, text, text, SourceLocation);
        RangeRuleAt = Method(ranges, "RuleAt", text, text, text, text, SourceLocation);
        ExitCode = Method(checkedProgram, "ExitCode", whole, text, SourceLocation);
        Visited = Type("Agni.Runtime.VisitedValues");
        VisitedEnsure = Method(Visited, "Ensure", Visited);
        VisitedFirst = Method(Visited, "First", whole, ClrType.AnyObject);
        Outcome<MethodTarget> constructor = _catalog.FindConstructor(SourceLocation, [text, int32, int32]);
        if (!constructor.Succeeded)
        {
            _problems.AddRange(constructor.Problems);
        }

        NewSourceLocation = constructor.Succeeded ? constructor.Value : WriteLine;
    }

    public IReadOnlyList<string> Problems => _problems;

    public ClrType SourceLocation { get; }

    public MethodTarget NewSourceLocation { get; }

    public MethodTarget WriteLine { get; }

    public MethodTarget UseUtf8 { get; }

    public MethodTarget QuoteText { get; }

    public MethodTarget Concat { get; }

    public MethodTarget TextEquals { get; }

    public MethodTarget IntText { get; }

    public MethodTarget CompareText { get; }

    public MethodTarget TextLength { get; }

    public MethodTarget TextPart { get; }

    public MethodTarget TextAt { get; }

    public MethodTarget TextContains { get; }

    public MethodTarget TextStartsWith { get; }

    public MethodTarget TextEndsWith { get; }

    public MethodTarget ByteText { get; }

    public MethodTarget BoolText { get; }

    public MethodTarget FloatText { get; }

    public MethodTarget Add { get; }

    public MethodTarget Subtract { get; }

    public MethodTarget Multiply { get; }

    public MethodTarget Divide { get; }

    public MethodTarget Remainder { get; }

    public MethodTarget Negate { get; }

    public MethodTarget FloatIsNaN { get; }

    public MethodTarget FloatIsFinite { get; }

    public MethodTarget Round { get; }

    public MethodTarget RoundFloat { get; }

    public MethodTarget ShiftLeft { get; }

    public MethodTarget ShiftRight { get; }

    public MethodTarget PromiseShiftLeft { get; }

    public MethodTarget Assert { get; }

    public MethodTarget Present { get; }

    public MethodTarget Failed { get; }

    public MethodTarget Requires { get; }

    public MethodTarget Ensures { get; }

    public MethodTarget Invariant { get; }

    public MethodTarget RangeRule { get; }

    public MethodTarget RangeRuleAt { get; }

    public MethodTarget ExitCode { get; }

    public ClrType Visited { get; }

    public MethodTarget VisitedEnsure { get; }

    public MethodTarget VisitedFirst { get; }

    public static Outcome<CodeGenLibrary> Open(ReferenceCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var library = new CodeGenLibrary(catalog);
        return library._problems.Count == 0
            ? Outcome.Ok(library)
            : Outcome.Failed<CodeGenLibrary>(string.Join(" ", library._problems));
    }

    private ClrType Type(string fullName)
    {
        Outcome<ClrType> type = _catalog.FindType(fullName);
        if (type.Succeeded)
        {
            return type.Value;
        }

        _problems.AddRange(type.Problems);
        return ClrType.AnyObject;
    }

    private MethodTarget Method(ClrType owner, string name, params ClrType[] parameters)
    {
        Outcome<MethodTarget> method = _catalog.FindMethod(owner, name, parameters);
        if (method.Succeeded)
        {
            return method.Value;
        }

        _problems.AddRange(method.Problems);
        return null!;
    }
}
