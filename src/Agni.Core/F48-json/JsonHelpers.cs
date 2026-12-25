using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Core;

internal sealed partial class JsonHelpers
{
    private const string ErrorHelper = CoreJson.Prefix + "error";

    private const string CannotWrite = "CannotWrite";

    private readonly HashSet<string> _made = new(StringComparer.Ordinal);
    private readonly List<CoreFunction> _into;
    private readonly CoreNames _names;

    public JsonHelpers(List<CoreFunction> into, CoreNames names)
    {
        _into = into;
        _names = names;
    }

    private string Helper(string name, Func<Builder, CoreFunction> build)
    {
        if (_made.Add(name))
        {
            _into.Add(build(new Builder(this, name)));
        }

        return name;
    }

    private string KeyOf(AgniType type) => type.Kind switch
    {
        TypeKind.Range => _names.Range(type)!,
        TypeKind.Option => "Option<" + KeyOf(type.Element!) + ">",
        TypeKind.List => "List<" + KeyOf(type.Element!) + ">",
        TypeKind.Set => "Set<" + KeyOf(type.Element!) + ">",
        TypeKind.Map => "Map<" + KeyOf(type.Key!) + ", " + KeyOf(type.Element!) + ">",
        TypeKind.Record or TypeKind.Choice when type.Data is { Arguments.Count: > 0 } data => _names.Data(data.Definition) + "<" + string.Join(", ", data.Arguments.Select(KeyOf)) + ">",
        _ => _names.TypeOf(type).Name,
    };

    private CoreType OptionOf(AgniType type) => CoreBuiltInData.OptionOf(type, _names);

    private static bool IsMadeByHelper(AgniType type) =>
        type.Kind is TypeKind.Record or TypeKind.Choice or TypeKind.List or TypeKind.Set or TypeKind.Map;

    public string From(AgniType type) => Helper(CoreJson.Prefix + "from$" + KeyOf(type), b => b.From(type));

    public string To(AgniType type) => Helper(CoreJson.Prefix + "to$" + KeyOf(type), b => b.To(type));

    private string Reader(AgniType type) => Helper(CoreJson.Prefix + "read$" + KeyOf(type), b => b.Reader(type));

    private string Writer(AgniType type) => Helper(CoreJson.Prefix + "write$" + KeyOf(type), b => b.Writer(type));

    private string CaseReader(AgniType type, CaseSymbol made) =>
        Helper(CoreJson.Prefix + "read$" + KeyOf(type) + "$" + made.Name, b => b.CaseReader(type, made));

    private sealed partial class Builder(JsonHelpers owner, string name)
    {
        private readonly List<CoreLocal> _locals = [];
        private readonly Dictionary<CoreType, CoreLocal> _nothings = [];
        private int _loops;

        private CoreNames Names => owner._names;

        private CoreLocal Add(string hint, CoreType type, CoreLocalKind kind = CoreLocalKind.Var)
        {
            var made = new CoreLocal(_locals.Count, hint, type, kind, default);
            _locals.Add(made);
            return made;
        }

        private CoreFunction Finish(IReadOnlyList<CoreLocal> parameters, CoreType result, List<CoreStatement> body) =>
            new(name, CoreFunctionKind.Function, false, parameters, result, _locals, body, default, default);

        private static CoreRead Get(CoreLocal local) => new(local, default(TextSpan));

        private static CoreSet Set(CoreLocal local, CoreExpression value) => new(local, value, default);

        private static CoreJump Return(CoreExpression? value) => new(CoreJumpKind.Return, null, value, default);

        private static CoreConstant Text(string value) => new(CoreType.Text, value, default);

        private static CoreConstant Whole(long value) => new(CoreType.IntType, value, default);

        private static CorePrimitive Do(CoreOperation operation, CoreType type, params CoreExpression[] arguments) => new(operation, arguments, type, default);

        private static CoreIf If(CoreExpression condition, List<CoreStatement> then, List<CoreStatement>? otherwise = null) => new(condition, then, otherwise ?? [], default);

        private static CorePrimitive Not(CoreExpression value) => Do(CoreOperation.Not, CoreType.Bool, value);

        private static CoreGetField Inside(CoreExpression option, CoreType type) => new CoreGetField(option, BuiltInTypes.Some, 0, type, default);

        private static CoreConstruct None(CoreType option) => new(option, BuiltInTypes.None, [], default);

        private static CoreConstruct Some(CoreType option, CoreExpression value) => new(option, BuiltInTypes.Some, [value], default);

        private CoreLoop While(CoreExpression condition, List<CoreStatement> body, List<CoreStatement>? next = null) =>
            new(_loops++, [], condition, body, next ?? [], default);

        private CoreLocal Count(CoreLocal input, List<CoreStatement> into)
        {
            CoreLocal before = Add("before", CoreType.IntType);
            into.Add(Set(before, Do(CoreOperation.JsonFailures, CoreType.IntType, Get(input))));
            return before;
        }

