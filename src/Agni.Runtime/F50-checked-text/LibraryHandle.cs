using System.Reflection;

namespace Agni.Runtime;

public interface ILibraryStart
{
    Task<DatabaseOpening> Open();
}

public abstract class LibraryHandle
{
    public virtual bool InTransaction => false;

    public static Task<DatabaseOpening> OpenLibrary(string library)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(library);
        string path = Path.Combine(AppContext.BaseDirectory, library + ".dll");
        if (!File.Exists(path))
        {
            return Task.FromResult(new DatabaseOpening(null, new DatabaseFailure("LibraryMissing", $"The library {library} is not beside the program.")));
        }

        Type? start = Assembly.LoadFrom(path).GetType(library + ".LibraryStart");
        return start is not null && Activator.CreateInstance(start) is ILibraryStart found
            ? found.Open()
            : Task.FromResult(new DatabaseOpening(null, new DatabaseFailure("LibraryMissing", $"The library {library} has no part that runs.")));
    }

    public abstract Task<DatabaseOpening> Begin();

    public abstract Task<DatabaseAnswer> Save();

    public abstract Task<DatabaseAnswer> Undo();

    public virtual Task<DatabaseAnswer> Ask(string name, DatabaseValues values) => throw Unknown(name);

    public virtual Task<DatabaseAnswer> Read(DatabaseCommand command, DatabaseValues values, long most) => throw Unknown(nameof(Read));

    public virtual Task<DatabaseAnswer> Change(DatabaseCommand command, DatabaseValues values, long most) => throw Unknown(nameof(Change));

    public virtual Task<DatabaseAnswer> ChangeRead(DatabaseCommand command, DatabaseValues values, long most) => throw Unknown(nameof(ChangeRead));

    public virtual Task<DatabaseAnswer> ChangeMany(DatabaseCommand command, DatabaseValues rows, long most) => throw Unknown(nameof(ChangeMany));

    public virtual LibraryHandle ForUser(string user) => throw Unknown(nameof(ForUser));

    public virtual LibraryHandle WithLimit(long seconds) => throw Unknown(nameof(WithLimit));

    public virtual LibraryHandle Fail(string kind, string message) => this;

    private static InvalidOperationException Unknown(string name) => new($"This library does not offer {name}.");
}
