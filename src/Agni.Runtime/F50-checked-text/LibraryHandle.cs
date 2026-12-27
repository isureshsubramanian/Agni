using System.Reflection;

namespace Agni.Runtime;

public interface ILibraryStart
{
    Task<LibraryOpening> Open();
}

public abstract class LibraryHandle
{
    public virtual bool InBlock => false;

    public static Task<LibraryOpening> OpenLibrary(string library)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(library);
        string path = Path.Combine(AppContext.BaseDirectory, library + ".dll");
        if (!File.Exists(path))
        {
            return Task.FromResult(new LibraryOpening(null, new LibraryFailure("LibraryMissing", $"The library {library} is not beside the program.")));
        }

        Type? start = Assembly.LoadFrom(path).GetType(library + ".LibraryStart");
        return start is not null && Activator.CreateInstance(start) is ILibraryStart found
            ? found.Open()
            : Task.FromResult(new LibraryOpening(null, new LibraryFailure("LibraryMissing", $"The library {library} has no part that runs.")));
    }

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
