using Agni.Core;
using Agni.Diagnostics;

namespace Agni.Obligations;

public static class LibraryCalls
{
    public static IReadOnlyList<CoreLibraryFunction> From(CoreProgram program, SourceFile? file = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        if (!program.Functions.Any(static f => f.Library is not null) && program.LibraryInterfaceMembers.Count == 0)
        {
            return [];
        }

        var pending = new Stack<CoreFunction>(program.Functions.Concat(program.Tests).Concat(program.Lemmas)
            .Where(f => program.ModuleAt(f.Span)?.Name.StartsWith(Agni.Semantics.PackageContractModule.ModuleMark, StringComparison.Ordinal) != true
                && (file is null || program.SourceOf(f) == file)));
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var imports = new List<CoreLibraryFunction>();
        while (pending.TryPop(out CoreFunction? function))
        {
            if (!visited.Add(function.Name))
            {
                continue;
            }

            if (function.Library is { } library)
            {
                imports.Add(library);
            }

            foreach (CoreInterfaceCall through in CoreWalk.Expressions(function.Body.Concat(function.EntryChecks).Concat(function.SequenceEntryChecks)).OfType<CoreInterfaceCall>())
            {
                if (program.LibraryInterfaceMembers.TryGetValue((through.Interface, through.Member), out CoreLibraryFunction? member))
                {
                    imports.Add(member);
                }
            }

            IEnumerable<string> calls = CoreWalk.Expressions(function.Body.Concat(function.EntryChecks).Concat(function.SequenceEntryChecks))
                .Select(static e => e switch
                {
                    CoreCall call => call.Function,
                    CoreFunctionValue value => value.Function,
                    _ => null,
                }).OfType<string>();
            IEnumerable<CorePromise> promises = function.Library is { } imported
                ? function.Promises.Where(p => p.Kind == CorePromiseKind.Requires || imported.ProvedEnsures.Contains(p.Text, StringComparer.Ordinal))
                : function.Promises;
            foreach (string name in calls.Concat(promises.Select(static p => p.Helper)))
            {
                if (program.FindFunction(name) is { } target)
                {
                    pending.Push(target);
                }
            }
        }

        return imports;
    }
}
