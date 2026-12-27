using System.Runtime.CompilerServices;

namespace Agni.Semantics;

public static partial class BuiltInTypes
{
    public const string Some = "Some";

    public const string None = "None";

    public const string Ok = "Ok";

    public const string Err = "Err";

    public const string ValueField = "value";

    public const string ErrorField = "error";

    public const string ResultName = "Result";

    public const string ForeignErrorName = "ForeignError";

    private static readonly Lock Gate = new();
    private static readonly ConditionalWeakTable<AgniType, AgniType> Options = new();
    private static readonly ConditionalWeakTable<AgniType, Dictionary<AgniType, AgniType>> Results = new();

    public static AgniType ForeignError { get; } = MakeForeignError();

    public static bool IsCaseName(string name) =>
        name is Some or None or Ok or Err;

    public static AgniType OptionOf(AgniType element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (element.IsError || element.Kind == TypeKind.Nothing)
        {
            return AgniType.Error;
        }

        lock (Gate)
        {
            if (!Options.TryGetValue(element, out AgniType? option))
            {
                option = MakeOption(element);
                Options.Add(element, option);
            }

            return option;
        }
    }

    public static AgniType ResultOf(AgniType success, AgniType failure)
    {
        ArgumentNullException.ThrowIfNull(success);
        ArgumentNullException.ThrowIfNull(failure);
        if (success.IsError || failure.IsError || failure.Kind == TypeKind.Nothing)
        {
            return AgniType.Error;
        }

        lock (Gate)
        {
            Dictionary<AgniType, AgniType> byFailure = Results.GetOrCreateValue(success);
            if (!byFailure.TryGetValue(failure, out AgniType? result))
            {
                result = MakeResult(success, failure);
                byFailure.Add(failure, result);
            }

            return result;
        }
    }

    public static bool IsOkWithoutValue(CaseSymbol made)
    {
        ArgumentNullException.ThrowIfNull(made);
        return made.Owner.Type.Kind == TypeKind.Result && made.Index == 0 && made.Fields.Count == 0;
    }

    private static AgniType MakeOption(AgniType element)
    {
        AgniType type = AgniType.ForBuiltIn(TypeKind.Option, element.Name + "?", element, null);
        var data = new DataTypeSymbol(type.Name, type, isPublic: true, declaration: null, default);
        var some = new CaseSymbol(Some, data, 0, null, default);
        some.Add(new FieldSymbol(ValueField, element, some, 0, null, default));
        data.Add(some);
        data.Add(new CaseSymbol(None, data, 1, null, default));
        return type;
    }

    private static AgniType MakeResult(AgniType success, AgniType failure)
    {
        AgniType type = AgniType.ForBuiltIn(TypeKind.Result, $"{ResultName}<{success.Name}, {failure.Name}>", success, failure);
        var data = new DataTypeSymbol(type.Name, type, isPublic: true, declaration: null, default);
        var ok = new CaseSymbol(Ok, data, 0, null, default);
        if (success.Kind != TypeKind.Nothing)
        {
            ok.Add(new FieldSymbol(ValueField, success, ok, 0, null, default));
        }

        data.Add(ok);
        var err = new CaseSymbol(Err, data, 1, null, default);
        err.Add(new FieldSymbol(ErrorField, failure, err, 0, null, default));
        data.Add(err);
        return type;
    }

    public const string LibraryErrorKindField = "kind";

    public const string LibraryErrorMessageField = "message";

    internal static AgniType MakeHandleError(string name, HandleLibrary library)
    {
        AgniType type = AgniType.ForData(TypeKind.Record, name);
        type.IsHandleError = true;
        type.Library = library;
        var data = new DataTypeSymbol(name, type, isPublic: true, declaration: null, default);
        var made = new CaseSymbol(name, data, 0, null, default);
        made.Add(new FieldSymbol(LibraryErrorKindField, AgniType.Text, made, 0, null, default));
        made.Add(new FieldSymbol(LibraryErrorMessageField, AgniType.Text, made, 1, null, default));
        data.Add(made);
        return type;
    }

    private static AgniType MakeForeignError()
    {
        AgniType type = AgniType.ForData(TypeKind.Record, ForeignErrorName);
        var data = new DataTypeSymbol(ForeignErrorName, type, isPublic: true, declaration: null, default);
        data.Add(new CaseSymbol(ForeignErrorName, data, 0, null, default));
        return type;
    }
}
