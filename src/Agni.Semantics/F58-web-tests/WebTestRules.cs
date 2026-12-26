using System.Runtime.CompilerServices;
using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Syntax;

namespace Agni.Semantics;

public static class WebTestRules
{
    private static readonly ConditionalWeakTable<CheckedFile, CheckedWith> Checked = [];

    public static void Check(CheckedProgram program, bool isWebProgram, IReadOnlyList<string> calls)
    {
        ArgumentNullException.ThrowIfNull(program);
        Check([.. program.Files.Where(pair => !program.Contracts.ContainsKey(pair.Key)).Select(static pair => pair.Value)], isWebProgram, calls);
    }

    public static void Check(CheckedFile file, bool isWebProgram, IReadOnlyList<string> calls)
    {
        ArgumentNullException.ThrowIfNull(file);
        Check([file], isWebProgram, calls);
    }

    private static void Check(IReadOnlyList<CheckedFile> files, bool isWebProgram, IReadOnlyList<string> calls)
    {
        ArgumentNullException.ThrowIfNull(calls);
        if (!isWebProgram)
        {
            return;
        }

        IReadOnlySet<string> listed = WebCallRules.ListedSites(calls);
        var program = new Program(
            files.Select(static file => file.Serve).FirstOrDefault(static serve => serve is not null),
            files.Any(static file => file.AccountsLines.Count > 0),
            files.SelectMany(static file => file.Routes).DistinctBy(static route => route.Function).ToDictionary(static route => route.Function),
            listed,
            calls,
            files.SelectMany(static file => file.Routes.SelectMany(static route => route.Access).Concat(AccessLine.OfFiles(file).SelectMany(static line => line.Access)))
                .FirstOrDefault(static term => term.Kind == WebAccessKind.Key && term.Case is not null)?.Case!.Owner,
            files.Any(static file => file.Diagnostics.Any(static diagnostic => diagnostic.Severity == Severity.Error && diagnostic.Code != WebTestCodes.WebTestSettingsWrong.Code)));
        string key = string.Join(",", calls);
        foreach (CheckedFile file in files.Where(static file => file.WebCalls.Tests.Calls.Count > 0))
        {
            var found = new List<Diagnostic>();
            foreach (WebTestUse use in file.WebCalls.Tests.Calls.OrderBy(static pair => pair.Key.Span.Start).Select(static pair => pair.Value))
            {
                CheckUse(file, use, program, found);
            }

            IReadOnlyList<Diagnostic> earlier = Checked.TryGetValue(file, out CheckedWith? before) ? before.Added : [];
            file.Diagnostics = [.. file.Diagnostics.Where(diagnostic => !earlier.Contains(diagnostic)), .. found];
            Checked.AddOrUpdate(file, new CheckedWith(key, found));
        }
    }

    private static void CheckUse(CheckedFile file, WebTestUse use, Program program, List<Diagnostic> found)
    {
        if (WebTestFunctions.IsServer(use.Function))
        {
            CheckSettings(file, use, program, found);
        }
        else if (ReferenceEquals(use.Function, WebTestFunctions.Visitor) && !program.HasAccounts)
        {
            found.Add(Error(WebTestCodes.VisitorNeedsAccounts, file, use.Email!.Span,
                "Nobody can sign in to this program, because it has no 'accounts' line, so a test cannot name a signed-in person either. Use shop.stranger(), or add a line such as 'accounts access Manager sign_up invited'."));
        }
        else if (ReferenceEquals(use.Function, WebTestFunctions.Program))
        {
            CheckProgram(file, use, program, found);
        }
        else if (use.Site is { } site && !program.Listed.Contains(site))
        {
            string line = "calls = \"" + string.Join(", ", program.Calls.Select(static c => c.Trim()).Where(static c => c.Length > 0).Append(site)) + "\"";
            found.Add(Error(WebTestCodes.PretendWrong, file, use.Text!.Span.Start > 0 ? SiteSpan(file, use) : use.Text.Span,
                $"The program never calls {site}: it is not in the calls list under [web] in agni.toml, so there is nothing to pretend. If the program should call it, write the line there as:\n{line}"));
        }
        else if (use.IsAccountRequest && !program.HasAccounts)
        {
            found.Add(Error(WebTestCodes.WebTestAddressWrong, file, use.Target!.Span,
                $"'{use.Address}' is an address of the accounts, and this program has no 'accounts' line. Send the request to a route with 'link'."));
        }
        else if (use.Route is { } function && program.Routes.TryGetValue(function, out CheckedRoute? route))
        {
            CheckBody(file, use, route, found);
        }
    }

