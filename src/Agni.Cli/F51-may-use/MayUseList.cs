using Agni.Metadata.MayUse;
using Agni.Semantics;
using Agni.SpecQuality;

namespace Agni.Cli;

internal static class MayUseList
{
    private static readonly Dictionary<string, Powers> OwnLibraries = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Agni.Sql"] = Powers.Nothing,
        ["Agni.Sqlite"] = Powers.Files,
        ["Agni.Postgres"] = Powers.Internet,
        ["Agni.SqlServer"] = Powers.Internet,
        ["Agni.Redis"] = Powers.Internet,
    };

    public static async Task<IReadOnlyList<MayUseEntry>> OfAsync(CheckedProgram program, CheckedFile start, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(start);
        ProjectPackages? project = ProjectTarget.Project;
        HashSet<string> packageLibraries = project?.LibraryNames() ?? [];
        IReadOnlyList<CheckedFile> files = ReachedFiles.From(program, start);
        var entries = new List<MayUseEntry>();
        foreach (CheckedFile file in files)
        {
            entries.Add(new MayUseEntry(Path.GetFileName(file.Tree.File.Path), null, false, Words(file.Bindings.SelectMany(binding => Of(binding, packageLibraries)))));
        }

        string[] direct = [.. files.SelectMany(static file => PackageUses.CollectWritten(file.Tree)).Select(static use => use.Name).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
        foreach (string name in Closure(direct, project).OrderBy(static name => name, StringComparer.OrdinalIgnoreCase))
        {
            RestoredPackage? package = project?.Reached.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (OwnLibraries.TryGetValue(name, out Powers own))
            {
                entries.Add(new MayUseEntry(name, package?.Version ?? LibraryBuild.RuntimeVersion(), false,
                    [.. PowerTable.Words.Where(word => own.HasFlag(word.Power)).Select(static word => new MayUseWord(word.Word, []))]));
                continue;
            }

            if (package is null)
            {
                continue;
            }

            IReadOnlyList<MayUseWord> words = Words(await project!.PowersOfAsync(package, packageLibraries, cancellationToken).ConfigureAwait(false));
            if (words.Count > 0 || direct.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                bool fromAgni = project.Contracts.Any(contract => string.Equals(contract.Module.Package, name, StringComparison.OrdinalIgnoreCase));
                entries.Add(new MayUseEntry(package.Name, package.Version, !fromAgni, words));
            }
        }

        return entries;
    }

    private static HashSet<string> Closure(IReadOnlyList<string> direct, ProjectPackages? project)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var waiting = new Queue<string>(direct);
        while (waiting.TryDequeue(out string? name))
        {
            if (string.Equals(name, "Agni.Runtime", StringComparison.OrdinalIgnoreCase) || !seen.Add(name) || OwnLibraries.ContainsKey(name))
            {
                continue;
            }

            foreach (string dependency in project?.Reached.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Dependencies ?? [])
            {
                waiting.Enqueue(dependency);
            }
        }

        return seen;
    }

    private static IEnumerable<(Powers Power, string Part)> Of(ForeignBinding binding, HashSet<string> packageLibraries)
    {
        int nameStart = binding.TypeName.AsSpan(0, binding.TypeName.AsSpan().IndexOfAny('+', '`') is >= 0 and var end ? end : binding.TypeName.Length).LastIndexOf('.');
        string space = nameStart < 0 ? string.Empty : binding.TypeName[..nameStart];
        string type = binding.TypeName[(nameStart + 1)..];
        string member = binding.ClrMemberName ?? binding.MemberName;
        bool makes = member is ".ctor" or "new";
        bool takesText = binding.ParameterTypes.ElementAtOrDefault(binding.IsInstance ? 1 : 0)?.Kind == TypeKind.Text;
        Powers? power = PowerTable.Find(space, type, makes ? ".ctor" : member, takesText);
        if (power is not null && PowerTable.Find(space, type, "get_" + member, takesText) is { } read)
        {
            power |= read;
        }

        if (power is null && binding.LibraryName is { } library && packageLibraries.Contains(library))
        {
            yield break;
        }

        string part = makes ? "new " + binding.TypeName : binding.TypeName + "." + PowerReader.Shown(member);
        foreach ((Powers one, _) in PowerTable.Words)
        {
            if ((power ?? Powers.Anything).HasFlag(one))
            {
                yield return (one, part);
            }
        }
    }

    private static IReadOnlyList<MayUseWord> Words(IEnumerable<(Powers Power, string Part)> found)
    {
        ILookup<Powers, string> parts = found.ToLookup(static item => item.Power, static item => item.Part);
        return [.. PowerTable.Words.Where(word => parts.Contains(word.Power))
            .Select(word => new MayUseWord(word.Word, [.. parts[word.Power].Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]))];
    }
}
