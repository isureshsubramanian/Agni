using Agni.Core;
using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;
using CheckedProgram = Agni.Semantics.CheckedProgram;
using Agni.Syntax;

namespace Agni.Cli;

internal sealed record RouteInputFacts(string Name, WebInputSource Source, string Key, AgniType Type, bool Required)
{
    public string Place => Source switch
    {
        WebInputSource.Path => "path",
        WebInputSource.Query => "query",
        WebInputSource.Header => "header " + Key,
        WebInputSource.Json => "body",
        WebInputSource.Form => "form body",
        WebInputSource.Upload => "picture body",
        WebInputSource.Page => "query after and rows, both optional",
        _ => "handed over",
    };

    public string Text => Name + ": " + Type.Name + (Required || Source == WebInputSource.Page ? string.Empty : "?") + " (" + Place + ")";
}

internal sealed record RouteFailureFacts(int Status, string Text, string Case);

internal sealed record StaticFacts(
    CheckedStaticLine Written,
    CheckedFile File,
    IReadOnlyList<string> Access,
    IReadOnlyList<StaticFileEntry> Files,
    bool WaitsForApproval)
{
    public const string Method = "STATIC";

    public string Address => Written.Address;

    public int Line => File.Tree.File.GetLine(Written.Span.Start);
}

internal sealed record WebFacts(IReadOnlyList<RouteFacts> Routes, IReadOnlyList<StaticFacts> Statics)
{
    public bool NeedsFiles => Routes.Any(static route => route.Inputs.Any(static input => input.Source == WebInputSource.Service && input.Key == FileFunctions.FilesKey));
}

internal sealed record RouteFacts(
    CheckedRoute Route,
    CheckedFile File,
    string Function,
    string Address,
    string Template,
    string Intent,
    IReadOnlyList<string> Access,
    IReadOnlyList<string> Needs,
    IReadOnlyList<RouteInputFacts> Inputs,
    IReadOnlyList<RouteFailureFacts> Failures,
    IReadOnlyList<RouteTable> Tables,
    IReadOnlyList<string> Labels,
    IReadOnlyList<string> Requires,
    IReadOnlyList<string> Pictures,
    bool WaitsForApproval)
{
    public const int BadInput = 400;

    public const string AnyKind = "*";

    public string Method => Route.Method;

    public WebLimits Limits => Route.Limits;

    public bool IsPublic => Route.Access.Any(static term => term.Kind == WebAccessKind.Public);

    public bool HasPage => Inputs.Any(static input => input.Source == WebInputSource.Page);

    public RouteInputFacts? Body => Inputs.FirstOrDefault(static input => input.Source is WebInputSource.Json or WebInputSource.Form);

    public bool HasUpload => Pictures.Count > 0;

    public int Line => File.Tree.File.GetLine(Route.Span.Start);

    private RouteAnswerKind OkKind => Route.Answer.Ok?.Kind ?? Route.Answer.Kind;

    public int OkStatus => Route.Answer.Kind switch
    {
        _ when OkKind is RouteAnswerKind.Redirect or RouteAnswerKind.RedirectOut => 303,
        RouteAnswerKind.Nothing => 204,
        RouteAnswerKind.Created => 201,
        RouteAnswerKind.Result when Route.Answer.Ok is { Kind: RouteAnswerKind.Nothing } => 204,
        RouteAnswerKind.Result when Route.Answer.Ok is { Kind: RouteAnswerKind.Created } => 201,
        _ => 200,
    };

    public AgniType? OkType => Route.Answer.Kind switch
    {
        RouteAnswerKind.Nothing => null,
        RouteAnswerKind.Result => Route.Answer.Ok is { Kind: not RouteAnswerKind.Nothing } ok ? ok.Written : null,
        _ => Route.Answer.Written,
    };

    public bool SendsFile => OkKind == RouteAnswerKind.Download;

    public string OkContent => OkKind == RouteAnswerKind.Text ? "text/plain" : "application/json";

    public IReadOnlyList<(int Status, string Text, string[] Kinds)> FrameworkFailures
    {
        get
        {
            var found = new List<(int, string, string[])>();
            if (Inputs.Any(static input => input.Source != WebInputSource.Service))
            {
                found.Add((BadInput, "The input is not right", ["wrong-input"]));
            }

            if (!IsPublic)
            {
                found.Add((401, "Please sign in", ["no-login"]));
            }

            List<string> refused = [];
            if (Route.Access.Any(static term => term.Kind is WebAccessKind.Role or WebAccessKind.Key) || Needs.Count > 0)
            {
                refused.Add("not-allowed");
            }

            if (Route.NeedsFresh)
            {
                refused.Add("needs-fresh-proof");
            }

            if (Route.NeedsDevice)
            {
                refused.Add("needs-device");
            }

            if (Method != "GET")
            {
                refused.Add("cross-site");
            }

            if (refused.Count > 0)
            {
                found.Add((403, "You may not do this", [.. refused]));
            }

            if (Body is not null || HasUpload)
            {
                found.Add((413, "The request is too large", ["too-large"]));
                found.Add((415, "The body must be " + (HasUpload ? "a picture" : Body!.Source == WebInputSource.Form ? "a form" : "JSON"), ["wrong-type", "packed"]));
            }

            found.Add((429, "Too many requests", ["too-many"]));
            found.Add((500, "Something went wrong", ["unexpected", "stopped"]));
            found.Add((503, "The request took too long", ["too-slow", "busy"]));
            return found;
        }
    }

    public IReadOnlyList<int> Statuses =>
        [.. new[] { OkStatus }.Concat(Failures.Select(static failure => failure.Status)).Concat(FrameworkFailures.Select(static failure => failure.Status)).Distinct().Order()];
}

