using Agni.Runtime;

namespace Agni.SqlServer;

public sealed class LibraryStart : ILibraryStart
{
    public Task<LibraryOpening> Open(IReadOnlyList<string> settings, bool testing, CancellationToken cancellationToken) =>
        SqlServerEngine.Instance.Open(settings, testing, cancellationToken);
}
