using System.Runtime.CompilerServices;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public static class WebCallRules
{
    private static readonly ConditionalWeakTable<CheckedFile, CheckedWith> Checked = [];

    public static void Check(CheckedProgram program, bool isWebProgram, IReadOnlyList<string> calls, bool isLibrary = false)
    {
        ArgumentNullException.ThrowIfNull(program);
        Check([.. program.Files.Where(pair => !program.Contracts.ContainsKey(pair.Key)).Select(static pair => pair.Value)], isWebProgram, calls, isLibrary);
    }

    public static void Check(CheckedFile file, bool isWebProgram, IReadOnlyList<string> calls, bool isLibrary = false)
    {
        ArgumentNullException.ThrowIfNull(file);
        Check([file], isWebProgram, calls, isLibrary);
    }

    public static IReadOnlySet<string> ListedSites(IEnumerable<string> calls)
    {
        ArgumentNullException.ThrowIfNull(calls);
        return new HashSet<string>(calls.Select(WebSite.FromList).OfType<string>(), StringComparer.Ordinal);
    }

    private static void Check(IReadOnlyList<CheckedFile> files, bool isWebProgram, IReadOnlyList<string> calls, bool isLibrary)
    {
        ArgumentNullException.ThrowIfNull(calls);
        string key = (isWebProgram ? "web:" : isLibrary ? "library:" : "plain:") + string.Join(",", calls);
        CheckedFile[] all = [.. RouteRules.InOrder(files)];
        if (all.All(file => Checked.TryGetValue(file, out CheckedWith? earlier) && string.Equals(earlier.Key, key, StringComparison.Ordinal)))
        {
            return;
        }

        var found = new Dictionary<CheckedFile, List<Diagnostic>>(ReferenceEqualityComparer.Instance);
        foreach (CheckedFile file in all)
        {
            found[file] = [];
        }

        IReadOnlySet<string> listed = ListedSites(calls);
        foreach (CheckedFile file in all)
        {
            CheckAddresses(file, isWebProgram, isLibrary, listed, calls, found[file]);
        }

        var reach = new CallReach(all);
        foreach (CheckedFile file in all)
        {
            foreach (CheckedRoute route in file.Routes.Where(static r => string.Equals(r.Method, "GET", StringComparison.Ordinal)))
            {
                if (reach.Changing(route.Function) is { } changing)
                {
                    found[file].Add(Error(WebCallCodes.WebCallInGetRoute, file, route.Span,
                        $"A get route only reads, and a get request may be sent again by browsers and caches, but '{route.Function.Name}' {changing}. Answer this route with post, put or delete instead, or call the site with web_get."));
                }
            }
        }

        foreach (CheckedFile file in all)
        {
            IReadOnlyList<Diagnostic> earlier = Checked.TryGetValue(file, out CheckedWith? before) ? before.Added : [];
            IEnumerable<Diagnostic> kept = earlier.Count == 0 ? file.Diagnostics : file.Diagnostics.Where(d => !earlier.Contains(d));
            file.Diagnostics = [.. kept, .. found[file]];
            Checked.AddOrUpdate(file, new CheckedWith(key, found[file]));
        }
    }

    private static void CheckAddresses(CheckedFile file, bool isWebProgram, bool isLibrary, IReadOnlySet<string> listed, IReadOnlyList<string> calls, List<Diagnostic> found)
    {
        IEnumerable<SyntaxNode> written = file.Tree.Root.DescendantNodesAndSelf().Where(file.WebCalls.IsWritten);
        foreach (SyntaxNode literal in written)
        {
            if (!isWebProgram)
            {
                string site = file.WebCalls.Addresses.TryGetValue(literal, out WebAddressShape? named) ? named.ListedSite : "https://rates.example.com";
                found.Add(Error(WebCallCodes.WebCallsNeedWeb, file, literal.Span, isLibrary
                    ? "A library calls no other site, because only the program that uses it lists the sites it calls. Make this call in the program, and give what it answers to a function of the library."
                    : $"Calling another site needs a [web] part in agni.toml that lists the site. Add these lines there:\n[web]\ncalls = \"{site}\""));
                continue;
            }

            if (file.WebCalls.Addresses.TryGetValue(literal, out WebAddressShape? shape) && !listed.Contains(shape.ListedSite))
            {
                string line = "calls = \"" + string.Join(", ", calls.Select(static c => c.Trim()).Where(static c => c.Length > 0).Append(shape.ListedSite)) + "\"";
                found.Add(Error(WebCallCodes.WebSiteNotListed, file, literal.Span,
                    $"The program calls {shape.ListedSite}, but this site is not in the calls list under [web] in agni.toml. If the program should call it, write the line there as:\n{line}"));
            }
        }
    }

    private static Diagnostic Error(DiagnosticCodeInfo code, CheckedFile file, TextSpan span, string message) =>
        new(code.Code, Severity.Error, message, new SourceLocation(file.Tree.File, span), null, null);

    private sealed record CheckedWith(string Key, IReadOnlyList<Diagnostic> Added);
}
