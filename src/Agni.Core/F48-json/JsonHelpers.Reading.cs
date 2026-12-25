using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Core;

internal sealed partial class JsonHelpers
{
    private const string DoubledItem = "is in the list twice";

    private static string Described(IEnumerable<(string Name, bool Optional)> names, bool hasKind = false)
    {
        IEnumerable<string> parts = names.Select(static n => (n.Optional ? JsonFields.Optional : JsonFields.Needed) + n.Name);
        return string.Join(JsonFields.Separator, hasKind ? parts.Prepend(JsonFields.Kind.ToString()) : parts);
    }

    private sealed partial class Builder
    {
        private CoreExpression Read(AgniType type, bool asText, CoreLocal input, List<CoreStatement> into)
        {
            switch (type.Kind)
            {
                case TypeKind.Range:
                {
                    CoreLocal before = Count(input, into);
                    CoreExpression held = Read(type.Base!, asText, input, into);
                    into.Add(If(IsGood(input, before), Rules(type.Range!, Kept(type.Base!, held), input)));
                    return held;
                }

                case TypeKind.CheckedText or TypeKind.Secret:
                    return ReadWebValue(type, asText, input, into);

                case TypeKind.Option:
                {
                    CoreType option = owner.OptionOf(type.Element!);
                    CoreLocal found = Add("found", option);
                    into.Add(Set(found, None(option)));
                    var present = new List<CoreStatement>();
                    CoreLocal before = Count(input, present);
                    CoreExpression held = Read(type.Element!, asText, input, present);
                    present.Add(If(IsGood(input, before), [Set(found, Some(option, Kept(type.Element!, held)))]));
                    into.Add(If(Not(Do(CoreOperation.JsonIsNull, CoreType.Bool, Get(input))), present));
                    return Get(found);
                }

                case TypeKind.IntType:
                    return Hold(Words ? CoreOperation.JsonReadIntWord : asText ? CoreOperation.JsonReadIntText : CoreOperation.JsonReadInt, CoreType.IntType, input, into);
                case TypeKind.FloatType:
                    return Hold(Words ? CoreOperation.JsonReadFloatWord : CoreOperation.JsonReadFloat, CoreType.FloatType, input, into);
                case TypeKind.Bool:
                    return Hold(Words ? CoreOperation.JsonReadBoolWord : CoreOperation.JsonReadBool, CoreType.Bool, input, into);
                case TypeKind.Byte:
                    return Hold(CoreOperation.JsonReadByte, CoreType.Byte, input, into);
                case TypeKind.Text:
                    return Hold(CoreOperation.JsonReadText, CoreType.Text, input, into);
                default:
                {
                    CoreType option = owner.OptionOf(type);
                    CoreLocal made = Add("made", option);
                    into.Add(Set(made, new CoreCall(Words ? owner.WordReader(type) : owner.Reader(type), [Get(input)], option, default)));
                    return Get(made);
                }
            }
        }

        private CoreRead Hold(CoreOperation operation, CoreType type, CoreLocal input, List<CoreStatement> into)
        {
            CoreLocal local = Add("read", type);
            into.Add(Set(local, Do(operation, type, Get(input))));
            return Get(local);
        }

        private List<CoreStatement> Rules(RangeTypeSymbol range, CoreExpression value, CoreLocal input)
        {
            List<CoreStatement> steps = [];
            foreach (RangeTypeSymbol rule in range.Chain.Reverse())
            {
                steps = [If(new CoreCall(Names.Rule(rule), [value], CoreType.Bool, default), steps, [Report(input, JsonRuleMessage.For(rule))])];
            }

            return steps;
        }

        public CoreFunction Reader(AgniType type)
        {
            CoreLocal input = Add("input", CoreType.JsonInput, CoreLocalKind.Parameter);
            var body = new List<CoreStatement>();
            switch (type.Kind)
            {
                case TypeKind.List:
                    ReadList(type, input, body);
                    break;
                case TypeKind.Set:
                    ReadSet(type, input, body);
                    break;
                case TypeKind.Map:
                    ReadMap(type, input, body);
                    break;
                case TypeKind.Record:
                    ReadFields(type, type.Data!.Cases[0], input, body);
                    break;
                default:
                    ReadChoice(type, input, body);
                    break;
            }

            return Finish([input], owner.OptionOf(type), body);
        }