    private static void CheckProgram(CheckedFile file, WebTestUse use, Program program, List<Diagnostic> found)
    {
        if (!program.HasAccounts)
        {
            found.Add(Error(ProgramKeyCodes.TestProgramNeedsAccounts, file, use.Keys[0].Span,
                "Nobody can make a key for this program, because it has no 'accounts' line: a key belongs to a person who can sign in. Use shop.stranger(), or add a line such as 'accounts access Manager sign_up invited'."));
            return;
        }

        foreach (UserRoleCheck key in use.Keys.Where(key => !ReferenceEquals(key.Role.Owner, program.Keys)))
        {
            found.Add(Error(ProgramKeyCodes.TestProgramWrong, file, key.Span, program.Keys is { } keys
                ? $"'{key.Role.Name}' is a case of {key.Role.Owner.Name}, but the keys of the program are the cases of {keys.Name}."
                : $"No route line names a key, so no program could be given '{key.Role.Name}'. Write 'key {key.Role.Name}' after 'access' in a route line first."));
        }
    }

    private static TextSpan SiteSpan(CheckedFile file, WebTestUse use)
    {
        SyntaxNode list = file.WebCalls.Tests.Calls.First(pair => ReferenceEquals(pair.Value, use)).Key.ChildNode(SyntaxKind.ArgumentList)!;
        return list.ChildNodes().First(static node => node.Kind == SyntaxKind.Argument).Span;
    }

    private static void CheckSettings(CheckedFile file, WebTestUse use, Program program, List<Diagnostic> found)
    {
        ServeCall? serve = program.Serve;
        SyntaxNode call = file.WebCalls.Tests.Calls.First(pair => ReferenceEquals(pair.Value, use)).Key;
        if (serve is null || serve.Settings == use.SettingsType)
        {
            return;
        }

        if (serve.Settings is { } wanted)
        {
            found.Add(Error(WebTestCodes.WebTestSettingsWrong, file, (use.Settings ?? call).Span, use.SettingsType is { } given
                ? $"'serve' in main takes {wanted.Name}, so 'test_server' takes one too, but this is {given.Name}."
                : $"'serve' in main takes a {wanted.Name}, so the test server needs one too: test_server({wanted.Name}(...)). A field of type Secret gets test_secret(\"...\")."));
            return;
        }

        if (program.HasErrors)
        {
            return;
        }

        found.Add(Error(WebTestCodes.WebTestSettingsWrong, file, use.Settings!.Span,
            "'serve' in main takes no settings, so the routes never see any. Write test_server(), or give the record to 'serve' too."));
    }

    private static void CheckBody(CheckedFile file, WebTestUse use, CheckedRoute route, List<Diagnostic> found)
    {
        RouteInput? input = route.Inputs.FirstOrDefault(static input => input.Source is WebInputSource.Json or WebInputSource.Form or WebInputSource.Upload);
        string name = route.Function.Name;
        TextSpan at = (use.Body ?? use.Link ?? use.Target!).Span;
        if (input is { Source: WebInputSource.Upload })
        {
            found.Add(Error(WebTestCodes.WebTestBodyWrong, file, at,
                $"'{name}' takes an uploaded file, and a test does not send files, because it never touches the files folder. Test the parts around the upload with plain values."));
            return;
        }

        if (input is null)
        {
            if (use.Body is not null)
            {
                found.Add(Error(WebTestCodes.WebTestBodyWrong, file, at,
                    $"'{name}' answers {route.Method.ToLowerInvariant()} and asks for no body, so none can be sent. Leave it out: send(link {name}(...))."));
            }

            return;
        }

        use.SendsForm = input.Source == WebInputSource.Form;
        if (use.Body is null)
        {
            if (!input.IsOptional)
            {
                found.Add(Error(WebTestCodes.WebTestBodyWrong, file, at,
                    $"'{name}' asks for a body of the type {input.Parameter.Type}. Give it: send(link {name}(...), body: ...). To test a request without a body, use send_text with an empty text."));
            }

            return;
        }

        if (use.BodyType is { } given && given != input.Parameter.Type && given != input.ValueType && !Fits(given, input.ValueType))
        {
            found.Add(Error(WebTestCodes.WebTestBodyWrong, file, at,
                $"'{name}' asks for a body of the type {input.Parameter.Type}, but this is {given}. To test a body that does not fit, send it with send_text."));
        }
    }

    private static bool Fits(AgniType given, AgniType wanted) => wanted.Base is not null && given == wanted.Plain;

    private static Diagnostic Error(DiagnosticCodeInfo code, CheckedFile file, TextSpan span, string message) =>
        new(code.Code, Severity.Error, message, new Agni.Diagnostics.SourceLocation(file.Tree.File, span), null, null);

    private sealed record Program(ServeCall? Serve, bool HasAccounts, IReadOnlyDictionary<FunctionSymbol, CheckedRoute> Routes, IReadOnlySet<string> Listed, IReadOnlyList<string> Calls, DataTypeSymbol? Keys, bool HasErrors);

    private sealed record CheckedWith(string Key, IReadOnlyList<Diagnostic> Added);
}
