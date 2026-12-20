namespace Agni.Syntax;

public enum EditKind
{
    AddLine,
    ReplaceLine,
    RemoveLine,
    ReplaceBody,
    InsertFunction,
    InsertLemma,
    RenameLocal,
}

public sealed record EditInstruction(
    EditKind Kind,
    string? Function = null,
    int? Loop = null,
    string? Line = null,
    string? Text = null,
    string? Name = null,
    string? To = null,
    string? After = null)
{
    public const string FunctionField = "fn";
    public const string LoopField = "loop";
    public const string LineField = "line";
    public const string TextField = "text";
    public const string NameField = "name";
    public const string ToField = "to";
    public const string AfterField = "after";

    public static IReadOnlyList<(EditKind Kind, string Name, string[] Required, string[] Optional, string Help)> Forms { get; } =
    [
        (EditKind.AddLine, "add-line", [FunctionField, TextField], [LoopField],
            "add a requires, ensures or decreases line to a function or lemma, or an invariant or decreases line to its loop number --loop"),
        (EditKind.ReplaceLine, "replace-line", [FunctionField, LineField, TextField], [LoopField],
            "replace one such line, chosen by its number or its exact text with --line"),
        (EditKind.RemoveLine, "remove-line", [FunctionField, LineField], [LoopField],
            "remove one such line, chosen by its number or its exact text with --line"),
        (EditKind.ReplaceBody, "replace-body", [FunctionField, TextField], [],
            "replace the body { ... } of a function or lemma"),
        (EditKind.InsertFunction, "insert-function", [TextField], [AfterField],
            "insert a new function, after the item named by --after or at the end of the file"),
        (EditKind.InsertLemma, "insert-lemma", [TextField], [AfterField],
            "insert a new lemma (helper fact), after the item named by --after or at the end of the file"),
        (EditKind.RenameLocal, "rename-local", [FunctionField, NameField, ToField], [],
            "rename a let, var or for name inside one function everywhere it is used"),
    ];

    public static string NameOf(EditKind kind) => Forms.First(f => f.Kind == kind).Name;

    public static EditKind? Find(string name) =>
        Forms.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal)) is { Name: not null } form ? form.Kind : null;

    public string? Field(string field) => field switch
    {
        FunctionField => Function,
        LoopField => Loop?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        LineField => Line,
        TextField => Text,
        NameField => Name,
        ToField => To,
        AfterField => After,
        _ => null,
    };
}
