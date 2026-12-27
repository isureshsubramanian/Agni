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

    public async Task<LibraryAnswer> Ask(string name, LibraryCommand command, LibraryValues values, long most)
    {
        ArgumentNullException.ThrowIfNull(command);
        LibraryAnswer answer = await Answer(name, command, values, most).ConfigureAwait(false);
        if (answer.Failed || WrongRows(answer, command, most) is not { } failure)
        {
            return answer;
        }

        _ = Fail(failure.Kind, failure.Message);
        return new LibraryAnswer { Failure = failure };
    }

    public virtual LibraryHandle Choose(string name, LibraryValues values) => throw new InvalidOperationException($"This library does not offer {name}.");

    public virtual LibraryHandle Fail(string kind, string message) => this;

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
