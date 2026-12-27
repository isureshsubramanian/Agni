using Agni.Diagnostics;

namespace Agni.Semantics;

internal static class ParallelInterfaces
{
    internal const string Advice = "Keep opaque .NET objects local to the task that uses them, and collect a sequence with '.to_list()' first.";
    internal const string InlineAdvice = "An inline function may later run in parallel work. Give the value to a named function instead.";

    internal static void Check(IReadOnlyCollection<CheckedFile> files, CancellationToken cancellationToken)
    {
        var unsafeInterfaces = new HashSet<InterfaceSymbol>(ReferenceEqualityComparer.Instance);
        var links = new Dictionary<InterfaceSymbol, HashSet<InterfaceSymbol>>(ReferenceEqualityComparer.Instance);
        foreach ((InterfaceSymbol iface, AgniType type) in files.SelectMany(file => file.ParallelProviders))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (CollectionTypes.CannotShareWithTasks(type))
            {
                unsafeInterfaces.Add(iface);
            }

            FindInterfaces(type, part =>
            {
                if (!links.TryGetValue(part, out HashSet<InterfaceSymbol>? providers))
                {
                    providers = new HashSet<InterfaceSymbol>(ReferenceEqualityComparer.Instance);
                    links.Add(part, providers);
                }

                providers.Add(iface);
                return false;
            });
        }

        var pending = new Queue<InterfaceSymbol>(unsafeInterfaces);
        while (pending.TryDequeue(out InterfaceSymbol? iface))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (InterfaceSymbol parent in links.GetValueOrDefault(iface) ?? [])
            {
                if (unsafeInterfaces.Add(parent))
                {
                    pending.Enqueue(parent);
                }
            }
        }

        if (unsafeInterfaces.Count == 0)
        {
            return;
        }

        foreach (CheckedFile file in files)
        {
            var diagnostics = new List<Diagnostic>();
            var reported = new HashSet<TextSpan>(file.Diagnostics.Where(d => d.Code == DiagnosticCodes.ForeignObjectInParallel.Code)
                .Select(d => d.Location.Span));
            foreach ((TextSpan span, AgniType type, bool inline) in file.ParallelInterfaceUses)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (FindInterfaces(type, unsafeInterfaces.Contains) && reported.Add(span))
                {
                    diagnostics.Add(new Diagnostic((inline ? DiagnosticCodes.ForeignObjectInClosure : DiagnosticCodes.ForeignObjectInParallel).Code, Severity.Error,
                        inline
                            ? $"An inline function cannot use '{type}' from outside it, because here that value can hold a record with a .NET object or a sequence. {InlineAdvice}"
                            : $"Parallel work cannot share '{type}' because an interface value can hold a record with an opaque .NET object or a sequence. {Advice}",
                        new SourceLocation(file.Tree.File, span)));
                }
            }

            if (diagnostics.Count > 0)
            {
                file.Diagnostics = [.. file.Diagnostics, .. diagnostics];
            }
        }
    }

    private static bool FindInterfaces(AgniType type, Func<InterfaceSymbol, bool> matches) =>
        CollectionTypes.Find(type, part => part.Interface is { } iface && matches(iface),
            new HashSet<AgniType>(ReferenceEqualityComparer.Instance), includeSequenceItems: true) is not null;
}