        public CoreFunction CaseReader(AgniType type, CaseSymbol made)
        {
            CoreLocal input = Add("input", CoreType.JsonInput, CoreLocalKind.Parameter);
            var body = new List<CoreStatement>();
            ReadFields(type, made, input, body);
            return Finish([input], owner.OptionOf(type), body);
        }

        private static void Begin(CoreExpression begins, CoreType option, List<CoreStatement> body) => body.Add(If(Not(begins), [Return(None(option))]));

        private static void End(CoreLocal input, CoreLocal before, CoreType option, CoreExpression value, List<CoreStatement> body)
        {
            body.Add(If(IsGood(input, before), [Return(Some(option, value))]));
            body.Add(Return(None(option)));
        }

        private void ReadList(AgniType type, CoreLocal input, List<CoreStatement> body)
        {
            CoreType option = owner.OptionOf(type);
            CoreType listType = Names.TypeOf(type);
            CoreLocal list = Add("list", listType);
            CoreLocal before = Count(input, body);
            body.Add(Set(list, Do(CoreOperation.ListMake, listType)));
            Begin(Do(CoreOperation.JsonBeginList, CoreType.Bool, Get(input)), option, body);
            var each = new List<CoreStatement>();
            CoreExpression held = Read(type.Element!, asText: false, input, each);
            each.Add(If(IsGood(input, before), [Set(list, Do(CoreOperation.ListPush, listType, Get(list), Kept(type.Element!, held)))]));
            body.Add(While(Do(CoreOperation.JsonNextItem, CoreType.Bool, Get(input)), each));
            End(input, before, option, Get(list), body);
        }

        private void ReadSet(AgniType type, CoreLocal input, List<CoreStatement> body)
        {
            CoreType option = owner.OptionOf(type);
            CoreType setType = Names.TypeOf(type);
            CoreType listType = CoreType.ListOf(setType.Arguments[0]);
            CoreLocal set = Add("set", setType);
            CoreLocal before = Count(input, body);
            body.Add(Set(set, Do(CoreOperation.SetMake, setType, Do(CoreOperation.ListMake, listType))));
            Begin(Do(CoreOperation.JsonBeginList, CoreType.Bool, Get(input)), option, body);
            var each = new List<CoreStatement>();
            CoreLocal start = Count(input, each);
            CoreExpression held = Read(type.Element!, asText: false, input, each);
            each.Add(If(
                IsGood(input, start),
                [
                    If(
                        Do(CoreOperation.SetContains, CoreType.Bool, Get(set), held),
                        [Report(input, DoubledItem)],
                        [Set(set, Do(CoreOperation.SetAdd, setType, Get(set), held))]),
                ]));
            body.Add(While(Do(CoreOperation.JsonNextItem, CoreType.Bool, Get(input)), each));
            End(input, before, option, Get(set), body);
        }

        private void ReadMap(AgniType type, CoreLocal input, List<CoreStatement> body)
        {
            CoreType option = owner.OptionOf(type);
            CoreType mapType = Names.TypeOf(type);
            CoreLocal map = Add("map", mapType);
            CoreLocal key = Add("key", CoreType.Text);
            CoreLocal before = Count(input, body);
            body.Add(Set(map, Do(CoreOperation.MapMake, mapType)));
            Begin(Do(CoreOperation.JsonBeginMap, CoreType.Bool, Get(input)), option, body);
            var each = new List<CoreStatement> { Set(key, Do(CoreOperation.JsonEntryKey, CoreType.Text, Get(input))) };
            foreach (RangeTypeSymbol rule in type.Key!.Range?.Chain ?? [])
            {
                each.Add(If(new CoreCall(Names.Rule(rule), [Get(key)], CoreType.Bool, default), [], [Report(input, "has a name that " + JsonRuleMessage.For(rule))]));
            }

            CoreExpression held = Read(type.Element!, asText: false, input, each);
            each.Add(If(IsGood(input, before), [Set(map, Do(CoreOperation.MapSet, mapType, Get(map), Get(key), Kept(type.Element!, held)))]));
            body.Add(While(Do(CoreOperation.JsonNextEntry, CoreType.Bool, Get(input)), each));
            End(input, before, option, Get(map), body);
        }

