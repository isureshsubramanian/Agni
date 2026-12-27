using System.Reflection.Metadata;
using Agni.Core;

namespace Agni.Emit;

internal static class DatabaseCode
{
    public static ClrType Database { get; } = Named("LibraryHandle");

    public static ClrType OwnDatabase { get; } = Named("AgniDatabase");

    public static ClrType Opening { get; } = Named("DatabaseOpening");

    public static ClrType Answer { get; } = Named("DatabaseAnswer");

    public static ClrType Values { get; } = Named("DatabaseValues");

    public static ClrType Command { get; } = Named("DatabaseCommand");

    public static ClrType Lists { get; } = Named("DatabaseLists");

    public static ClrType Texts { get; } = ClrType.ArrayOf(ClrType.AgniText);

    public static bool IsDatabaseType(ClrType type) =>
        type.Equals(Database) || type.Equals(Opening) || type.Equals(Answer) || type.Equals(Values);

    private static ClrType Named(string name) => ClrType.Runtime(RuntimeData.Namespace, name);
}

internal sealed partial class CodeGenBody
{
    private void WriteDatabaseCall(CoreDatabaseCall call)
    {
        RuntimeData runtime = _context.Runtime;
        switch (call.Action)
        {
            case CoreDatabaseAction.Open when call.Package is { } package:
                _method.LoadText(package);
                _method.Call(runtime.Method(DatabaseCode.Database, "OpenLibrary", ClrType.AgniText));
                break;
            case CoreDatabaseAction.Named:
                WriteExpression(Needed(call.Database, call));
                _method.LoadText(call.Function ?? throw new InvalidOperationException("The library call has no function name."));
                WriteExpression(Needed(call.Values, call));
                _method.Call(runtime.Method(DatabaseCode.Database, "Ask", ClrType.AgniText, DatabaseCode.Values));
                break;
            case CoreDatabaseAction.Open:
                Agni.Semantics.DatabaseSettings settings = _context.Program.Database
                    ?? throw new InvalidOperationException("The program opens a database, but it carries no database settings.");
                _method.LoadText(CoreDatabaseNames.Engine(settings.Engine));
                _method.LoadText(settings.Description?.ToText() ?? string.Empty);
                _method.Call(runtime.Method(DatabaseCode.OwnDatabase, "Open", ClrType.AgniText, ClrType.AgniText));
                break;
            case CoreDatabaseAction.Begin or CoreDatabaseAction.Save or CoreDatabaseAction.Undo:
                WriteExpression(Needed(call.Database, call));
                _method.Call(runtime.Method(DatabaseCode.Database, call.Action.ToString()));
                break;
            default:
                WriteExpression(Needed(call.Database, call));
                WriteCommand(call);
                WriteExpression(Needed(call.Values, call));
                WriteExpression(Needed(call.Most, call));
                _method.Call(runtime.Method(DatabaseCode.Database, call.Action.ToString(), DatabaseCode.Command, DatabaseCode.Values, ClrType.AgniInt));
                break;
        }
    }

    private static CoreExpression Needed(CoreExpression? part, CoreDatabaseCall call) =>
        part ?? throw new InvalidOperationException("The database call " + call.Action + " is missing one of its parts.");

    private void WriteCommand(CoreDatabaseCall call)
    {
        Agni.Semantics.SqlCommandText command = call.Command ?? throw new InvalidOperationException("The database call " + call.Action + " has no command.");
        _method.LoadText(command.Written);
        _method.LoadText(command.Sent);
        _method.LoadText(command.Verb);
        if (command.InsertTable is { } table)
        {
            _method.LoadText(table);
        }
        else
        {
            _method.Emit(ILOpCode.Ldnull);
        }

        LoadTexts(command.InsertColumns);
        LoadTexts([.. call.Fields.Select(static field => field.Name + ":" + field.Type)]);
        _method.NewObject(_context.Runtime.Method(
            DatabaseCode.Command,
            ".ctor",
            ClrType.AgniText,
            ClrType.AgniText,
            ClrType.AgniText,
            ClrType.AgniText,
            DatabaseCode.Texts,
            DatabaseCode.Texts));
    }

