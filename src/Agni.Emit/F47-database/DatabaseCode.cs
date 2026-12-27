using System.Reflection.Metadata;
using Agni.Core;

namespace Agni.Emit;

internal static class HandleCode
{
    public static ClrType Database { get; } = Named("LibraryHandle");

    public static ClrType Opening { get; } = Named("LibraryOpening");

    public static ClrType Answer { get; } = Named("LibraryAnswer");

    public static ClrType Values { get; } = Named("LibraryValues");

    public static ClrType Command { get; } = Named("LibraryCommand");

    public static ClrType Lists { get; } = Named("LibraryLists");

    public static ClrType Texts { get; } = ClrType.ArrayOf(ClrType.AgniText);

    public static bool IsDatabaseType(ClrType type) =>
        type.Equals(Database) || type.Equals(Opening) || type.Equals(Answer) || type.Equals(Values);

    private static ClrType Named(string name) => ClrType.Runtime(RuntimeData.Namespace, name);
}

internal sealed partial class CodeGenBody
{
    private void WriteHandleCall(CoreHandleCall call)
    {
        RuntimeData runtime = _context.Runtime;
        switch (call.Action)
        {
            case CoreHandleAction.Named:
                WriteExpression(Needed(call.Database, call));
                _method.LoadText(call.Function ?? throw new InvalidOperationException("The library call has no function name."));
                WriteExpression(Needed(call.Values, call));
                _method.Call(runtime.Method(HandleCode.Database, "Ask", ClrType.AgniText, HandleCode.Values));
                break;
            case CoreHandleAction.Open:
                string library = call.Package ?? Agni.Semantics.HandleLibrary.DatabasePackage;
                _method.LoadText(library);
                if (library == Agni.Semantics.HandleLibrary.DatabasePackage)
                {
                    Agni.Semantics.DatabaseSettings settings = _context.Program.Database
                        ?? throw new InvalidOperationException("The program opens a database, but it carries no database settings.");
                    LoadTexts([CoreHandleNames.Engine(settings.Engine), settings.Description?.ToText() ?? string.Empty]);
                }
                else
                {
                    LoadTexts([]);
                }

                _method.Call(runtime.Method(HandleCode.Database, "OpenLibrary", ClrType.AgniText, HandleCode.Texts));
                break;
            case CoreHandleAction.Begin or CoreHandleAction.Save or CoreHandleAction.Undo:
                WriteExpression(Needed(call.Database, call));
                _method.Call(runtime.Method(HandleCode.Database, call.Action.ToString()));
                break;
            default:
                WriteExpression(Needed(call.Database, call));
                WriteCommand(call);
                WriteExpression(Needed(call.Values, call));
                WriteExpression(Needed(call.Most, call));
                _method.Call(runtime.Method(HandleCode.Database, call.Action.ToString(), HandleCode.Command, HandleCode.Values, ClrType.AgniInt));
                break;
        }
    }

    private static CoreExpression Needed(CoreExpression? part, CoreHandleCall call) =>
        part ?? throw new InvalidOperationException("The database call " + call.Action + " is missing one of its parts.");

    private void WriteCommand(CoreHandleCall call)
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
            HandleCode.Command,
            ".ctor",
            ClrType.AgniText,
            ClrType.AgniText,
            ClrType.AgniText,
            ClrType.AgniText,
            HandleCode.Texts,
            HandleCode.Texts));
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

    private void WriteHandleValue(CoreHandleValue value)
    {
        RuntimeData runtime = _context.Runtime;
        if (value.Part == CoreHandlePart.NewValues)
        {
            _method.NewObject(runtime.Method(HandleCode.Values, ".ctor"));
            return;
        }

        foreach (CoreExpression argument in value.Arguments)
        {
            WriteOperand(argument, quiet: true);
        }

        ClrType owner = CodeGenerator.ClrTypeOf(value.Arguments[0].Type);
        switch (value.Part)
        {
            case CoreHandlePart.AddValue when value.Arguments.Count == 1:
                _method.Call(runtime.Method(owner, "AddNone"));
                break;
            case CoreHandlePart.AddValue:
                CoreType added = value.Arguments[1].Type;
                _method.Call(runtime.Method(owner, "Add" + ValueName(added), CodeGenerator.ClrTypeOf(added)));
                break;
            case CoreHandlePart.AddList:
                CoreType list = value.Arguments[1].Type;
                ClrType item = CodeGenerator.ClrTypeOf(list.Arguments[0]);
                string plural = ValueName(list.Arguments[0]) + "s";
                _method.Call(runtime.Method(HandleCode.Lists, plural, CodeGenerator.ClrTypeOf(list)));
                _method.Call(runtime.Method(owner, "Add" + plural, ClrType.ArrayOf(item)));
                break;
            case CoreHandlePart.EndRow:
                _method.Call(runtime.Method(owner, "EndRow"));
                break;
            case CoreHandlePart.IsNone:
                _method.Call(runtime.Method(owner, "NoneAt", ClrType.AgniInt, ClrType.AgniInt));
                break;
            case CoreHandlePart.Value:
                _method.Call(runtime.Method(owner, ValueName(value.Type) + "At", ClrType.AgniInt, ClrType.AgniInt));
                break;
            case CoreHandlePart.ForUser or CoreHandlePart.WithLimit:
                _method.Call(runtime.Method(owner, value.Part.ToString(), CodeGenerator.ClrTypeOf(value.Arguments[1].Type)));
                break;
            case CoreHandlePart.Fail:
                _method.Call(runtime.Method(owner, "Fail", ClrType.AgniText, ClrType.AgniText));
                break;
            default:
                _method.Call(runtime.Method(owner, value.Part switch
                {
                    CoreHandlePart.Failed => "get_Failed",
                    CoreHandlePart.FailureKind => "get_FailureKind",
                    CoreHandlePart.FailureMessage => "get_FailureMessage",
                    CoreHandlePart.Opened => "get_Handle",
                    CoreHandlePart.Changed => "get_Changed",
                    CoreHandlePart.Count => "get_Count",
                    _ => throw new InvalidOperationException("The code generator does not know the database step " + value.Part + "."),
                }));
                if (value.Part == CoreHandlePart.Opened && _guard is not null)
                {
                    _method.Emit(ILOpCode.Dup);
                    CallGuard("Began", HandleCode.Database);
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
