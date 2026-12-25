using Agni.Semantics;

namespace Agni.Core;

internal sealed partial class JsonHelpers
{
    private sealed partial class Builder
    {
        private void Write(AgniType type, bool asText, CoreExpression value, CoreLocal output, List<CoreStatement> into)
        {
            switch (type.Kind)
            {
                case TypeKind.Range:
                    Write(type.Base!, asText, value, output, into);
                    break;
                case TypeKind.Option:
                {
                    CoreLocal held = Add("held", owner.OptionOf(type.Element!));
                    into.Add(Set(held, value));
                    var present = new List<CoreStatement>();
                    Write(type.Element!, asText, Inside(Get(held), Names.TypeOf(type.Element!)), output, present);
                    into.Add(If(
                        new CoreIsCase(Get(held), BuiltInTypes.Some, default),
                        present,
                        [new CoreDo(Do(CoreOperation.JsonWriteNull, CoreType.Nothing, Get(output)), default)]));
                    break;
                }

                case TypeKind.IntType:
                    Put(asText ? CoreOperation.JsonWriteIntText : CoreOperation.JsonWriteInt, value, output, into);
                    break;
                case TypeKind.FloatType:
                    Put(CoreOperation.JsonWriteFloat, value, output, into);
                    break;
                case TypeKind.Bool:
                    Put(CoreOperation.JsonWriteBool, value, output, into);
                    break;
                case TypeKind.Byte:
                    Put(CoreOperation.JsonWriteByte, value, output, into);
                    break;
                case TypeKind.Text or TypeKind.CheckedText or TypeKind.Secret:
                    Put(CoreOperation.JsonWriteText, value, output, into);
                    break;
                default:
                    into.Add(new CoreDo(new CoreCall(owner.Writer(type), [value, Get(output)], CoreType.Nothing, default), default));
                    break;
            }
        }

        private static void Put(CoreOperation operation, CoreExpression value, CoreLocal output, List<CoreStatement> into) =>
            into.Add(new CoreDo(Do(operation, CoreType.Nothing, Get(output), value), default));

        public CoreFunction Writer(AgniType type)
        {
            CoreLocal value = Add("value", Names.TypeOf(type), CoreLocalKind.Parameter);
            CoreLocal output = Add("output", CoreType.JsonOutput, CoreLocalKind.Parameter);
            var body = new List<CoreStatement>();
            switch (type.Kind)
            {
                case TypeKind.List or TypeKind.Set or TypeKind.Map:
                    WriteItems(type, value, output, body);
                    break;
                case TypeKind.Record:
                    WriteFields(type.Data!.Cases[0], string.Empty, value, output, body);
                    break;
                default:
                    bool plain = JsonTypes.IsPlainChoice(type.Data!);
                    foreach (CaseSymbol made in type.Data!.Cases)
                    {
                        var steps = new List<CoreStatement>();
                        if (plain)
                        {
                            Put(CoreOperation.JsonWriteText, Text(made.JsonName), output, steps);
                        }
                        else
                        {
                            WriteFields(made, made.JsonName, value, output, steps);
                        }

                        body.Add(If(new CoreIsCase(Get(value), made.Name, default), steps));
                    }

                    break;
            }

            return Finish([value, output], CoreType.Nothing, body);
        }

        private void WriteFields(CaseSymbol made, string kind, CoreLocal value, CoreLocal output, List<CoreStatement> body)
        {
            var inside = new List<CoreStatement>();
            foreach (FieldSymbol field in made.Fields)
            {
                Put(CoreOperation.JsonField, Text(field.JsonName), output, inside);
                Write(field.Type, field.IsJsonText, new CoreGetField(Get(value), made.Name, field.Index, Names.TypeOf(field.Type), default), output, inside);
            }

            inside.Add(Close(output));
            body.Add(If(Do(CoreOperation.JsonOpenObject, CoreType.Bool, Get(output), Text(kind)), inside));
        }

        private static CoreDo Close(CoreLocal output) => new(Do(CoreOperation.JsonClose, CoreType.Nothing, Get(output)), default);

        private void WriteItems(AgniType type, CoreLocal value, CoreLocal output, List<CoreStatement> body)
        {
            bool isMap = type.Kind == TypeKind.Map;
            AgniType walked = isMap ? type.Key! : type.Element!;
            CoreType listType = CoreType.ListOf(Names.TypeOf(walked));
            CoreLocal items = Add("items", listType);
            CoreLocal index = Add("index", CoreType.IntType);
            CoreLocal item = Add("item", Names.TypeOf(walked));
            CoreExpression source = type.Kind switch
            {
                TypeKind.Map => Do(CoreOperation.MapKeys, listType, Get(value)),
                TypeKind.Set => Do(CoreOperation.SetItems, listType, Get(value)),
                _ => Get(value),
            };
            CoreExpression goesOn = isMap
                ? Do(CoreOperation.JsonEntry, CoreType.Bool, Get(output), Get(item))
                : Do(CoreOperation.JsonItem, CoreType.Bool, Get(output));
            var each = new List<CoreStatement>
            {
                Set(item, Do(CoreOperation.ListGet, listType.Arguments[0], Get(items), Get(index))),
                If(Not(goesOn), [Return(null)]),
            };
            CoreExpression content = isMap
                ? Inside(Do(CoreOperation.MapGet, owner.OptionOf(type.Element!), Get(value), Get(item)), Names.TypeOf(type.Element!))
                : Get(item);
            Write(type.Element!, asText: false, content, output, each);
            body.Add(If(
                Do(isMap ? CoreOperation.JsonOpenObject : CoreOperation.JsonOpenList, CoreType.Bool, isMap ? [Get(output), Text(string.Empty)] : [Get(output)]),
                [
                    Set(items, source),
                    Set(index, Whole(0)),
                    While(
                        Do(CoreOperation.Less, CoreType.Bool, Get(index), Do(CoreOperation.ListLength, CoreType.IntType, Get(items))),
                        each,
                        [Next(index)]),
                    Close(output),
                ]));
        }
    }
}
