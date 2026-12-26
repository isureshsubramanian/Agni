using System.Runtime.CompilerServices;
using Agni.Diagnostics;
using WebAccessKind = Agni.Runtime.WebAccessKind;
using Agni.Syntax;

namespace Agni.Semantics;

public static class RouteRules
{
    private static readonly ConditionalWeakTable<CheckedFile, object> Checked = [];

    public static void Check(CheckedProgram program, bool isWebProgram)
    {
        ArgumentNullException.ThrowIfNull(program);
        Check([.. program.Files.Where(pair => !program.Contracts.ContainsKey(pair.Key)).Select(static pair => pair.Value)], isWebProgram,
            [.. program.Files.Where(pair => program.Contracts.ContainsKey(pair.Key)).Select(static pair => pair.Value)]);
    }

    public static void Check(CheckedFile file, bool isWebProgram)
    {
        ArgumentNullException.ThrowIfNull(file);
        Check([file], isWebProgram, []);
    }

    public static IReadOnlyList<CheckedFile> InOrder(IEnumerable<CheckedFile> files) =>
        [.. files.OrderBy(static file => Path.GetFileName(file.Tree.File.Path), StringComparer.Ordinal)];

    private static void Check(IReadOnlyList<CheckedFile> files, bool isWebProgram, IReadOnlyList<CheckedFile> packages)
    {
        CheckedFile[] fresh = [.. InOrder(files).Where(static file => !Checked.TryGetValue(file, out _))];
        if (fresh.Length == 0)
        {
            return;
        }

        var found = new Dictionary<CheckedFile, List<Diagnostic>>(ReferenceEqualityComparer.Instance);
        foreach (CheckedFile file in fresh)
        {
            Checked.AddOrUpdate(file, file);
            found[file] = [];
            CheckPersonalMarks(file, found[file]);
            bool isProofFile = ProofCode.IsProofFile(file.Tree.File.Path);
            if (isWebProgram && !isProofFile)
            {
                continue;
            }

            foreach (SyntaxNode item in file.Tree.Root.ChildNodes())
            {
                if (RouteLineSyntax.Of(item) is { } line)
                {
                    found[file].Add(Error(DiagnosticCodes.RouteOutsideWebProgram, file, line.Method.Span,
                        isProofFile ? "A proof file is never part of the running program, so no request would reach this route. Move the function and its route line to the file it belongs to."
                            : "Routes stand only in a program whose agni.toml has a [web] part; this one has none, or it is a library, which cannot have routes."));
                }
            }
        }

        if (isWebProgram)
        {
            (CheckedFile File, CheckedRoute Route)[] routes = [.. fresh.SelectMany(static file => file.Routes.Select(route => (file, route)))];
            AccessLine[] lines = [.. routes.Select(static pair => new AccessLine(pair.File, pair.Route.Span, pair.Route.Access)), .. fresh.SelectMany(AccessLine.OfFiles)];
            CheckShapes(routes, found);
            CheckCallers(lines, WebAccessKind.Role, found);
            CheckCallers(lines, WebAccessKind.Key, found);
            ServedParts.Check(routes, fresh, found);
            PrintRules.Check(fresh, packages, found);
            AccountRules.Check(fresh, routes, lines, found);
        }

        TableRules.Check(fresh, isWebProgram, found);

        foreach (CheckedFile file in fresh)
        {
            if (found[file].Count > 0)
            {
                file.Diagnostics = [.. file.Diagnostics, .. found[file]];
            }
        }
    }

    private static void CheckPersonalMarks(CheckedFile file, List<Diagnostic> found)
    {
        foreach (SyntaxNode field in file.Tree.Root.DescendantNodesAndSelf().Where(static node => node.Kind == SyntaxKind.Field))
        {
            foreach (SyntaxNode mark in PersonalWords.Marks(field).Skip(1))
            {
                found.Add(Error(RouteRuleCodes.PersonalMarkWrong, file, mark.Span, "'personal' stands once after the type of a field, as in 'email: Email personal'. Remove the second one."));
            }
        }
    }

    private static void CheckShapes((CheckedFile File, CheckedRoute Route)[] routes, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        var first = new Dictionary<string, (CheckedFile File, CheckedRoute Route)>(StringComparer.Ordinal);
        foreach ((CheckedFile file, CheckedRoute route) in routes)
        {
            if (!first.TryAdd(route.Shape, (file, route)))
            {
                (CheckedFile earlierFile, CheckedRoute earlier) = first[route.Shape];
                found[file].Add(Error(DiagnosticCodes.RouteClash, file, route.Span,
                    $"Another route already answers {route.Method.ToLowerInvariant()} with this address shape, so no request could tell them apart.",
                    [new RelatedLocation(new SourceLocation(earlierFile.Tree.File, earlier.Span), "the other route is here")]));
            }
        }
    }

    private static void CheckCallers(AccessLine[] lines, WebAccessKind kind, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        DataTypeSymbol? chosen = null;
        AccessLine? chosenBy = null;
        foreach (AccessLine line in lines)
        {
            foreach (RouteAccessTerm term in line.Access.Where(t => t.Kind == kind && t.Case is not null))
            {
                DataTypeSymbol owner = term.Case!.Owner;
                if (chosen is null)
                {
                    chosen = owner;
                    chosenBy = line;
                    continue;
                }

                if (!ReferenceEquals(owner, chosen))
                {
                    string what = kind == WebAccessKind.Role ? "roles" : "keys";
                    found[line.File].Add(Error(DiagnosticCodes.RouteAccessWrong, line.File, term.Span,
                        $"All {what} of the program are cases of one choice; '{term.Case.Name}' is a case of {owner.Name}, but the {what} before are cases of {chosen.Name}.",
                        [new RelatedLocation(new SourceLocation(chosenBy!.File.Tree.File, chosenBy.Span), "the first of them")]));
                }
            }
        }

        if (kind == WebAccessKind.Key && chosen is not null)
        {
            foreach (AccessLine line in lines)
            {
                foreach (RouteAccessTerm term in line.Access.Where(t => t.Kind == WebAccessKind.Role && ReferenceEquals(t.Case?.Owner, chosen)))
                {
                    found[line.File].Add(Error(DiagnosticCodes.RouteAccessWrong, line.File, term.Span,
                        $"{chosen.Name} holds the keys, so its cases cannot also be roles. Declare the roles in a choice of their own."));
                }
            }
        }
    }

    private static Diagnostic Error(DiagnosticCodeInfo code, CheckedFile file, TextSpan span, string message, IReadOnlyList<RelatedLocation>? related = null) =>
        new(code.Code, Severity.Error, message, new SourceLocation(file.Tree.File, span), related, null);
}