internal static class RouteFactsReader
{
    private const char Slash = '/';

    public static async Task<WebFacts> ReadAsync(CheckedProgram program, CoreProgram core, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(core);
        CheckedFile[] files = [.. ProgramCommands.InFileOrder(program)];
        IReadOnlyDictionary<CheckedRoute, IReadOnlyList<RouteTable>> tables = RouteTables.Of(files);
        IReadOnlyList<Diagnostic> waiting = await PublicRouteCheck.UnapprovedAsync(program, stop).ConfigureAwait(false);
        FunctionReach reach = FunctionReach.Of(core);
        bool Waits(CheckedFile file, TextSpan span) => waiting.Any(d => d.Location.File.Path == file.Tree.File.Path
            && (d.Location.Start.Line == file.Tree.File.GetLine(span.Start) || d.Code != PublicRouteCodes.PublicRouteNotApproved.Code && d.Code != RouteRuleCodes.SharedLineNotApproved.Code));
        var found = new List<RouteFacts>();
        var statics = new List<StaticFacts>();
        foreach (CheckedFile file in files)
        {
            FileRouteParts parts = file.WebCalls.Files;
            statics.AddRange(parts.StaticLines.Select(line => new StaticFacts(line, file, AccessOf(line.Access), parts.FilesOf(line), Waits(file, line.Span))));
            foreach (CheckedRoute route in file.Routes)
            {
                stop.ThrowIfCancellationRequested();
                string function = core.Routes.FirstOrDefault(made => ShapeOf(made.Shape) == route.Shape)?.Function ?? route.Function.Name;
                found.Add(new RouteFacts(
                    route,
                    file,
                    function,
                    AddressOf(route),
                    TemplateOf(route),
                    IntentOf(file, route),
                    AccessOf(route.Access),
                    [.. new[] { route.NeedsFresh ? "fresh" : null, route.NeedsDevice ? "device" : null }.OfType<string>()],
                    [.. route.Inputs.Select(static input => new RouteInputFacts(input.Parameter.Name, input.Source, input.Key, input.ValueType, !input.IsOptional && input.Source != WebInputSource.Page))],
                    FailuresOf(route),
                    tables.GetValueOrDefault(route) ?? [],
                    FunctionLabelNames.Names(reach.LabelsOf(function)),
                    RequiresOf(file, route),
                    PicturesOf(file, route),
                    Waits(file, route.Span)));
            }
        }

        return new WebFacts(
            [.. found.OrderBy(static facts => facts.Template, StringComparer.Ordinal).ThenBy(static facts => facts.Method, StringComparer.Ordinal)],
            [.. statics.OrderBy(static facts => facts.Address, StringComparer.Ordinal)]);
    }

