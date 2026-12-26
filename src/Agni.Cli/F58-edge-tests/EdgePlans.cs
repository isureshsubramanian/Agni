using System.Globalization;
using System.Text;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Web;

namespace Agni.Cli;

internal sealed class EdgePlans(EdgeProgram program, string settings)
{
    public const int MostPerRoute = 60;

    public const int MostInAll = 1000;

    private const string WrongInput = "wrong-input";

    private const string UnusedMethod = "PATCH";

    private const string NotStatus = "!= ";

    private const int LongestAddress = 6000;

    private readonly EdgeValues _values = new(program.Files);

    private readonly List<EdgeProbe> _probes = [];

    private readonly List<EdgeSkip> _skips = [];

    private readonly IReadOnlyList<EdgeSite> _sites = program.Sites();

    public EdgePlanned Make()
    {
        var routes = new List<string>();
        foreach (RouteFacts route in program.Facts.Routes)
        {
            string name = route.Method + " " + route.Address;
            routes.Add(name);
            (List<EdgeProbe> made, List<EdgeSkip> skipped) = Of(route, name);
            Keep(name, made);
            _skips.AddRange(skipped);
        }

        string[] functions = [.. routes];
        Statics(routes);
        Unknown(routes);
        return new EdgePlanned(_probes, _skips, routes) { Functions = functions };
    }

    private void Keep(string route, List<EdgeProbe> made)
    {
        int room = Math.Min(MostPerRoute, MostInAll - _probes.Count);
        foreach (EdgeProbe probe in made.Take(room))
        {
            _probes.Add(probe with { Case = probe.Case with { Number = _probes.Count + 1 } });
        }

        _skips.AddRange(made.Skip(room).Select(probe => new EdgeSkip(route, probe.Name, room == MostPerRoute
            ? string.Create(CultureInfo.InvariantCulture, $"more than {MostPerRoute} requests for one route")
            : string.Create(CultureInfo.InvariantCulture, $"more than {MostInAll} requests for one program"))));
    }

