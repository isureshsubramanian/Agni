using Agni.Runtime;

namespace Agni.Database;

public sealed class LibraryStart : ILibraryStart
{
    public Task<LibraryOpening> Open(IReadOnlyList<string> settings, bool testing, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Count == 2
            ? AgniDatabase.Open(settings[0], settings[1], testing, cancellationToken)
            : Task.FromResult(new LibraryOpening(null, new LibraryFailure("NotAllowed", "The database library requires an engine and a saved description.")));
    }
}