    public static string ShapeOf(WebRoute route) => route.Method + " " + ShapeOf(route.Pieces);

    public static string ShapeOf(IReadOnlyList<WebPiece> pieces) =>
        pieces.Count == 0 ? "/" : string.Concat(pieces.Select(static piece => piece.IsValue ? "/{}" : "/" + piece.Text));

    private static string TemplateOf(CheckedRoute route) =>
        route.Pieces.Count == 0 ? "/" : string.Concat(route.Pieces.Select(static piece => piece.IsValue ? "/{" + piece.Text + "}" : "/" + piece.Text));

    private static string AddressOf(CheckedRoute route) =>
        TemplateOf(route) + (route.Query.Count == 0 ? string.Empty : "?" + string.Join('&', route.Query.Select(static query => query.Key + "={" + query.Parameter + "}")));

    private static IReadOnlyList<string> AccessOf(IReadOnlyList<RouteAccessTerm> access) =>
        [.. access.Select(static term => term.Kind switch
        {
            WebAccessKind.Public => "public",
            WebAccessKind.SignedIn => "signed_in",
            WebAccessKind.Key => "key " + term.Case?.Name,
            _ => term.Case?.Name ?? "role",
        })];

    private static IReadOnlyList<RouteFailureFacts> FailuresOf(CheckedRoute route) =>
        route.Answer is { Kind: RouteAnswerKind.Result, Failure: { } failure }
            ? [.. failure.Cases.Where(static made => made.HttpStatus is not null)
                .Select(static made => new RouteFailureFacts(made.HttpStatus!.Code, made.HttpStatus.Text, made.Name))]
            : [];

    private static string IntentOf(CheckedFile file, CheckedRoute route)
    {
        int line = file.Tree.File.GetLine(route.Span.Start);
        string above = line > 1 ? file.Tree.File.GetLineText(line - 1).Trim() : string.Empty;
        return above.Length >= 2 && above[0] == Slash && above[1] == Slash ? above[2..].Trim() : string.Empty;
    }

    private static IReadOnlyList<string> PicturesOf(CheckedFile file, CheckedRoute route)
    {
        if (route.Inputs.FirstOrDefault(static input => input.Source == WebInputSource.Upload) is not { } upload)
        {
            return [];
        }

        string text = file.Tree.File.Text;
        string name = upload.Parameter.Name;
        TextSpan whole = route.Declaration.Span;
        FileCallUse[] kept = [.. file.WebCalls.Files.Calls.Values.Where(use => ReferenceEquals(use.Function, FileFunctions.Keep)
            && use.Value.Span.Start >= whole.Start && use.Value.Span.End <= whole.End)];
        int others = Tokens(route.Declaration).Count(token => text.AsSpan(token.Span.Start, token.Span.Length).SequenceEqual(name)
            && !text.AsSpan(token.Span.End).StartsWith("." + BuiltInTypes.ShownNameField, StringComparison.Ordinal)
            && !kept.Any(use => use.Value.Span.Start == token.Span.Start));
        return kept.Length == 0 || others > 1
            ? ["image/" + RouteFacts.AnyKind]
            : [.. kept.SelectMany(static use => use.Kinds).Select(static kind => "image/" + kind.ToLowerInvariant()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    private static IEnumerable<SyntaxToken> Tokens(SyntaxNode node) =>
        node.Children.SelectMany(static child => child is SyntaxNode inner ? Tokens(inner) : child is SyntaxToken token ? [token] : []);

    private static IReadOnlyList<string> RequiresOf(CheckedFile file, CheckedRoute route) =>
        [.. route.Declaration.ChildNodes()
            .Where(static node => node.Kind == SyntaxKind.Promise && node.Children.Count > 0 && node.Children[0] is SyntaxToken { Kind: TokenKind.RequiresKeyword })
            .Select(node => string.Join(' ', file.Tree.File.Text.Substring(node.Span.Start, node.Span.Length).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))];
}
