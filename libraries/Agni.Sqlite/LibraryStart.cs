using Agni.Runtime;

namespace Agni.Sqlite;

public sealed class LibraryStart : ILibraryStart
{
    public Task<LibraryOpening> Open(IReadOnlyList<string> settings, bool testing, CancellationToken cancellationToken) =>
        SqliteEngine.Instance.Open(settings, testing, cancellationToken);
}
