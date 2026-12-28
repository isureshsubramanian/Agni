using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private void WriteOperand(CoreExpression expression, bool quiet)
    {
        if (quiet && expression is CoreRead read)
        {
            Load(read.Local);
            return;
        }

        WriteHandedOn(expression);
    }

    private void WriteHandedOn(CoreExpression expression)
    {
        WriteExpression(expression);
        if (_promiseRead && expression is not CoreRef)
        {
            Share(expression.Type);
        }
    }

    private void MarkShared(CoreType type)
    {
        if (!_promiseRead)
        {
            Share(type);
        }
    }

    private void Share(CoreType type)
    {
        if (type.IsCollection)
        {
            _method.Call(_context.Runtime.Method(CodeGenerator.ClrTypeOf(type), "Share"));
        }
        else if (type.Kind == CoreTypeKind.TypeParameter)
        {
            ClrType parameter = CodeGenerator.ClrTypeOf(type);
            BoxIfValue(type);
            _method.Call(_context.Runtime.Method(ClrType.Runtime("Agni.Runtime", "CollectionSharing"), "Share", ClrType.AnyObject));
            _method.UnboxAny(parameter);
        }
    }

    private void WriteCall(CoreCall call)
    {
        if (WriteRuntimeTextCall(call))
        {
            return;
        }

        MethodWriter target = _context.Methods[call.Function];
        CoreFunction? callee = _context.Program.Functions.FirstOrDefault(f => string.Equals(f.Name, call.Function, StringComparison.Ordinal));
        bool hasReference = call.Arguments.Any(static a => a is CoreRef);
        for (int i = 0; i < call.Arguments.Count; i++)
        {
            CoreLocal? parameter = callee is not null && i < callee.Parameters.Count ? callee.Parameters[i] : null;
            bool quiet = callee is { IsPromise: true } || parameter is not null && parameter.Kind switch
            {
                CoreLocalKind.OwnedParameter => !IsStillUsed(call.Arguments, i),
                CoreLocalKind.Parameter => !hasReference && !parameter.Type.HoldsTypeParameter,
                _ => false,
            };
            WriteOperand(call.Arguments[i], quiet);
        }

        if (call.TypeArguments.Count > 0)
        {
            _method.Call(target, [.. call.TypeArguments.Select(CodeGenerator.ClrTypeOf)]);
        }
        else
        {
            _method.Call(target);
        }
    }

    private static bool IsStillUsed(IReadOnlyList<CoreExpression> arguments, int owned) =>
        arguments[owned] is CoreRead given
        && (given.Local.Kind == CoreLocalKind.Parameter
            || arguments.Where((argument, i) => i != owned && argument is CoreRead other && ReferenceEquals(other.Local, given.Local)).Any());

    private static bool ChangesInPlace(CoreSet set) =>
        set.Value is CorePrimitive { Operation: CoreOperation.ListPush or CoreOperation.MapSet or CoreOperation.ListSet } change
        && change.Arguments[0] is CoreRead read
        && ReferenceEquals(read.Local, set.Local);

    private void WriteSetValue(CoreSet set)
    {
        if (set.NoShare && set.Value is CoreRead read)
        {
            Load(read.Local);
            return;
        }

        if (WriteKeeperGetInto(set))
        {
            return;
        }

        if (ChangesInPlace(set))
        {
            WriteCollection((CorePrimitive)set.Value, quietFirst: true);
            return;
        }

        WriteExpression(set.Value);
    }

    private bool WriteCollection(CorePrimitive primitive, bool quietFirst)
    {
        if (primitive.Operation == CoreOperation.ListSet)
        {
            WriteOperand(primitive.Arguments[0], quietFirst);
            WriteExpression(primitive.Arguments[1]);
            WriteExpression(primitive.Arguments[2]);
            LoadLocation(primitive.Span);
            ClrType list = CodeGenerator.ClrTypeOf(primitive.Arguments[0].Type);
            _method.Call(_context.Runtime.Method(list, "Set", ClrType.AgniInt, CodeGenerator.ClrTypeOf(primitive.Arguments[0].Type.Arguments[0]), _context.Library.SourceLocation));
            return true;
        }

        if (WriteItemCounts(primitive) || WriteSetOrFunction(primitive) || WriteTextFunction(primitive))
        {
            return true;
        }

        if (primitive.Operation is not (CoreOperation.ListMake or CoreOperation.ListLength or CoreOperation.ListGet or CoreOperation.ListSlice
            or CoreOperation.ListPush or CoreOperation.MapMake or CoreOperation.MapLength or CoreOperation.MapGet or CoreOperation.MapSet
            or CoreOperation.MapContains))
        {
            return false;
        }

        RuntimeData runtime = _context.Runtime;
        CoreType collection = primitive.Operation is CoreOperation.ListMake or CoreOperation.MapMake ? primitive.Type : primitive.Arguments[0].Type;
        ClrType owner = CodeGenerator.ClrTypeOf(collection);
        ClrType item = CodeGenerator.ClrTypeOf(collection.Arguments[^1]);
        ClrType key = CodeGenerator.ClrTypeOf(collection.Arguments[0]);
        switch (primitive.Operation)
        {
            case CoreOperation.ListMake:
            case CoreOperation.MapMake:
                bool isMap = primitive.Operation == CoreOperation.MapMake;
                _method.LoadInt(isMap ? primitive.Arguments.Count / 2 : primitive.Arguments.Count);
                _method.NewObject(runtime.Method(owner, ".ctor", ClrType.AgniInt));
                MethodTarget add = isMap
                    ? runtime.Method(owner, "AddAt", key, item, _context.Library.SourceLocation)
                    : runtime.Method(owner, "AddAt", item, _context.Library.SourceLocation);
                int step = isMap ? 2 : 1;
                for (int i = 0; i < primitive.Arguments.Count; i += step)
                {
                    for (int j = 0; j < step; j++)
                    {
                        WriteExpression(primitive.Arguments[i + j]);
                    }

                    CallAtSequencePoint(add, primitive.Span);
                }

                return true;
            case CoreOperation.ListLength:
            case CoreOperation.MapLength:
                WriteOperand(primitive.Arguments[0], quiet: true);
                _method.Call(runtime.Method(owner, "get_Length"));
                return true;
            case CoreOperation.ListGet:
                WriteOperand(primitive.Arguments[0], quiet: true);
                WriteExpression(primitive.Arguments[1]);
                LoadLocation(primitive.Span);
                _method.Call(runtime.Method(owner, "Get", ClrType.AgniInt, _context.Library.SourceLocation));
                MarkShared(primitive.Type);
                return true;
            case CoreOperation.ListSlice:
                WriteOperand(primitive.Arguments[0], quiet: true);
                WriteExpression(primitive.Arguments[1]);
                WriteExpression(primitive.Arguments[2]);
                LoadLocation(primitive.Span);
                _method.Call(runtime.Method(owner, "Slice", ClrType.AgniInt, ClrType.AgniInt, _context.Library.SourceLocation));
                return true;
            case CoreOperation.ListPush:
                WriteOperand(primitive.Arguments[0], quietFirst);
                WriteExpression(primitive.Arguments[1]);
                CallAtSequencePoint(runtime.Method(owner, "PushAt", item, _context.Library.SourceLocation), primitive.Span);
                return true;
            case CoreOperation.MapGet:
                WriteOperand(primitive.Arguments[0], quiet: true);
                WriteExpression(primitive.Arguments[1]);
                _method.Call(runtime.Method(owner, "Get", key));
                return true;
            case CoreOperation.MapContains:
                WriteOperand(primitive.Arguments[0], quiet: true);
                WriteExpression(primitive.Arguments[1]);
                _method.Call(runtime.Method(owner, "ContainsKey", key));
                return true;
            default:
                WriteOperand(primitive.Arguments[0], quietFirst);
                WriteExpression(primitive.Arguments[1]);
                WriteExpression(primitive.Arguments[2]);
                CallAtSequencePoint(runtime.Method(owner, "SetAt", key, item, _context.Library.SourceLocation), primitive.Span);
                return true;
        }
    }

    private void LoadLocation(Agni.Diagnostics.TextSpan span) => LoadLocation(Locate(span));

    private void LoadLocation(Agni.Runtime.SourceLocation location)
    {
        _method.LoadText(location.File);
        _method.LoadInt32(location.Line);
        _method.LoadInt32(location.Column);
        _method.NewObject(_context.Library.NewSourceLocation);
    }

    private bool IsQuietReturn(CoreExpression value) =>
        value is CoreRead read && read.Local.Index >= _function.Parameters.Count;
}
