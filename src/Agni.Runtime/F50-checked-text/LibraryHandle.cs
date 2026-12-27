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
        bool provider = IsProvider(library);
        if (!IsTrusted(library))
        {
            return Unavailable(NotTrusted);
        }

        Assembly runtime = typeof(LibraryHandle).Assembly;
        string? folder = Path.GetDirectoryName(runtime.Location);
        if (string.IsNullOrEmpty(folder))
        {
            return Unavailable("Publish without the single-file option to use this library.");
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            AssemblyLoadContext context = AssemblyLoadContext.GetLoadContext(runtime)!;
            if (provider && LoadBundled(context, folder, "Agni.Sql", runtime.GetName().Version) is (_, { } dependencyFailure))
            {
                return Unavailable(dependencyFailure);
            }

            (Assembly? assembly, string? failure) = LoadBundled(context, folder, library, runtime.GetName().Version);
            if (assembly is null)
            {
                return Unavailable(failure!);
            }

            Type? start = assembly.GetType(library + ".LibraryStart");
            if (start is not { IsClass: true, IsPublic: true, IsAbstract: false } ||
                !typeof(ILibraryStart).IsAssignableFrom(start) || start.GetConstructor(Type.EmptyTypes) is null ||
                Activator.CreateInstance(start) is not ILibraryStart found)
            {
                return Unavailable($"The library {library} has no part that runs.");
            }

            return await StartAsync(found, settings, cancellationToken).ConfigureAwait(false);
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

    public static Task<LibraryOpening> OpenLinked(ILibraryStart start, string library, params string[] settings) =>
        OpenLinked(start, library, settings, CancellationToken.None);

    public static async Task<LibraryOpening> OpenLinked(ILibraryStart start, string library, IReadOnlyList<string> settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (!IsTrusted(library))
        {
            return Unavailable(NotTrusted);
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Type type = start.GetType();
            AssemblyName linked = type.Assembly.GetName();
            if (type.FullName != library + ".LibraryStart" || linked.Name != library || linked.Version != typeof(LibraryHandle).Assembly.GetName().Version)
            {
                return Unavailable($"The library {library} does not match the name and version required by Agni.Runtime.");
            }

            return await StartAsync(start, settings, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return Unavailable($"The library {library} could not be started.");
        }
    }

    private const string NotTrusted = "The requested library is not trusted.";

    private static bool IsProvider(string library) => library is "Agni.Sqlite" or "Agni.Postgres" or "Agni.SqlServer";

    private static bool IsTrusted(string library) =>
        IsProvider(library) || library is "Agni.Sql" or "Agni.Redis" || TestLibraries.ContainsKey(library);

    private static async Task<LibraryOpening> StartAsync(ILibraryStart start, IReadOnlyList<string> settings, CancellationToken cancellationToken)
    {
        LibraryTests.Scope? test = LibraryTests.Current;
        LibraryOpening opening = await start.Open(settings, test is not null, cancellationToken).ConfigureAwait(false);
        if (!opening.Failed)
        {
            test?.Opened(opening.Handle);
        }

        return opening;
    }

    private static (Assembly? Assembly, string? Failure) LoadBundled(
        AssemblyLoadContext context, string folder, string library, Version? version)
    {
        string path = Path.Combine(folder, library + ".dll");
        if (!File.Exists(path))
        {
            return (null, $"The library {library} is not beside Agni.Runtime.");
        }

        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            return (null, $"The library {library} must be a file beside Agni.Runtime.");
        }

        AssemblyName identity = AssemblyName.GetAssemblyName(path);
        if (identity.Name != library || identity.Version != version)
        {
            return (null, $"The library {library} does not match the name and version required by Agni.Runtime.");
        }

        Assembly assembly = context.LoadFromAssemblyPath(path);
        if (!string.Equals(assembly.Location, path, StringComparison.Ordinal) ||
            assembly.GetName().Name != library || assembly.GetName().Version != identity.Version)
        {
            return (null, $"The library {library} was not loaded from beside Agni.Runtime.");
        }

        return (assembly, null);
    }

    public virtual Task EndTestAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static LibraryOpening Unavailable(string message) => new(null, new LibraryFailure("LibraryMissing", message));

    public abstract Task<LibraryOpening> Begin();

    public abstract Task<LibraryAnswer> Save();

    public abstract Task<LibraryAnswer> Undo();

    public Task<LibraryAnswer> Ask(string name, LibraryCommand command, LibraryValues values, long most) =>
        Ask(name, command, values, most, CancellationToken.None);

    public async Task<LibraryAnswer> Ask(string name, LibraryCommand command, LibraryValues values, long most, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();
        LibraryAnswer answer = await Answer(name, command, values, most, cancellationToken).ConfigureAwait(false);
        if (answer.Failed || WrongRows(answer, command, most) is not { } failure)
        {
            return answer;
        }

        _ = Fail(failure.Kind, failure.Message);
        return new LibraryAnswer { Failure = failure };
    }

    public virtual LibraryHandle Choose(string name, LibraryValues values) => throw new InvalidOperationException($"This library does not offer {name}.");

    public virtual LibraryHandle Fail(string kind, string message) => this;

    protected virtual Task<LibraryAnswer> Answer(string name, LibraryCommand command, LibraryValues values, long most, CancellationToken cancellationToken) =>
        Answer(name, command, values, most);

    protected abstract Task<LibraryAnswer> Answer(string name, LibraryCommand command, LibraryValues values, long most);

    private static LibraryFailure? WrongRows(LibraryAnswer answer, LibraryCommand command, long most)
    {
        if (answer.Count > most)
        {
            return new LibraryFailure("TooManyRows", $"The library gave more than {most} rows.");
        }

        for (int row = 0; row < answer.Rows.Count && command.Columns.Count > 0; row++)
        {
            for (int column = 0; column < command.Columns.Count; column++)
            {
                if (answer.Rows[row].Length != command.Columns.Count || !Fits(answer.Rows[row][column], command.Columns[column]))
                {
                    string name = command.Columns[column].Split(':')[0];
                    return new LibraryFailure("BadRow", $"row {row + 1}, column {name}: the library gave a value that does not fit the field");
                }
            }
        }

        return null;
    }

    private static bool Fits(object? value, string column) => value switch
    {
        null => column.EndsWith('?'),
        long => TypeIs(column, "Int"),
        double => TypeIs(column, "Float"),
        bool => TypeIs(column, "Bool"),
        string => TypeIs(column, "Text"),
        _ => false,
    };

    private static bool TypeIs(string column, string type) => column.AsSpan(column.LastIndexOf(':') + 1).TrimEnd('?').SequenceEqual(type);
}
