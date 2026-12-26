using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private RouteAnswer? CheckRouteAnswer(SyntaxNode node, FunctionSymbol function)
    {
        TextSpan at = node.ChildNode(SyntaxKind.ReturnType)?.ChildNode(SyntaxKind.TypeReference)?.Span ?? function.NameSpan;
        AgniType type = function.ReturnType;
        if (type.IsError)
        {
            return null;
        }

        if (type.Kind == TypeKind.Result && type.Element is { } success && type.Failure is { } failure)
        {
            RouteAnswer? ok = success.Kind == TypeKind.Result
                ? Refuse(at, $"{type} holds one Result inside another; a route answers with one Result<T, Problem>.")
                : AnswerOf(success, at, function);
            DataTypeSymbol? problem = CheckRouteFailure(failure, at, function);
            return ok is null || problem is null ? null : new RouteAnswer(RouteAnswerKind.Result, type, ok, problem);
        }

        return AnswerOf(type, at, function);
    }

    private RouteAnswer? AnswerOf(AgniType type, TextSpan at, FunctionSymbol function)
    {
        if (type.IsError)
        {
            return null;
        }

        if (type.Kind == TypeKind.Nothing)
        {
            return RouteAnswer.None;
        }

        if (FileAnswer(type) is { } fileAnswer)
        {
            return fileAnswer;
        }

        bool created = WebSiteNames.IsCreated(type);
        AgniType written = created ? type.Data!.Cases[0].Fields[0].Type : type;
        string what = created ? $"The body of {type}" : $"'{function.Name}' gives back {type}, which";
        string? problem = written.Kind == TypeKind.Option
                ? $"{what} may be absent, and a web answer is never half there. Give back Result<{written.Element}, Problem> and turn the absent value into a failure with '.or_err(Problem.Case)'."
            : written.Kind == TypeKind.Function || written.Element?.Kind == TypeKind.Function ? $"{what} holds a function value, and no visitor can use one."
            : written.Data is { IsKeeper: true } ? $"{what} is a keeper, which stays inside the program. Give back a record with the values to show."
            : WebValueTypes.HoldsSecret(written) ? $"{what} holds a Secret, and a Secret is never shown. Give back a record without it."
            : WebSiteNames.IsCreated(written) || written.Kind == TypeKind.Result ? $"{what} cannot hold {written}; a route gives back one answer."
            : JsonTypeProblem(written) is { } json ? json
            : null;
        return problem is null
            ? new RouteAnswer(created ? RouteAnswerKind.Created : type.Kind == TypeKind.Text ? RouteAnswerKind.Text : RouteAnswerKind.Value, type)
            : Refuse(at, problem);
    }

    private DataTypeSymbol? CheckRouteFailure(AgniType failure, TextSpan at, FunctionSymbol function)
    {
        if (failure.IsError)
        {
            return null;
        }

        if (failure.Kind != TypeKind.Choice || failure.Data is not { IsBuiltIn: false } choice)
        {
            Report(WebSiteCodes.RouteFailureWithoutStatus, at,
                $"'{function.Name}' fails with {failure}, which says nothing about the answer to give. Use a choice whose cases each have 'status 404 \"Not found\"'.");
            return null;
        }

        if (choice.Cases.FirstOrDefault(static made => made.HttpStatus is null) is { } bare)
        {
            Report(WebSiteCodes.RouteFailureWithoutStatus, at,
                $"The case '{bare.Name}' of {failure.Name} has no status, so this failure could not be answered. Give every case a status such as 'status 404 \"Not found\"'.",
                [Related(bare, "the case is here")]);
            return null;
        }

        return choice;
    }

    private RouteAnswer? Refuse(TextSpan at, string problem)
    {
        Report(WebSiteCodes.RouteAnswerWrong, at, problem);
        return null;
    }

    private static AgniType[] RouteTypes(SyntaxNode node, IReadOnlyList<RouteInput> inputs, RouteAnswer answer)
    {
        var used = new List<AgniType> { BuiltInTypes.ResultOf(AgniType.Text, BuiltInTypes.JsonError) };
        var reads = new List<JsonCall>();
        foreach (RouteInput input in inputs.Where(static input => input.Source != Agni.Runtime.WebInputSource.Service || AccountTypes.IsUser(input.ValueType)))
        {
            AgniType read = input.Parameter.Type;
            used.Add(BuiltInTypes.ResultOf(read, BuiltInTypes.JsonError));
            reads.Add(new JsonCall(read, input.Parameter.Declaration ?? node, null, null, Reads: true));
        }

        for (RouteAnswer? part = answer; part is not null; part = part.Ok)
        {
            if (part.Kind is RouteAnswerKind.Value or RouteAnswerKind.Created)
            {
                reads.Add(new JsonCall(part.Written, node, null, null, Reads: false));
            }
        }

        return [.. used, .. JsonTypes.MadeWhileReading(reads, [])];
    }
}