        private static CorePrimitive IsGood(CoreLocal input, CoreLocal before) =>
            Do(CoreOperation.Equal, CoreType.Bool, Do(CoreOperation.JsonFailures, CoreType.IntType, Get(input)), Get(before));

        private static CoreDo Report(CoreLocal input, string message) => new(Do(CoreOperation.JsonReport, CoreType.Nothing, Get(input), Text(message)), default);

        private CoreExpression Kept(AgniType type, CoreExpression held) =>
            IsMadeByHelper(type.Plain) ? Inside(held, Names.TypeOf(type)) : held;

        public CoreFunction From(AgniType type)
        {
            CoreLocal text = Add("text", CoreType.Text, CoreLocalKind.Parameter);
            CoreLocal most = Add("most", CoreType.IntType, CoreLocalKind.Parameter);
            CoreLocal ignore = Add("ignore", CoreType.Bool, CoreLocalKind.Parameter);
            CoreLocal input = Add("input", CoreType.JsonInput);
            CoreType result = CoreBuiltInData.ResultOf(type, BuiltInTypes.JsonError, Names);
            var body = new List<CoreStatement> { Set(input, Do(CoreOperation.JsonOpen, CoreType.JsonInput, Get(text), Get(most), Get(ignore))) };
            CoreExpression held = Read(type, asText: false, input, body);
            string error = owner.Helper(ErrorHelper, static b => b.Error());
            body.Add(If(
                Do(CoreOperation.JsonFinish, CoreType.Bool, Get(input)),
                [Return(new CoreConstruct(result, BuiltInTypes.Ok, [Kept(type, held)], default))]));
            body.Add(Return(new CoreConstruct(result, BuiltInTypes.Err, [new CoreCall(error, [Get(input)], CoreBuiltInData.JsonErrorType, default)], default)));
            return Finish([text, most, ignore], result, body);
        }

        public CoreFunction Error()
        {
            CoreLocal input = Add("input", CoreType.JsonInput, CoreLocalKind.Parameter);
            CoreType listType = CoreType.ListOf(CoreBuiltInData.JsonProblemType);
            CoreLocal problems = Add("problems", listType);
            CoreLocal index = Add("index", CoreType.IntType);
            CoreExpression problem = Problem(
                Do(CoreOperation.JsonErrorPlace, CoreType.Text, Get(input), Get(index)),
                Do(CoreOperation.JsonErrorMessage, CoreType.Text, Get(input), Get(index)));
            return Finish([input], CoreBuiltInData.JsonErrorType,
            [
                Set(problems, Do(CoreOperation.ListMake, listType)),
                Set(index, Whole(0)),
                While(
                    Do(CoreOperation.Less, CoreType.Bool, Get(index), Do(CoreOperation.JsonErrorCount, CoreType.IntType, Get(input))),
                    [Set(problems, Do(CoreOperation.ListPush, listType, Get(problems), problem))],
                    [Next(index)]),
                Return(Failure(Do(CoreOperation.JsonErrorKind, CoreType.Text, Get(input)), Get(problems))),
            ]);
        }

        private static CoreSet Next(CoreLocal index) =>
            Set(index, new CorePrimitive(CoreOperation.AddInt, [Get(index), Whole(1)], CoreType.IntType, default) { IsLoopIncrement = true });

        private static CoreConstruct Problem(CoreExpression place, CoreExpression message) =>
            new(CoreBuiltInData.JsonProblemType, JsonTypes.ProblemName, [place, message], default);

        private static CoreConstruct Failure(CoreExpression kind, CoreExpression problems) =>
            new(CoreBuiltInData.JsonErrorType, JsonTypes.ErrorName, [kind, problems], default);

        public CoreFunction To(AgniType type)
        {
            CoreLocal value = Add("value", Names.TypeOf(type), CoreLocalKind.Parameter);
            CoreLocal output = Add("output", CoreType.JsonOutput);
            CoreType result = CoreBuiltInData.ResultOf(AgniType.Text, BuiltInTypes.JsonError, Names);
            var body = new List<CoreStatement> { Set(output, Do(CoreOperation.JsonStart, CoreType.JsonOutput)) };
            Write(type, asText: false, Get(value), output, body);
            body.Add(If(
                Do(CoreOperation.JsonWritten, CoreType.Bool, Get(output)),
                [Return(new CoreConstruct(result, BuiltInTypes.Ok, [Do(CoreOperation.JsonWrittenText, CoreType.Text, Get(output))], default))]));
            CoreExpression problem = Problem(
                Do(CoreOperation.JsonWritePlace, CoreType.Text, Get(output)),
                Do(CoreOperation.JsonWriteMessage, CoreType.Text, Get(output)));
            CoreExpression problems = Do(CoreOperation.ListMake, CoreType.ListOf(CoreBuiltInData.JsonProblemType), problem);
            body.Add(Return(new CoreConstruct(result, BuiltInTypes.Err, [Failure(Text(CannotWrite), problems)], default)));
            return Finish([value], result, body);
        }
    }
}