    private (List<EdgeProbe> Made, List<EdgeSkip> Skipped) Of(RouteFacts route, string name)
    {
        var made = new List<EdgeProbe>();
        var skipped = new List<EdgeSkip>();
        EdgeCall valid;
        try
        {
            valid = new EdgeCall(route, _values);
        }
        catch (EdgeUnknownException problem)
        {
            skipped.Add(new EdgeSkip(name, "every request", problem.Message));
            return (made, skipped);
        }

        bool database = route.Inputs.Any(static input => input.Type.Kind == TypeKind.Database);
        string[] own = [.. route.Failures.Where(static failure => failure.Status == 500).Select(static failure => OpenApiSchemas.KindOf(failure.Case))];
        string stops = route.SendsFile || route.Inputs.Any(static input => input.Source == WebInputSource.Service && input.Key == FileFunctions.FilesKey)
            ? "the route works with kept files, and the files folder of a test is empty"
            : string.Empty;
        EdgeProbe Probe(string what, EdgeAsker asker, EdgeRequest request, EdgeWanted wanted, EdgeCall? shown = null) =>
            new(name, what, new EdgeCase(0, asker, request, wanted, database) { OwnFailures = own, StopsInTests = stops })
            {
                Paste = shown is null ? string.Empty : Paste(route, what, asker, shown, wanted),
            };

        string? outside = route.Labels.Contains(FunctionLabelNames.Name(FunctionLabels.OtherDotNet), StringComparer.Ordinal)
            ? "the route runs other .NET code, and a made request could do harm outside the program, such as in files or on another site; test it by hand"
            : null;
        var access = new EdgeAccess(route.Route.Access, program.SavedAccess.GetValueOrDefault(EdgeAccess.KeyOf(route.Method, route.Template)), program.EveryRole, route.Route.NeedsFresh);
        foreach ((string what, EdgeAsker asker, EdgeWanted wanted, string note) in access.Refused(program.Accounts is not null))
        {
            if (outside is not null && note.Length > 0)
            {
                skipped.Add(new EdgeSkip(name, what, outside));
                continue;
            }

            made.Add(Probe(what, asker, valid.Request(), wanted, valid) with { Note = note, IsAccess = true });
        }

        if (!program.Facts.Routes.Any(other => other.Method == UnusedMethod && SameShape(other.Route.Pieces, route.Route.Pieces)))
        {
            made.Add(Probe("the method is " + UnusedMethod, EdgeAsker.Stranger, valid.Request() with { Method = UnusedMethod, Body = string.Empty, ContentType = null }, new EdgeWanted(405, string.Empty, string.Empty)));
        }

        string? closed = route.HasUpload ? "a test does not send pictures"
            : route.Route.NeedsDevice ? "the route asks for a security device, and a test has none"
            : outside is not null ? outside
            : access.Right() is null ? "only a program with a key may ask, and a test has no keys"
            : null;
        if (closed is not null || access.Right() is not { } right)
        {
            skipped.Add(new EdgeSkip(name, "requests that reach the route", closed ?? string.Empty));
            return (made, skipped);
        }

        if (access.Saved is { } saved && !right.SignedIn && !saved.Contains(EdgeAccess.Public, StringComparer.Ordinal))
        {
            right = new EdgeAsker(program.Accounts is not null, [.. program.EveryRole.Where(saved.Contains).Take(1)], true);
        }

        var rows = new EdgeRowPlans(program, _values);
        (IReadOnlyList<(string Name, EdgeCase Case)> asked, IReadOnlyList<EdgeSkip> notAsked) = rows.Of(route, name, access, valid);
        made.AddRange(asked.Select(one => new EdgeProbe(name, one.Name, one.Case with { OwnFailures = own, StopsInTests = stops })));
        skipped.AddRange(notAsked);

        var refused = new List<EdgeProbe>();
        var unsure = new List<EdgeProbe>();
        var fitting = new List<EdgeProbe> { Probe("everything fits", right, valid.Request(), EdgeWanted.Sound, valid) };
        void Add(EdgeVariant variant, EdgeCall call, bool canPaste)
        {
            EdgeRequest request = call.Request();
            if (Encoding.UTF8.GetByteCount(request.Body) > route.Limits.BodyBytes || request.Address.Length > LongestAddress)
            {
                skipped.Add(new EdgeSkip(name, variant.Name, "the request would be larger than the limit of the route"));
                return;
            }

            EdgeWanted wanted = variant.Fits switch
            {
                false when variant.IsUnclearAddress => new EdgeWanted(400, string.Empty, string.Empty),
                false => new EdgeWanted(400, WrongInput, variant.Place),
                true => EdgeWanted.Sound with { NotRefusedAt = variant.Place },
                null => EdgeWanted.Sound,
            };
            (variant.Fits switch { false => refused, true => fitting, null => unsure }).Add(Probe(variant.Name, right, request, wanted, canPaste ? call : null));
        }

        foreach (RouteInputFacts input in route.Inputs.Where(static input => input.Source is WebInputSource.Query or WebInputSource.Header))
        {
            Add(new EdgeVariant(input.Key + " is missing", null, !input.Required, input.Key), valid.Without(input.Name), canPaste: false);
        }

        var variants = new EdgeVariants(_values);
        foreach (RouteInputFacts input in route.Inputs.Where(EdgeCall.IsGiven))
        {
            bool body = EdgeCall.IsBody(input);
            foreach (EdgeVariant variant in variants.Of(input.Type, body ? string.Empty : input.Key, body ? "body" : input.Key, EdgeCall.IsWords(input)))
            {
                if (input.Source == WebInputSource.Form && variant.Place == "body" || input.Source == WebInputSource.Header && !IsHeader(EdgeSource.Word(variant.Value))
                    || input.Source == WebInputSource.Path && EdgeSource.Word(variant.Value) is "" or "." or "..")
                {
                    continue;
                }

                Add(variant with { IsUnclearAddress = input.Source == WebInputSource.Path && EdgeSource.Word(variant.Value).Any(static letter => letter is '/' or '\\' or '%' || char.IsControl(letter)) },
                    valid.With(input.Name, variant.Value), canPaste: body || variant.Fits != false);
            }
        }

        Bodies(route, valid, right, (what, request, wanted) => refused.Add(Probe(what, right, request, wanted)));
        if (route.HasPage)
        {
            Pages(route, valid, (what, call, fits, place) => Add(new EdgeVariant(what, null, fits, place), call, canPaste: false));
        }

        made.AddRange(fitting);
        made.AddRange(unsure);
        made.AddRange(refused);
        return (made, skipped);
    }

    private static void Bodies(RouteFacts route, EdgeCall valid, EdgeAsker right, Action<string, EdgeRequest, EdgeWanted> add)
    {
        ArgumentNullException.ThrowIfNull(right);
        if (route.Body is not { } body)
        {
            return;
        }

        add("the body is larger than the limit", valid.Request() with { DeclaredLength = route.Limits.BodyBytes + 1 }, new EdgeWanted(413, "too-large", string.Empty));
        add("the body has another type", valid.With(null, "text/plain").Request(), new EdgeWanted(415, "wrong-type", string.Empty));
        if (body.Source == WebInputSource.Json)
        {
            add("the body is not JSON", valid.With("{", null).Request(), new EdgeWanted(400, WrongInput, string.Empty));
            add("there is no body", valid.With(string.Empty, null).Request(), new EdgeWanted(400, WrongInput, string.Empty));
        }
    }

    private static void Pages(RouteFacts route, EdgeCall valid, Action<string, EdgeCall, bool, string> add)
    {
        long most = route.Limits.Rows;
        foreach ((string key, long number, bool fits) in new[] { ("rows", most + 1, false), ("rows", 0, false), ("after", -1L, false), ("rows", most, true), ("rows", 1, true), ("after", 9_007_199_254_740_991, true) })
        {
            string text = number.ToString(CultureInfo.InvariantCulture);
            add(key + " is " + text, valid.With(null, null, key + "=" + text), fits, key);
        }
    }

