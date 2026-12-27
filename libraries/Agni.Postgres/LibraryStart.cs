using Agni.Runtime;

namespace Agni.Postgres;

public sealed class LibraryStart : ILibraryStart
{
    public Task<LibraryOpening> Open(IReadOnlyList<string> settings, bool testing, CancellationToken cancellationToken) =>
        PostgresEngine.Instance.Open(settings, testing, cancellationToken);
}
