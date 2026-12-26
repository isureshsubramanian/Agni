using Agni.Core;
using Agni.Diagnostics;
using Agni.Obligations;
using Agni.SpecQuality;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Cli;

internal static class LibraryProvided
{
    public static CoreProgram ForVerification(CoreProgram program) => program with
    {
        AllowInterfaceEnsures = false,
    };

    public static CoreProgram ForProjectVerification(CoreProgram program, ProjectPackages? project) =>
        LibraryBuild.IsLibrary(project) ? ForVerification(program) : program;

    public static CoreProgram ForPackageVerification(CoreProgram program)
    {
        program = ForVerification(program);
        return program.Tests.Count == 0 ? program : program with
        {
            Functions = [.. program.Functions.Where(function => function.Span.IsEmpty || !program.Tests.Any(test =>
                test.Span.Start <= function.Span.Start && function.Span.End <= test.Span.End))],
            Tests = [],
        };
    }

    public static LibraryContract WithImplementations(LibraryContract contract, CoreProgram program, VerificationReport report)
    {
        var verdicts = report.Promises.Where(static v => v.Promise.Kind == CorePromiseKind.Ensures)
            .ToLookup(static v => (v.Function, v.Promise.Helper));
        var implementations = program.InterfaceImplementations.ToLookup(static pair => (pair.Key.Interface, pair.Key.Member));
        var publicInterfaces = program.Interfaces.Where(static i => i.IsPublic && !IsImported(i.Name))
            .ToLookup(static i => Simple(i.Name), StringComparer.Ordinal);
        var publicRecords = program.DataTypes.Where(static t => t.IsPublic && !t.IsChoice && !IsImported(t.Name))
            .ToLookup(static t => Simple(t.Name), StringComparer.Ordinal);
        FunctionReach reach = FunctionReach.Of(program);
        var recordProofs = new Dictionary<string, List<LibraryFunction>>(StringComparer.Ordinal);

        LibraryInterface[] interfaces = [.. contract.Interfaces.Select(iface => iface with
        {
            Members = [.. iface.Members.Select(member =>
            {
                string name = Simple(member.Name);
                string[] identities = [.. publicInterfaces[iface.Name].Select(static i => i.Name)];
                if (identities is not [var identity])
                {
                    return WithVerdicts(member, static _ => Verdict.Guarded);
                }

                var providers = implementations[(identity, name)].ToArray();
                IReadOnlyList<CorePromise> promises = program.InterfaceContracts.GetValueOrDefault((identity, name)) ?? [];
                Verdict ForProvider(string implementation, LibraryPromise promise)
                {
                    CorePromise[] matches = [.. promises.Where(p => p.Kind == CorePromiseKind.Ensures
                        && (p.Text == promise.Text || p.DisplayText == promise.Text))];
                    return matches is [var match] && verdicts[(implementation, match.Helper)].ToArray() is [var verdict]
                        ? Of(verdict) : Verdict.Guarded;
                }

                foreach (var provider in providers)
                {
                    string record = Simple(provider.Key.Record);
                    if (publicRecords[record].Select(static t => t.Name).ToArray() is [var recordIdentity]
                        && recordIdentity == provider.Key.Record)
                    {
                        if (!recordProofs.TryGetValue(record, out List<LibraryFunction>? proofs))
                        {
                            proofs = [];
                            recordProofs.Add(record, proofs);
                        }

                        LibraryFunction proof = WithVerdicts(member, p => ForProvider(provider.Value, p));
                        proofs.Add(proof with { Name = iface.Name + "." + name, Promises = [.. proof.Promises.Where(static p => p.Kind == "ensures")], Labels = reach.LabelsOf(provider.Value) });
                    }
                }

                return WithVerdicts(member, promise => providers.Length == 0
                    ? Verdict.Guarded : providers.Min(p => ForProvider(p.Value, promise))) with
                {
                    Labels = providers.Aggregate(FunctionLabels.None, (labels, provider) => labels | reach.LabelsOf(provider.Value)),
                };
            })],
        })];

        return contract with
        {
            Interfaces = interfaces,
            Types = [.. contract.Types.Select(t => recordProofs.TryGetValue(t.Name, out var proofs) ? t with { Provides = proofs } : t)],
            Prints = Prints(program, reach),
            ExternalInterfaces = [.. program.ProvidedInterfaces.Where(static provider => !IsImported(provider.Key))
                .SelectMany(static provider => provider.Value).Where(IsImported)
                .Select(PackageContractModule.WithoutMark).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
        };
    }

    private static string[] Prints(CoreProgram program, FunctionReach reach)
    {
        HashSet<string> providers = [.. program.InterfaceImplementations.Values];
        IEnumerable<string> functions = program.Functions
            .Where(function => (function.IsPublic || providers.Contains(function.Name)) && function.Library is null && !function.IsPromise && !function.IsLemma && reach.Prints(function.Name))
            .Select(program.NameInFile);
        IEnumerable<string> members = program.InterfaceImplementations
            .Where(pair => reach.Prints(pair.Value))
            .Select(pair => (IsImported(pair.Key.Interface) ? PackageContractModule.WithoutMark(pair.Key.Interface) : Simple(pair.Key.Interface)) + "." + pair.Key.Member);
        return [.. functions.Concat(members).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    private static LibraryFunction WithVerdicts(LibraryFunction member, Func<LibraryPromise, Verdict> verdict)
    {
        LibraryPromise[] promises = [.. member.Promises.Select(p => p.Kind == "ensures"
            ? p with { Verdict = verdict(p), Bound = null, Broken = null } : p)];
        return member with { Promises = promises, Verdict = promises.Length == 0 ? member.Verdict : promises.Min(static p => p.Verdict) };
    }

    private static string Simple(string name) => name[(name.LastIndexOf('.') + 1)..];

    private static bool IsImported(string name) => name.StartsWith(PackageContractModule.ModuleMark, StringComparison.Ordinal);

    public static IReadOnlyList<Diagnostic> UnportablePromises(CheckedProgram program)
    {
        var problems = new List<Diagnostic>();
        foreach (CheckedFile file in ProgramCommands.InFileOrder(program))
        {
            var exports = file.Functions.Where(static f => f.IsPublic).Select(static f => (Function: f, Name: f.Name))
                .Concat(file.DataTypes.Where(static t => t.IsPublic).SelectMany(static t => t.Members)
                    .Where(static m => m.Function.IsPublic).Select(static m => (m.Function, m.QualifiedName)))
                .Concat(file.Interfaces.Where(static i => i.IsPublic).SelectMany(static i => i.Members.Select(m => (m, i.Name + "." + m.Name))));
            foreach (var (function, name) in exports)
            {
                if (function.Declaration is not { } declaration)
                {
                    continue;
                }

                IEnumerable<PromiseSyntax> promises = declaration.Kind == SyntaxKind.InterfaceMember
                    ? new InterfaceMemberSyntax(declaration).Promises
                    : new FunctionSyntax(declaration).Promises;
                foreach (PromiseSyntax promise in promises)
                {
                    foreach (SyntaxNode node in promise.Node.DescendantNodesAndSelf().Reverse())
                    {
                        Symbol? symbol = file.SymbolOf(node) ?? file.RangeConversions.GetValueOrDefault(node);
                        Symbol? owner = symbol switch
                        {
                            FunctionSymbol { InterfaceOwner: { } iface } => iface,
                            CaseSymbol choice => choice.Owner.Definition,
                            FieldSymbol field => field.Owner.Owner.Definition,
                            DataTypeSymbol data => data.Definition,
                            FunctionSymbol or RangeTypeSymbol or InterfaceSymbol => symbol,
                            _ => null,
                        };
                        if (owner?.Declaration is not { } target)
                        {
                            continue;
                        }

                        bool publicName = owner switch
                        {
                            FunctionSymbol fn => fn.IsPublic,
                            RangeTypeSymbol range => range.IsPublic,
                            InterfaceSymbol iface => iface.IsPublic,
                            DataTypeSymbol data => data.IsPublic,
                            _ => false,
                        };
                        CheckedFile? origin = program.FileOf(target);
                        if (publicName && origin == file)
                        {
                            continue;
                        }

                        string reason = !publicName
                            ? $"names '{symbol!.Name}', which is not pub. Make '{symbol.Name}' pub with a name no other file of the library uses, or write the promise without it."
                            : $"names '{symbol!.Name}' from another file or package. Write the promise using declarations in its own file.";
                        problems.Add(new Diagnostic(DiagnosticCodes.LibraryImportInvalid.Code, Severity.Error,
                            $"The promise '{file.Tree.TextOf(promise.Node).Trim()}' of '{name}' {reason}",
                            new SourceLocation(file.Tree.File, promise.Node.Span)));
                        break;
                    }
                }
            }
        }

        return problems;
    }

    private static Verdict Of(PromiseVerdict verdict) =>
        verdict.Proved && !verdict.IsBroken && !verdict.IsBounded && !verdict.NoCaller && !verdict.IsTwin ? Verdict.Proved : Verdict.Guarded;
}
