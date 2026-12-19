using System.Reflection.Metadata;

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
        ClrType int32 = ClrType.ExitCode;
        ClrType character = ClrType.FromPrimitive(PrimitiveTypeCode.Char);
        ClrType formatProvider = Type("System.IFormatProvider");
        SourceLocation = Type("Agni.Runtime.SourceLocation");
        ClrType checkedInt = Type("Agni.Runtime.CheckedInt");
        ClrType console = Type("System.Console");
        ClrType textWriter = Type("System.IO.TextWriter");
        ClrType culture = Type("System.Globalization.CultureInfo");
        ClrType rounding = Type("System.MidpointRounding");

        WriteLine = Method(console, "WriteLine", text);
        StandardError = Method(console, "get_Error");
        WriterWrite = Method(textWriter, "Write", text);
        WriterFlush = Method(textWriter, "Flush");
        Exit = Method(Type("System.Environment"), "Exit", int32);
        Concat = Method(text, "Concat", text, text);
        TextEquals = Method(text, "Equals", text, text);
        IndexOf = Method(text, "IndexOf", character);
        SubstringFrom = Method(text, "Substring", int32);
        SubstringRange = Method(text, "Substring", int32, int32);
        InvariantCulture = Method(culture, "get_InvariantCulture");
        IntToText = Method(whole, "ToString", formatProvider);
        Int32ToText = Method(int32, "ToString", formatProvider);
        Int32Parse = Method(int32, "Parse", text, formatProvider);
        FloatToText = Method(real, "ToString", text, formatProvider);
        IsNaN = Method(real, "IsNaN", real);
        IsPositiveInfinity = Method(real, "IsPositiveInfinity", real);
        IsNegativeInfinity = Method(real, "IsNegativeInfinity", real);
        RoundAwayFromZero = Method(Type("System.Math"), "Round", real, rounding);
        Add = Method(checkedInt, "Add", whole, whole, SourceLocation);
        Subtract = Method(checkedInt, "Subtract", whole, whole, SourceLocation);
        Multiply = Method(checkedInt, "Multiply", whole, whole, SourceLocation);
        Divide = Method(checkedInt, "Divide", whole, whole, SourceLocation);
        Remainder = Method(checkedInt, "Remainder", whole, whole, SourceLocation);
        Negate = Method(checkedInt, "Negate", whole, SourceLocation);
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

    public MethodTarget StandardError { get; }

    public MethodTarget WriterWrite { get; }

    public MethodTarget WriterFlush { get; }

    public MethodTarget Exit { get; }

    public MethodTarget Concat { get; }

    public MethodTarget TextEquals { get; }

    public MethodTarget IndexOf { get; }

    public MethodTarget SubstringFrom { get; }

    public MethodTarget SubstringRange { get; }

    public MethodTarget InvariantCulture { get; }

    public MethodTarget IntToText { get; }

    public MethodTarget Int32ToText { get; }

    public MethodTarget Int32Parse { get; }

    public MethodTarget FloatToText { get; }

    public MethodTarget IsNaN { get; }

    public MethodTarget IsPositiveInfinity { get; }

    public MethodTarget IsNegativeInfinity { get; }

    public MethodTarget RoundAwayFromZero { get; }

    public MethodTarget Add { get; }

    public MethodTarget Subtract { get; }

    public MethodTarget Multiply { get; }

    public MethodTarget Divide { get; }

    public MethodTarget Remainder { get; }

    public MethodTarget Negate { get; }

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