    private void LoadTexts(IReadOnlyList<string> texts)
    {
        _method.LoadInt32(texts.Count);
        _method.NewArray(ClrType.AgniText);
        for (int i = 0; i < texts.Count; i++)
        {
            _method.Emit(ILOpCode.Dup);
            _method.LoadInt32(i);
            _method.LoadText(texts[i]);
            _method.Emit(ILOpCode.Stelem_ref);
        }
    }

    private void WriteDatabaseValue(CoreDatabaseValue value)
    {
        RuntimeData runtime = _context.Runtime;
        if (value.Part == CoreDatabasePart.NewValues)
        {
            _method.NewObject(runtime.Method(DatabaseCode.Values, ".ctor"));
            return;
        }

        foreach (CoreExpression argument in value.Arguments)
        {
            WriteOperand(argument, quiet: true);
        }

        ClrType owner = CodeGenerator.ClrTypeOf(value.Arguments[0].Type);
        switch (value.Part)
        {
            case CoreDatabasePart.AddValue when value.Arguments.Count == 1:
                _method.Call(runtime.Method(owner, "AddNone"));
                break;
            case CoreDatabasePart.AddValue:
                CoreType added = value.Arguments[1].Type;
                _method.Call(runtime.Method(owner, "Add" + ValueName(added), CodeGenerator.ClrTypeOf(added)));
                break;
            case CoreDatabasePart.AddList:
                CoreType list = value.Arguments[1].Type;
                ClrType item = CodeGenerator.ClrTypeOf(list.Arguments[0]);
                string plural = ValueName(list.Arguments[0]) + "s";
                _method.Call(runtime.Method(DatabaseCode.Lists, plural, CodeGenerator.ClrTypeOf(list)));
                _method.Call(runtime.Method(owner, "Add" + plural, ClrType.ArrayOf(item)));
                break;
            case CoreDatabasePart.EndRow:
                _method.Call(runtime.Method(owner, "EndRow"));
                break;
            case CoreDatabasePart.IsNone:
                _method.Call(runtime.Method(owner, "NoneAt", ClrType.AgniInt, ClrType.AgniInt));
                break;
            case CoreDatabasePart.Value:
                _method.Call(runtime.Method(owner, ValueName(value.Type) + "At", ClrType.AgniInt, ClrType.AgniInt));
                break;
            case CoreDatabasePart.ForUser or CoreDatabasePart.WithLimit:
                _method.Call(runtime.Method(owner, value.Part.ToString(), CodeGenerator.ClrTypeOf(value.Arguments[1].Type)));
                break;
            case CoreDatabasePart.Fail:
                _method.Call(runtime.Method(owner, "Fail", ClrType.AgniText, ClrType.AgniText));
                break;
            default:
                _method.Call(runtime.Method(owner, value.Part switch
                {
                    CoreDatabasePart.Failed => "get_Failed",
                    CoreDatabasePart.FailureKind => "get_FailureKind",
                    CoreDatabasePart.FailureMessage => "get_FailureMessage",
                    CoreDatabasePart.Opened => "get_Database",
                    CoreDatabasePart.Changed => "get_Changed",
                    CoreDatabasePart.Count => "get_Count",
                    _ => throw new InvalidOperationException("The code generator does not know the database step " + value.Part + "."),
                }));
                if (value.Part == CoreDatabasePart.Opened && _guard is not null)
                {
                    _method.Emit(ILOpCode.Dup);
                    CallGuard("Began", DatabaseCode.Database);
                }

                break;
        }
    }

    private static string ValueName(CoreType type) => type.Kind switch
    {
        CoreTypeKind.IntType => "Int",
        CoreTypeKind.FloatType => "Float",
        CoreTypeKind.Bool => "Bool",
        CoreTypeKind.Text => "Text",
        _ => throw new InvalidOperationException("A database value cannot have the type " + type.Name + "."),
    };
}
