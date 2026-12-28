using Agni.Runtime;

namespace Agni.Drafts;

public sealed class LibraryStart : ILibraryStart
{
    public Task<LibraryOpening> Open(IReadOnlyList<string> settings, bool testing, CancellationToken cancellationToken) => Task.FromResult(new LibraryOpening(new Draft([], null), null));
}

internal sealed class Draft(List<string> lines, Draft? outer, long room = long.MaxValue) : LibraryHandle
{
    private bool _closed;

    public override bool InBlock => outer is not null;

    protected override async Task<LibraryAnswer> Answer(string name, LibraryCommand command, LibraryValues values, long most)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(values);
        await Task.Delay(1).ConfigureAwait(false);
        if (_closed)
        {
            return Failed("Closed", "This block is over.");
        }

        switch (name)
        {
            case "add" when values.Row is ["" or null]:
                return Failed("Empty", "A line cannot be empty.");
            case "add" when values.Row is ["break"]:
                throw new InvalidOperationException("the library broke");
            case "add" or "add_many" when lines.Count + Math.Max(1, values.Rows.Count) > room:
                return Failed("Full", $"There is room for {room} lines only.");
            case "add" when values.Row is [string line]:
                lines.Add(line);
                return Given((long)lines.Count);
            case "add_many":
                lines.AddRange(values.Rows.Select(static row => (string)row[0]!));
                return new LibraryAnswer { Changed = values.Rows.Count };
            case "lines":
                return Found(command, static _ => true);
            case "line_at" when values.Row is [long number]:
                return Found(command, at => at == number - 1);
            case "find" when values.Row is [string part]:
                return Found(command, command.Sent == "starts with $1"
                    ? at => lines[at].StartsWith(part, StringComparison.Ordinal)
                    : at => lines[at].EndsWith(part, StringComparison.Ordinal));
            case "count":
                return Given((long)lines.Count);
            case "last":
                return lines.Count == 0 ? Failed("Empty", "There is no line yet.") : Given(lines[^1]);
            default:
                return Failed("Unknown", "There is no such function.");
        }
    }

    public override Draft Choose(string name, LibraryValues values) =>
        name == "with_room" && values is { Row: [long most] } ? new Draft(lines, outer, most) : throw new InvalidOperationException("There is no such function.");

    public override Task<LibraryOpening> Begin() => Task.FromResult(new LibraryOpening(new Draft([.. lines], this, room), null));

    public override Task<LibraryAnswer> Save()
    {
        if (outer is null || _closed)
        {
            return Task.FromResult(Failed("Closed", "This block is over."));
        }

        _closed = true;
        if (lines.Contains("refuse"))
        {
            return Task.FromResult(Failed("Refused", "This draft cannot be kept."));
        }

        outer.Take(lines);
        return Task.FromResult(new LibraryAnswer());
    }

    public override Task<LibraryAnswer> Undo()
    {
        if (!_closed && outer is not null)
        {
            Console.Error.WriteLine("[drafts: undone]");
        }

        _closed = true;
        return Task.FromResult(new LibraryAnswer());
    }

    private LibraryAnswer Found(LibraryCommand command, Func<int, bool> wanted) => new()
    {
        Rows = [.. Enumerable.Range(0, lines.Count).Where(wanted).Select(at => command.Columns.Select(column => column.Split(':')[0] switch
        {
            "number" => at + 1L,
            "line" => (object?)lines[at],
            _ => null,
        }).ToArray())],
    };

    private static LibraryAnswer Given(object value) => new() { Rows = [[value]] };

    private static LibraryAnswer Failed(string kind, string message) => new() { Failure = new LibraryFailure(kind, message) };

    private void Take(List<string> kept)
    {
        lines.Clear();
        lines.AddRange(kept);
    }
}
