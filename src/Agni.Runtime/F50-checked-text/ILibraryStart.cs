namespace Agni.Runtime;

public interface ILibraryStart
{
    Task<LibraryOpening> Open(IReadOnlyList<string> settings, bool testing, CancellationToken cancellationToken);
}