    private void Statics(List<string> routes)
    {
        foreach (StaticFacts line in program.Facts.Statics.Where(line => !line.Written.IsPublic || program.SavedAccess.GetValueOrDefault(EdgeAccess.KeyOf(StaticFacts.Method, line.Address)) is { } saved && !saved.Access.Contains(EdgeAccess.Public, StringComparer.Ordinal)))
        {
            string name = StaticFacts.Method + " " + line.Address;
            routes.Add(name);
            if (line.Files.Count == 0)
            {
                _skips.Add(new EdgeSkip(name, "every request", "the folder holds no file"));
                continue;
            }

            var access = new EdgeAccess(line.Written.Access, program.SavedAccess.GetValueOrDefault(EdgeAccess.KeyOf(StaticFacts.Method, line.Address)), program.EveryRole, false);
            var request = new EdgeRequest("GET", line.Files[0].Address, new Dictionary<string, string>(), null, string.Empty);
            Keep(name, [.. access.Refused(program.Accounts is not null).Select(refused => new EdgeProbe(name, refused.Name, new EdgeCase(0, refused.Asker, request, refused.Wanted, false)) { Note = refused.Note, IsAccess = true })]);
        }
    }

    private void Unknown(List<string> routes)
    {
        const string Name = "an address of no route";
        const string Address = "/agni-edge-nothing/of/this/program";
        routes.Add(Name);
        if (program.Facts.Routes.Any(static route => route.Route.Pieces.Count == 4 && route.Route.Pieces[0].IsValue) || program.Facts.Statics.Any(static line => line.Address == "/"))
        {
            _skips.Add(new EdgeSkip(Name, "the address is unknown", "a route or a static line of the program may answer every address"));
            return;
        }

        Keep(Name, [new EdgeProbe(Name, "the address is unknown", new EdgeCase(0, EdgeAsker.Stranger, new EdgeRequest("GET", Address, new Dictionary<string, string>(), null, string.Empty), new EdgeWanted(404, string.Empty, string.Empty), false))]);
    }

    private static bool SameShape(IReadOnlyList<WebPiece> one, IReadOnlyList<WebPiece> other) =>
        one.Count == other.Count && one.Zip(other).All(static pair => pair.First.IsValue || pair.Second.IsValue || pair.First.Text == pair.Second.Text);

    private static bool IsHeader(string value) => value.Length is > 0 and < 2000 && value == value.Trim() && value.All(static letter => letter is >= ' ' and <= '~');

    public static string Repeating(EdgeProbe probe, EdgeResult result) =>
        probe.Case.Wanted is { Status: 0, NotRefusedAt.Length: > 0 } && result.Status == 400 ? probe.Paste.Replace(NotStatus + "500", NotStatus + "400", StringComparison.Ordinal)
            : result.Status == 500 || result.Status != probe.Case.Wanted.Status && probe.Case.Wanted.Status != 0 || probe.Case.Wanted.Place.Length > 0 ? probe.Paste
            : string.Empty;

    private string Paste(RouteFacts route, string what, EdgeAsker asker, EdgeCall call, EdgeWanted wanted)
    {
        var source = new EdgeSource(program.Files, program.Entry);
        if (route.Inputs.Any(input => input.Source == WebInputSource.Header && !call.LeftOut.Contains(input.Name) && call.Values[input.Name] is not null))
        {
            return string.Empty;
        }

        try
        {
            string arguments = string.Join(", ", route.Inputs.Where(static input => input.Source is WebInputSource.Path or WebInputSource.Query)
                .Where(input => !call.LeftOut.Contains(input.Name) && (input.Required || call.Values[input.Name] is not null))
                .Select(input => input.Name + ": " + source.Of(input.Type, call.Values[input.Name])));
            string link = $"link {source.Named(route.Route.Function)}({arguments})";
            var text = new StringBuilder();
            text.Append("test ").Append(DataText.Quote($"edge: {route.Method} {route.Template}, {what}")).Append(" {\n");
            text.Append("    let site = await test_server(").Append(settings).Append(")\n");
            foreach (EdgeSite site in _sites)
            {
                text.Append("    site.pretend(").Append(DataText.Quote(site.Site)).Append(", ").Append(DataText.Quote(site.Text)).Append(")\n");
            }

            string roles = asker.Roles.Count == 0 ? string.Empty : $", roles: [{string.Join(", ", asker.Roles)}]";
            text.Append("    let asker = ").Append(asker.SignedIn ? $"site.visitor(\"edge@example.com\"{roles}{(asker.Fresh ? ", fresh: true" : string.Empty)})" : "site.stranger()").Append('\n');
            text.Append("    let answer = await asker.").Append(route.Body is null ? $"send({link})" : $"send_text({link}, {DataText.Quote(call.BodyText())})").Append('\n');
            text.Append("    assert answer.status ").Append(wanted.Status == 0 ? NotStatus + "500" : "== " + wanted.Status.ToString(CultureInfo.InvariantCulture)).Append('\n');
            if (wanted.Place.Length > 0)
            {
                text.Append("    assert answer.problem().unwrap().problems[0].place == ").Append(DataText.Quote(wanted.Place)).Append('\n');
            }

            return text.Append("}\n").ToString();
        }
        catch (EdgeUnknownException)
        {
            return string.Empty;
        }
    }
}
