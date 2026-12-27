using Agni.Runtime;

namespace Agni.Drafts;

public sealed class LibraryStart : ILibraryStart
{
    public Task<LibraryOpening> Open(IReadOnlyList<string> settings, bool testing, CancellationToken cancellationToken) => Task.FromResult(new LibraryOpening(new Draft([], null), null));
}

internal sealed class Draft(List<string> lines, Draft? outer) : LibraryHandle
{
    private bool _closed;

    public override bool InBlock => outer is not null;

    public override async Task<LibraryAnswer> Ask(string name, LibraryValues values)
    {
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
            case "add" when values.Row is [string line]:
                lines.Add(line);
                return Given((long)lines.Count);
            case "count":
                return Given((long)lines.Count);
            case "last":
                return lines.Count == 0 ? Failed("Empty", "There is no line yet.") : Given(lines[^1]);
            default:
                return Failed("Unknown", "There is no such function.");
        }
    }

    public override Task<LibraryOpening> Begin() => Task.FromResult(new LibraryOpening(new Draft([.. lines], this), null));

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

    private static LibraryAnswer Given(object value) => new() { Rows = [[value]] };

    private static LibraryAnswer Failed(string kind, string message) => new() { Failure = new LibraryFailure(kind, message) };

    private void Take(List<string> kept)
    {
        lines.Clear();
        lines.AddRange(kept);
    }
}
