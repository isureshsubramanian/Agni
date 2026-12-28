namespace Agni.Runtime;

public sealed class LibraryOpening(LibraryHandle? handle, LibraryFailure? failure)
{
    public bool Failed => failure is not null;

    public string FailureKind => failure?.Kind ?? string.Empty;

    public string FailureMessage => failure?.Message ?? string.Empty;

    public LibraryHandle Handle => handle ?? throw new InvalidOperationException("The library was not opened.");
}
