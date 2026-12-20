using Agni.Diagnostics;

namespace Agni.Core;

public static partial class CoreLowering
{
    private sealed class ItemHashHelpers(
        IReadOnlyDictionary<string, CoreDataType> types,
        SortedDictionary<string, CoreFunction> helpers)
    {
        private readonly HashSet<string> building = new(StringComparer.Ordinal);

        public string Make(CoreType type)
        {
            string name = CoreNamedProperties.Prefix + "item_hash$" + type.Name;
            if (helpers.ContainsKey(name) || !building.Add(name))
            {
                return name;
            }

            TextSpan at = default;
            var value = new CoreLocal(0, "value", type, CoreLocalKind.Parameter, at);
            List<CoreLocal> locals = [value];
            List<CoreStatement> body = type.Kind switch
            {
                CoreTypeKind.Record or CoreTypeKind.Choice => DataHash(type, new CoreRead(value, at), at),
                CoreTypeKind.List or CoreTypeKind.Map or CoreTypeKind.Set => CollectionHash(type, value, locals, at),
                _ => [Return(new CorePrimitive(CoreOperation.HashItem, [new CoreRead(value, at)], CoreType.IntType, at), at)],
            };
            helpers.Add(name, new CoreFunction(name, CoreFunctionKind.Function, false, [value], CoreType.IntType, locals, body, at, at));
            return name;
        }

        private CoreCall Hash(CoreExpression value, TextSpan at) =>
            new CoreCall(Make(value.Type), [value], CoreType.IntType, at);

        private List<CoreStatement> DataHash(CoreType type, CoreExpression value, TextSpan at)
        {
            CoreDataType data = types[type.Name];
            var body = new List<CoreStatement>();
            for (int i = 0; i < data.Cases.Count; i++)
            {
                CoreCase candidate = data.Cases[i];
                CoreExpression hash = Int(i, at);
                for (int field = 0; field < candidate.Fields.Count; field++)
                {
                    var read = new CoreGetField(value, candidate.Name, field, candidate.Fields[field].Type, at);
                    hash = Combine(hash, Hash(read, at), CoreOperation.CombineItemHashes, at);
                }

                CoreJump answer = Return(hash, at);
                body.Add(i == data.Cases.Count - 1
                    ? answer
                    : new CoreIf(new CoreIsCase(value, candidate.Name, at), [answer], [], at));
            }

            if (body.Count == 0)
            {
                body.Add(Return(Int(0, at), at));
            }

            return body;
        }

        private List<CoreStatement> CollectionHash(CoreType type, CoreLocal value, List<CoreLocal> locals, TextSpan at)
        {
            var index = new CoreLocal(1, "index", CoreType.IntType, CoreLocalKind.Var, at);
            var count = new CoreLocal(2, "count", CoreType.IntType, CoreLocalKind.Var, at);
            var hash = new CoreLocal(3, "hash", CoreType.IntType, CoreLocalKind.Var, at);
            CoreType key = type.Arguments[0];
            var read = new CoreRead(value, at);
            var items = new CoreLocal(4, "items", CoreType.ListOf(key), CoreLocalKind.Let, at);
            locals.AddRange([index, count, hash, items]);

            CoreExpression contents = type.Kind switch
            {
                CoreTypeKind.Map => new CorePrimitive(CoreOperation.MapKeys, [read], items.Type, at),
                CoreTypeKind.Set => new CorePrimitive(CoreOperation.SetItems, [read], items.Type, at),
                _ => read,
            };
            CoreExpression item = Item(items, key, new CoreRead(index, at), at);
            CoreExpression entry = Hash(item, at);
            if (type.Kind == CoreTypeKind.Map)
            {
                var found = new CorePrimitive(CoreOperation.MapValue, [read, item], type.Arguments[1], at);
                entry = Combine(entry, Hash(found, at), CoreOperation.CombineItemHashes, at);
            }

            CoreOperation fold = type.Kind == CoreTypeKind.List ? CoreOperation.CombineItemHashes : CoreOperation.BitXor;
            return
            [
                new CoreSet(items, contents, at),
                new CoreSet(index, Int(0, at), at),
                new CoreSet(count, new CorePrimitive(CoreOperation.ListLength, [new CoreRead(items, at)], CoreType.IntType, at), at),
                new CoreSet(hash, new CoreRead(count, at), at),
                Walk(index, count, [new CoreSet(hash, Combine(new CoreRead(hash, at), entry, fold, at), at)], at),
                Return(new CoreRead(hash, at), at),
            ];
        }

        private static CorePrimitive Combine(CoreExpression first, CoreExpression second, CoreOperation operation, TextSpan at) =>
            new(operation, [first, second], CoreType.IntType, at);
    }
}
