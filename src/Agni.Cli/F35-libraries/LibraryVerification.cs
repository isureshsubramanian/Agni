using System.Text.Encodings.Web;
using System.Text.Json;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal static class LibraryVerification
{
    public const string Option = "--libraries";

    private static readonly JsonSerializerOptions DeclarationText = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static async Task<IReadOnlyList<string>> CheckAsync(ProjectPackages? project, CancellationToken cancellationToken)
    {
        var problems = new List<string>();
        if (project is null)
        {
            return problems;
        }

        var pending = new Queue<UsedLibrary>(project.Contracts);
        var verified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (pending.TryDequeue(out UsedLibrary? used))
        {
            if (!verified.Add(used.Module.Package))
            {
                continue;
            }


            cancellationToken.ThrowIfCancellationRequested();
            string label = used.Module.Package + " " + used.Module.Version;
            LibraryPackageRead read = LibraryPackages.Read(used.Archive);
            if (!read.IsValid)
            {
                problems.AddRange(read.Problems.Select(p => p + " (" + label + ")"));
                continue;
            }

            LibraryPackage packed = read.Package!;
            if (!string.Equals(packed.Id, used.Module.Package, StringComparison.OrdinalIgnoreCase)
                || packed.Version != used.Module.Version
                || !LibraryContracts.Write(packed.Contract).AsSpan().SequenceEqual(LibraryContracts.Write(used.Contract))
                || !LibraryLabels.Write(packed.Contract).AsSpan().SequenceEqual(LibraryLabels.Write(used.Contract)))
            {
                problems.Add($"{DiagnosticCodes.LibraryPackageUnreadable.Code}: {label}: the package identity or its contract differs from the restored DLL.");
                continue;
            }

            Dictionary<string, string> sources = packed.Sources.ToDictionary(static f => f.Name, static f => f.Text, StringComparer.Ordinal);
            var trees = packed.Sources.Select(f => Parser.Parse(new SourceFile(f.Name, f.Text))).ToArray();
            HashSet<string> dependencies = trees.SelectMany(LibraryEntry.UsedFiles).ToHashSet(StringComparer.Ordinal);
            string[] entries = [.. sources.Keys.Where(name => !dependencies.Contains(name))];
            if (entries.Length != 1)
            {
                problems.Add($"{DiagnosticCodes.LibraryPackageUnreadable.Code}: {label}: the shipped sources must have one entry.");
                continue;
            }

            PackageUse[] uses = [.. trees.SelectMany(PackageUses.Collect)];
            if (uses.Any(use => use.Name is null || !packed.Dependencies.Any(d => string.Equals(d.Id, use.Name, StringComparison.OrdinalIgnoreCase)
                && project.Reached.Any(p => string.Equals(p.Name, d.Id, StringComparison.OrdinalIgnoreCase) && (p.Version == d.Version || "[" + p.Version + "]" == d.Version)))))
            {
                problems.Add($"{DiagnosticCodes.LibraryPackageUnreadable.Code}: {label}: the shipped sources use a package outside the restored dependency versions.");
                continue;
            }

            (IReadOnlyList<UsedLibrary> imports, IReadOnlyList<string> invalid) = LibraryImports.Read(
                project.Reached.Where(p => uses.Any(use => string.Equals(use.Name, p.Name, StringComparison.OrdinalIgnoreCase))), used.Archive, project.Reached);
            if (invalid.Count > 0)
            {
                problems.AddRange(invalid);
                continue;
            }

            foreach (UsedLibrary import in imports)
            {
                pending.Enqueue(import);
            }

            var entry = new SourceFile(entries[0], sources[entries[0]]);
            CheckedProgram checkedLibrary = await AgniCompiler.LoadProgramAsync(entry, project.Project.Target,
                SingleFileCommands.CompileRoot(), cancellationToken, imports.Select(static c => c.Module).ToArray(), sources).ConfigureAwait(false);
            if (checkedLibrary.HasErrors || ProgramCommands.InFileOrder(checkedLibrary).Count() != sources.Count)
            {
                problems.Add($"{DiagnosticCodes.LibraryPackageUnreadable.Code}: {label}: the shipped sources could not be checked. {DiagnosticText.Format(checkedLibrary.AllDiagnostics)}");
                continue;
            }

            IReadOnlyList<string> links = await AgniCompiler.CheckLibraryLinksAsync(checkedLibrary, project.Project.Target,
                SingleFileCommands.CompileRoot(), cancellationToken).ConfigureAwait(false);
            if (links.Count > 0)
            {
                problems.AddRange(links.Select(p => p + " (" + label + ")"));
                continue;
            }

            CoreProgram program = await DeepWork.RunAsync(() => LibraryProvided.ForPackageVerification(CoreLowering.Lower(checkedLibrary)), cancellationToken).ConfigureAwait(false);
            VerificationReport report = await Counterexamples.VerifyAsync(program, runMain: true, cancellationToken).ConfigureAwait(false);
            LibraryContract actual = LibraryProvided.WithImplementations(LibraryContracts.Build(packed.Contract.Library, ProgramCommands.InFileOrder(checkedLibrary)
                .Select(file => (file.Tree, ContractsCommand.Sheet(checkedLibrary, file, program, report)))), program, report);
            Compare(label, packed.Contract, actual, problems);
        }

        return problems;
    }

    private static void Compare(string label, LibraryContract recorded, LibraryContract actual, List<string> problems)
    {
        CompareDeclarations(label, "signature", Signatures(recorded), Signatures(actual), problems);
        CompareDeclarations(label, "type declaration", Types(recorded), Types(actual), problems);
        CompareDeclarations(label, "interface declaration", Interfaces(recorded), Interfaces(actual), problems);
        CompareDeclarations(label, "type rule", Rules(recorded.TypeRules), Rules(actual.TypeRules), problems);
        CompareDeclarations(label, "keeper rule", Rules(recorded.KeeperRules), Rules(actual.KeeperRules), problems);

        CompareDeclarations(label, LabelSheet.Field, Labels(recorded, recorded), Labels(actual, recorded), problems);

        if (recorded.Prints is { } prints)
        {
            CompareDeclarations(label, "print", prints.Select(static name => (name, "prints")), (actual.Prints ?? []).Select(static name => (name, "prints")), problems);
        }

        if (recorded.ExternalInterfaces is not { } recordedInterfaces
            || actual.ExternalInterfaces is not { } actualInterfaces
            || !recordedInterfaces.Order(StringComparer.Ordinal).SequenceEqual(actualInterfaces.Order(StringComparer.Ordinal), StringComparer.Ordinal))
        {
            string earlier = recorded.ExternalInterfaces is { } beforeInterfaces ? "[" + string.Join(", ", beforeInterfaces) + "]" : "missing";
            string now = actual.ExternalInterfaces is { } afterInterfaces ? "[" + string.Join(", ", afterInterfaces) + "]" : "missing";
            problems.Add($"{DiagnosticCodes.LibraryVerdictChanged.Code}: {label}, externalInterfaces: recorded {earlier}, re-verified {now}.");
        }

        var before = Promises(recorded);
        var after = Promises(actual);
        foreach (var key in before.Keys.Union(after.Keys))
        {
            string[] expected = before.GetValueOrDefault(key) ?? [];
            string[] verified = after.GetValueOrDefault(key) ?? [];
            if (!expected.SequenceEqual(verified, StringComparer.Ordinal))
            {
                string earlier = expected.Length == 0 ? "missing" : string.Join(", ", expected);
                string now = verified.Length == 0 ? "missing" : string.Join(", ", verified);
                problems.Add($"{DiagnosticCodes.LibraryVerdictChanged.Code}: {label}, {key.Function}, {key.Promise}: recorded {earlier}, re-verified {now}.");
            }
        }
    }

    private static void CompareDeclarations(string label, string part,
        IEnumerable<(string Name, string Text)> recorded, IEnumerable<(string Name, string Text)> actual, List<string> problems)
    {
        var before = recorded.ToLookup(static item => item.Name, static item => item.Text, StringComparer.Ordinal);
        var after = actual.ToLookup(static item => item.Name, static item => item.Text, StringComparer.Ordinal);
        foreach (string name in before.Select(static group => group.Key).Union(after.Select(static group => group.Key), StringComparer.Ordinal))
        {
            string[] earlier = [.. before[name].Order(StringComparer.Ordinal)];
            string[] now = [.. after[name].Order(StringComparer.Ordinal)];
            if (!earlier.SequenceEqual(now, StringComparer.Ordinal))
            {
                problems.Add($"{DiagnosticCodes.LibraryVerdictChanged.Code}: {label}, {name}, {part}: recorded {Show(earlier)}, re-verified {Show(now)}.");
            }
        }
    }

    private static string Show(string[] declarations) => declarations.Length == 0 ? "missing" : string.Join("; ", declarations);

    private static IEnumerable<(string Name, string Text)> Signatures(LibraryContract contract) =>
        contract.Functions.Select(static f => (f.Name, f.Header))
            .Concat(contract.Interfaces.SelectMany(static i => i.Members.Select(f => (i.Name + " member " + f.Name, f.Header))))
            .Concat(contract.Types.SelectMany(static t => t.Provides.Select(f => (t.Name + " provides " + f.Name, f.Header))));

    private static IEnumerable<(string Name, string Text)> Labels(LibraryContract contract, LibraryContract recorded)
    {
        HashSet<string> known = LibraryLabels.Of(recorded).Where(static f => f.Labels is not null).Select(static f => f.Name).ToHashSet(StringComparer.Ordinal);
        return LibraryLabels.Of(contract).Where(f => known.Contains(f.Name)).Select(static f => (f.Name, LabelSheet.Shown(f.Labels ?? FunctionLabels.Everything)));
    }

    private static IEnumerable<(string Name, string Text)> Types(LibraryContract contract) =>
        contract.Types.Select(static t => (t.Name, JsonSerializer.Serialize(new { kind = t.Kind, header = t.Header, members = t.Members }, DeclarationText)));

    private static IEnumerable<(string Name, string Text)> Interfaces(LibraryContract contract) =>
        contract.Interfaces.Select(static i => (i.Name, i.Header));

    private static IEnumerable<(string Name, string Text)> Rules(IReadOnlyList<LibraryRule> rules) =>
        rules.Select(static r => (r.Name, JsonSerializer.Serialize(new
        {
            text = r.Text,
            reading = r.Reading,
            uses = r.Uses.Order(StringComparer.Ordinal),
        }, DeclarationText)));

    private static Dictionary<(string Function, string Promise), string[]> Promises(LibraryContract contract) =>
        contract.Functions.SelectMany(f => f.Promises.Select(p => (f.Name, Promise: p)))
            .Concat(contract.Interfaces.SelectMany(i => i.Members.SelectMany(f => f.Promises.Select(p => (i.Name + "." + f.Name, Promise: p)))))
            .Concat(contract.Types.SelectMany(t => t.Provides.SelectMany(f => f.Promises.Select(p => (t.Name + " provides " + f.Name, Promise: p)))))
            .GroupBy(static item => (item.Item1, item.Promise.Text))
            .ToDictionary(static group => group.Key, static group => group
                .Select(static p => p.Promise.Broken is not null ? "Broken" : BoundedVerdicts.Name(p.Promise.Verdict, p.Promise.Bound))
                .Order(StringComparer.Ordinal).ToArray());
}
