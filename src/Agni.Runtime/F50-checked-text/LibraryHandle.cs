using System.Reflection;
using System.Runtime.Loader;

namespace Agni.Runtime;

public abstract class LibraryHandle
{
    internal static void TrustForTests(string library) => TestLibraries.TryAdd(library, 0);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> TestLibraries = new(StringComparer.Ordinal);

    public virtual bool InBlock => false;

    public static Task<LibraryOpening> OpenLibrary(string library, params string[] settings) =>
        OpenLibrary(library, settings, CancellationToken.None);

    public static async Task<LibraryOpening> OpenLibrary(string library, IReadOnlyList<string> settings, CancellationToken cancellationToken)
    {
        if (library != "Agni.Database" && !TestLibraries.ContainsKey(library))
        {
            return Unavailable("The requested library is not trusted.");
        }

        Assembly runtime = typeof(LibraryHandle).Assembly;
        string? folder = Path.GetDirectoryName(runtime.Location);
        if (string.IsNullOrEmpty(folder))
        {
            return Unavailable("Publish without the single-file option to use this library.");
        }

        string path = Path.Combine(folder, library + ".dll");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(path))
            {
                return Unavailable($"The library {library} is not beside Agni.Runtime.");
            }

            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                return Unavailable($"The library {library} must be a file beside Agni.Runtime.");
            }

            AssemblyName identity = AssemblyName.GetAssemblyName(path);
            if (identity.Name != library || identity.Version != runtime.GetName().Version)
            {
                return Unavailable($"The library {library} does not match the name and version required by Agni.Runtime.");
            }

            Assembly assembly = AssemblyLoadContext.GetLoadContext(runtime)!.LoadFromAssemblyPath(path);
            if (!string.Equals(assembly.Location, path, StringComparison.Ordinal) ||
                assembly.GetName().Name != library || assembly.GetName().Version != identity.Version)
            {
                return Unavailable($"The library {library} was not loaded from beside Agni.Runtime.");
            }

            Type? start = assembly.GetType(library + ".LibraryStart");
            if (start is not { IsClass: true, IsPublic: true, IsAbstract: false } ||
                !typeof(ILibraryStart).IsAssignableFrom(start) || start.GetConstructor(Type.EmptyTypes) is null ||
                Activator.CreateInstance(start) is not ILibraryStart found)
            {
                return Unavailable($"The library {library} has no part that runs.");
            }

            LibraryTests.Scope? test = LibraryTests.Current;
            LibraryOpening opening = await found.Open(settings, test is not null, cancellationToken).ConfigureAwait(false);
            if (!opening.Failed)
            {
                test?.Opened(opening.Handle);
            }

            return opening;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return Unavailable($"The library {library} could not be loaded or started.");
        }
    }

    public virtual Task EndTestAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static LibraryOpening Unavailable(string message) => new(null, new LibraryFailure("LibraryMissing", message));

    public abstract Task<LibraryOpening> Begin();

    public abstract Task<LibraryAnswer> Save();

    public abstract Task<LibraryAnswer> Undo();

    public virtual Task<LibraryAnswer> Ask(string name, LibraryValues values) => throw Unknown(name);

    public virtual Task<LibraryAnswer> Read(LibraryCommand command, LibraryValues values, long most) => throw Unknown(nameof(Read));

    public virtual Task<LibraryAnswer> Change(LibraryCommand command, LibraryValues values, long most) => throw Unknown(nameof(Change));

    public virtual Task<LibraryAnswer> ChangeRead(LibraryCommand command, LibraryValues values, long most) => throw Unknown(nameof(ChangeRead));

    public virtual Task<LibraryAnswer> ChangeMany(LibraryCommand command, LibraryValues rows, long most) => throw Unknown(nameof(ChangeMany));

    public virtual LibraryHandle ForUser(string user) => throw Unknown(nameof(ForUser));

    public virtual LibraryHandle WithLimit(long seconds) => throw Unknown(nameof(WithLimit));

    public virtual LibraryHandle Fail(string kind, string message) => this;

    private static InvalidOperationException Unknown(string name) => new($"This library does not offer {name}.");
}
