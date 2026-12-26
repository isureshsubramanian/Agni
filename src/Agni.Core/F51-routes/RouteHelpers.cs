using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Core;

internal sealed partial class RouteHelpers(LiftedFunctions lifted, CoreNames names, string function)
{
    public const string Prefix = "$web$";

    public IReadOnlyList<string?> Readers(CheckedRoute route) =>
        [.. route.Function.Parameters.Select(parameter => route.Inputs.FirstOrDefault(input => ReferenceEquals(input.Parameter, parameter)) is { } input ? Reader(input) : null)];

    public CoreRouteAnswer Answer(RouteAnswer answer)
    {
        CoreType type = names.TypeOf(answer.Type);
        switch (answer.Kind)
        {
            case RouteAnswerKind.Value:
                return new CoreRouteAnswer(answer.Kind, type) { Writer = lifted.Json.To(answer.Type) };
            case RouteAnswerKind.Text:
                return new CoreRouteAnswer(answer.Kind, type);
            case RouteAnswerKind.Created:
                return new CoreRouteAnswer(answer.Kind, type) { Writer = Body(answer, type), At = Field("at", type, 1, CoreType.Text) };
            case RouteAnswerKind.Result when answer.Failure is null:
                return new CoreRouteAnswer(answer.Kind, type)
                {
                    Ok = Answer(answer.Ok!),
                    Status = Add("status", type, CoreType.IntType, value => new CoreConstant(CoreType.IntType, 500L, default), failedOnly: true),
                    Title = Add("title", type, CoreType.Text, value => new CoreConstant(CoreType.Text, string.Empty, default), failedOnly: true),
                    Case = Add("case", type, CoreType.Text, value => new CoreConstant(CoreType.Text, "NotSent", default), failedOnly: true),
                    Detail = Add("detail", type, CoreType.Text, value => new CoreConstant(CoreType.Text, string.Empty, default), failedOnly: true),
                };
            case RouteAnswerKind.Result:
                CoreRouteAnswer ok = Answer(answer.Ok!);
                return new CoreRouteAnswer(answer.Kind, type)
                {
                    Ok = ok,
                    Unwrap = ok.Kind == RouteAnswerKind.Nothing ? null : Unwrap(type, ok.Type),
                    Status = Failure("status", type, answer.Failure!, CoreType.IntType, made => new CoreConstant(CoreType.IntType, (long)made.HttpStatus!.Code, default)),
                    Title = Failure("title", type, answer.Failure!, CoreType.Text, made => new CoreConstant(CoreType.Text, made.HttpStatus!.Text, default)),
                    Case = Failure("case", type, answer.Failure!, CoreType.Text, made => new CoreConstant(CoreType.Text, made.Name, default)),
                    Detail = Detail(type, answer.Failure!),
                };
            case RouteAnswerKind.Redirect or RouteAnswerKind.RedirectOut or RouteAnswerKind.Download:
                return FileAnswer(answer.Kind, answer.Type, type);
            default:
                return new CoreRouteAnswer(RouteAnswerKind.Nothing, CoreType.Nothing);
        }
    }

    private string? Reader(RouteInput input) => input.Source switch
    {
        WebInputSource.Service when BuiltInTypes.IsFrameworkValue(input.Parameter.Type) => lifted.Json.From(input.Parameter.Type),
        WebInputSource.Service when AccountTypes.IsUser(input.ValueType) => lifted.Json.From(input.Parameter.Type),
        WebInputSource.Service => null,
        WebInputSource.Upload => lifted.Json.From(input.Parameter.Type),
        WebInputSource.Json or WebInputSource.Page => lifted.Json.From(input.Parameter.Type),
        _ => lifted.Json.FromWords(input.Parameter.Type),
    };

    private string Body(RouteAnswer answer, CoreType type)
    {
        AgniType written = answer.Written;
        string writer = lifted.Json.To(written);
        CoreType result = CoreBuiltInData.ResultOf(AgniType.Text, BuiltInTypes.JsonError, names);
        return Add("body", type, result, value => new CoreCall(writer, [new CoreGetField(value, WebSiteNames.CreatedName, 0, names.TypeOf(written), default)], result, default));
    }

    private string Field(string what, CoreType type, int field, CoreType result) =>
        Add(what, type, result, value => new CoreGetField(value, WebSiteNames.CreatedName, field, result, default));

    private string Unwrap(CoreType type, CoreType inner) =>
        Add("ok", type, inner, value => new CoreGetField(value, BuiltInTypes.Ok, 0, inner, default));

    private string Failure(string what, CoreType type, DataTypeSymbol failure, CoreType result, Func<CaseSymbol, CoreExpression> answer)
    {
        CoreType problem = names.TypeOf(failure.Type);
        string name = Prefix + what + "$" + function;
        var value = new CoreLocal(0, "answer", type, CoreLocalKind.Parameter, default);
        var error = new CoreLocal(1, "problem", problem, CoreLocalKind.Var, default);
        var body = new List<CoreStatement>
        {
            new CoreIf(new CoreIsCase(new CoreRead(value, default), BuiltInTypes.Ok, default), [Return(Empty(result))], [], default),
            new CoreSet(error, new CoreGetField(new CoreRead(value, default), BuiltInTypes.Err, 0, problem, default), default),
        };
        foreach (CaseSymbol made in failure.Cases)
        {
            body.Add(new CoreIf(new CoreIsCase(new CoreRead(error, default), made.Name, default), [Return(answer(made))], [], default));
        }

        body.Add(Return(Empty(result)));
        lifted.Functions.Add(new CoreFunction(name, CoreFunctionKind.Function, false, [value], result, [value, error], body, default, default));
        return name;
    }

    private string Detail(CoreType type, DataTypeSymbol failure)
    {
        CoreType problem = names.TypeOf(failure.Type);
        bool printable = !WebValueTypes.HoldsSecret(failure.Type)
            && !failure.Cases.SelectMany(static made => made.Fields).Any(static field => field.Type.Kind == TypeKind.Function || field.Type.Element?.Kind == TypeKind.Function);
        return Add("detail", type, CoreType.Text, value => !printable
            ? new CoreConstant(CoreType.Text, string.Empty, default)
            : new CoreCall(CoreDataNames.TextFunction(problem.Name), [new CoreGetField(value, BuiltInTypes.Err, 0, problem, default)], CoreType.Text, default));
    }

    private string Add(string what, CoreType type, CoreType result, Func<CoreExpression, CoreExpression> answer, bool failedOnly = false)
    {
        string name = Prefix + what + "$" + function;
        var value = new CoreLocal(0, "answer", type, CoreLocalKind.Parameter, default);
        CoreStatement only = Return(answer(new CoreRead(value, default)));
        if (failedOnly)
        {
            only = new CoreIf(new CoreIsCase(new CoreRead(value, default), BuiltInTypes.Ok, default), [Return(Empty(result))], [only], default);
        }
        else if (what == "detail")
        {
            only = new CoreIf(new CoreIsCase(new CoreRead(value, default), BuiltInTypes.Ok, default), [Return(new CoreConstant(CoreType.Text, string.Empty, default))], [only], default);
        }

        lifted.Functions.Add(new CoreFunction(name, CoreFunctionKind.Function, false, [value], result, [value], [only], default, default));
        return name;
    }

    private static CoreConstant Empty(CoreType type) =>
        type == CoreType.IntType ? new CoreConstant(type, 0L, default) : new CoreConstant(type, string.Empty, default);

    private static CoreJump Return(CoreExpression value) => new(CoreJumpKind.Return, null, value, default);
}