        private void ReadFields(AgniType type, CaseSymbol made, CoreLocal input, List<CoreStatement> body)
        {
            CoreType option = owner.OptionOf(type);
            CoreLocal before = Count(input, body);
            string described = Described(made.Fields.Select(static f => (f.JsonName, f.Type.Kind == TypeKind.Option)), made.Owner.IsChoice);
            Begin(Do(CoreOperation.JsonBeginRecord, CoreType.Bool, Get(input), Text(described)), option, body);
            CoreLocal field = Add("field", CoreType.IntType);
            CoreExpression nextField = Do(CoreOperation.JsonNextField, CoreType.IntType, Get(input));
            var values = new List<CoreExpression>();
            var each = new List<CoreStatement>();
            foreach (FieldSymbol one in made.Fields)
            {
                var read = new List<CoreStatement>();
                CoreExpression held = Read(one.Type, one.IsJsonText, input, read);
                CoreLocal kept = Add("kept", held.Type);
                read.Add(Set(kept, held));
                body.Add(Set(kept, held.Type.Kind == CoreTypeKind.Choice ? Nothing(held.Type, body) : Empty(held.Type)));
                values.Add(Kept(one.Type, Get(kept)));
                each.Add(If(Do(CoreOperation.Equal, CoreType.Bool, Get(field), Whole(one.Index)), read));
            }

            body.Add(Set(field, nextField));
            body.Add(While(Do(CoreOperation.GreaterEqual, CoreType.Bool, Get(field), Whole(0)), each, [Set(field, nextField)]));
            End(input, before, option, new CoreConstruct(Names.TypeOf(type), made.Name, values, default), body);
        }

        private CoreRead Nothing(CoreType option, List<CoreStatement> body)
        {
            if (!_nothings.TryGetValue(option, out CoreLocal? nothing))
            {
                nothing = Add("nothing", option);
                _nothings.Add(option, nothing);
                body.Add(Set(nothing, None(option)));
            }

            return Get(nothing);
        }

        private static CoreExpression Empty(CoreType type) => type.Kind switch
        {
            CoreTypeKind.IntType => Whole(0),
            CoreTypeKind.FloatType => new CoreConstant(type, 0.0, default),
            CoreTypeKind.Bool => new CoreConstant(type, false, default),
            CoreTypeKind.Byte => new CoreConstant(type, (byte)0, default),
            CoreTypeKind.Text => Text(string.Empty),
            _ => None(type),
        };

        private void ReadChoice(AgniType type, CoreLocal input, List<CoreStatement> body)
        {
            CoreType option = owner.OptionOf(type);
            DataTypeSymbol data = type.Data!;
            bool plain = JsonTypes.IsPlainChoice(data);
            CoreLocal found = Add("found", CoreType.IntType);
            string described = Described(data.Cases.Select(static c => (c.JsonName, false)));
            body.Add(Set(found, Do(plain ? CoreOperation.JsonReadName : CoreOperation.JsonFindKind, CoreType.IntType, Get(input), Text(described))));
            foreach (CaseSymbol made in data.Cases)
            {
                CoreExpression value = plain
                    ? Some(option, new CoreConstruct(Names.TypeOf(type), made.Name, [], default))
                    : new CoreCall(owner.CaseReader(type, made), [Get(input)], option, default);
                body.Add(If(Do(CoreOperation.Equal, CoreType.Bool, Get(found), Whole(made.Index)), [Return(value)]));
            }

            body.Add(Return(None(option)));
        }
    }
}
