using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Core;

public static partial class CoreLowering
{
    internal static IReadOnlyList<CoreRoute> Numbered(IEnumerable<CoreRoute> routes) =>
        [.. routes.Select(static (route, number) => route with { Shape = route.Shape with { Number = number } })];

    private static List<CoreRoute> LowerRoutes(CheckedFile file, CoreNames names, LiftedFunctions lifted) =>
        [.. file.Routes.Concat(file.AccountMessage is null ? [] : [file.AccountMessage]).Select(route =>
        {
            var helpers = new RouteHelpers(lifted, names, names.Function(route.Function));
            return new CoreRoute(
                names.Function(route.Function),
                ShapeOf(route, names),
                [.. route.Function.Parameters.Select(parameter => names.TypeOf(parameter.Type))],
                route.Span,
                route.Function.IsPublic)
            {
                Readers = helpers.Readers(route),
                Answer = helpers.Answer(route.Answer),
            };
        })];

    private static WebRoute ShapeOf(CheckedRoute route, CoreNames names) =>
        new(
            0,
            route.Method,
            route.Pieces,
            [.. route.Inputs.Select(input => new WebInput(
                input.Parameter.Name,
                input.Source,
                input.Key,
                KindOf(input),
                names.TypeOf(input.ValueType).Name,
                input.IsOptional,
                input.ValueType.Kind == TypeKind.Choice && input.ValueType.Data is { } data ? [.. data.Cases.Select(static c => c.Name)] : []))],
            [.. route.Access.Select(term => new WebAccess(term.Kind, term.Case is { } made ? names.TypeOf(made.Owner.Type).Name : string.Empty, term.Case?.Name ?? string.Empty))],
            route.NeedsFresh,
            route.NeedsDevice,
            route.Limits,
            names.Function(route.Function),
            default);

    private static WebValueKind KindOf(RouteInput input) => input.Source switch
    {
        WebInputSource.Service => WebValueKind.Service,
        WebInputSource.Json or WebInputSource.Form or WebInputSource.Page => WebValueKind.Record,
        _ => input.ValueType.Plain.Kind switch
        {
            TypeKind.IntType => WebValueKind.WholeNumber,
            TypeKind.FloatType => WebValueKind.FloatNumber,
            TypeKind.Bool => WebValueKind.TrueOrFalse,
            TypeKind.Choice => WebValueKind.Choice,
            _ => WebValueKind.Text,
        },
    };
}
