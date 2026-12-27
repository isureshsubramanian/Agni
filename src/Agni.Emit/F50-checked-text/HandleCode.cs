using System.Reflection.Metadata;
using Agni.Core;

namespace Agni.Emit;

internal static class HandleCode
{
    public static ClrType Handle { get; } = Named("LibraryHandle");

    public static ClrType Opening { get; } = Named("LibraryOpening");

    public static ClrType Answer { get; } = Named("LibraryAnswer");

    public static ClrType Values { get; } = Named("LibraryValues");

    public static ClrType Command { get; } = Named("LibraryCommand");

    public static ClrType Start { get; } = Named("ILibraryStart");

    public static ClrType Lists { get; } = Named("LibraryLists");

    public static ClrType Texts { get; } = ClrType.ArrayOf(ClrType.AgniText);

    public static bool IsLibraryType(ClrType type) =>
        type.Equals(Handle) || type.Equals(Opening) || type.Equals(Answer) || type.Equals(Values);

    private static ClrType Named(string name) => ClrType.Runtime(RuntimeData.Namespace, name);
}

internal sealed partial class CodeGenBody
{
    private const long NoLimit = long.MaxValue;

    private void WriteHandleCall(CoreHandleCall call)
    {
        RuntimeData runtime = _context.Runtime;
        switch (call.Action)
        {
            case CoreHandleAction.Open:
                Agni.Semantics.LibrarySettings? settings = call.Package is null || call.UsesOpeningSettings
                    ? _context.Program.Database ?? throw new InvalidOperationException("The program opens a library, but it carries no settings for it.")
                    : null;
                string opened = call.Package is null or Agni.Semantics.HandleLibrary.DatabasePackage
                    ? AgniCompiler.DatabaseProvider(settings!.Values["kind"])
                    : call.Package;
                if (_context.LinksLibraries)
                {
                    _method.NewObject(LinkedStart(opened));
                }

                _method.LoadText(opened);
                LoadTexts(settings is null ? [] : [.. call.OpeningSettingNames.Select(key => settings.Values[key]), settings.Saved ?? string.Empty]);
                if (_context.LinksLibraries)
                {
                    _method.Call(runtime.Method(HandleCode.Handle, "OpenLinked", HandleCode.Start, ClrType.AgniText, HandleCode.Texts));
                    break;
                }

                _method.Call(runtime.Method(HandleCode.Handle, "OpenLibrary", ClrType.AgniText, HandleCode.Texts));
                break;
            case CoreHandleAction.Begin or CoreHandleAction.Save or CoreHandleAction.Undo:
                WriteExpression(Needed(call.Database, call));
                _method.Call(runtime.Method(HandleCode.Handle, call.Action.ToString()));
                break;
            default:
                WriteExpression(Needed(call.Database, call));
                _method.LoadText(call.Function ?? throw new InvalidOperationException("The library call has no function name."));
                WriteCommand(call);
                WriteExpression(Needed(call.Values, call));
                WriteExpression(call.Most ?? new CoreConstant(CoreType.IntType, NoLimit, call.Span));
                _method.Call(runtime.Method(HandleCode.Handle, "Ask", ClrType.AgniText, HandleCode.Command, HandleCode.Values, ClrType.AgniInt));
                break;
        }
    }

    private MethodTarget LinkedStart(string library)
    {
        if (!Agni.Semantics.HandleLibrary.IsBundled(library) && Agni.Semantics.HandleLibrary.Find(library) is null)
        {
            throw new InvalidOperationException("The library " + library + " is not one that Agni links into a program.");
        }

        Outcome<ClrType> start = _context.Catalog!.FindType(library + ".LibraryStart");
        Outcome<MethodTarget> made = start.Succeeded
            ? _context.Catalog.FindConstructor(start.Value, [])
            : Outcome.Failed<MethodTarget>(string.Join(" ", start.Problems));
        return made.Succeeded && start.Value.Library?.Name == library
            ? made.Value
            : throw new InvalidOperationException("The library " + library + " has no part that runs. " + string.Join(" ", made.Problems));
    }

    private static CoreExpression Needed(CoreExpression? part, CoreHandleCall call) =>
        part ?? throw new InvalidOperationException("The library call " + call.Action + " is missing one of its parts.");

    private void WriteCommand(CoreHandleCall call)
    {
        Agni.Semantics.CheckedCommand command = call.Command ?? new Agni.Semantics.CheckedCommand(string.Empty, string.Empty, 0, new Dictionary<string, IReadOnlyList<string>>());
        _method.LoadText(command.Written);
        _method.LoadText(command.Sent);
        LoadTexts(command.NoteList);
        LoadTexts([.. call.Fields.Select(static field => field.Name + ":" + field.Type)]);
        _method.NewObject(_context.Runtime.Method(
            HandleCode.Command,
            ".ctor",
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

        if (value.Part == CoreHandlePart.Choose)
        {
            WriteOperand(value.Arguments[0], quiet: true);
            _method.LoadText(value.Function ?? throw new InvalidOperationException("The library call has no function name."));
            WriteOperand(value.Arguments[1], quiet: true);
            _method.Call(runtime.Method(HandleCode.Handle, "Choose", ClrType.AgniText, HandleCode.Values));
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
                    _ => throw new InvalidOperationException("The code generator does not know the library step " + value.Part + "."),
                }));
                if (value.Part == CoreHandlePart.Opened && _guard is not null)
                {
                    _method.Emit(ILOpCode.Dup);
                    CallGuard("Began", HandleCode.Handle);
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
        _ => throw new InvalidOperationException("A value for a library cannot have the type " + type.Name + "."),
    };
}
