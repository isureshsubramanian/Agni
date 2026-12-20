namespace Agni.Lock;

public sealed class RecordedModelConnection : IModelConnection
{
    private const string DefaultName = "recorded";

    private readonly System.Threading.Lock _gate = new();

    private readonly List<ModelRequest> _requests = [];

    private readonly Queue<string>? _replies;

    private readonly Func<ModelRequest, CancellationToken, Task<string>>? _responder;

    public RecordedModelConnection(IEnumerable<string> replies)
        : this(DefaultName, replies)
    {
    }

    public RecordedModelConnection(string name, params string[] replies)
        : this(name, (IEnumerable<string>)replies)
    {
    }

    public RecordedModelConnection(string name, IEnumerable<string> replies)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(replies);

        string trimmedName = name.Trim();
        if (trimmedName.Length == 0)
        {
            throw new ArgumentException("The connection name cannot be empty.", nameof(name));
        }

        Name = trimmedName;
        _replies = new Queue<string>();
        foreach (string reply in replies)
        {
            if (reply is null)
            {
                throw new ArgumentException("A recorded reply cannot be null.", nameof(replies));
            }

            _replies.Enqueue(reply);
        }
    }

    public RecordedModelConnection(string name, Func<ModelRequest, string> responder)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(responder);

        string trimmedName = name.Trim();
        if (trimmedName.Length == 0)
        {
            throw new ArgumentException("The connection name cannot be empty.", nameof(name));
        }

        Name = trimmedName;
        _responder = (request, _) => Task.FromResult(responder(request));
    }

    public RecordedModelConnection(
        string name,
        Func<ModelRequest, CancellationToken, Task<string>> responder)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(responder);

        string trimmedName = name.Trim();
        if (trimmedName.Length == 0)
        {
            throw new ArgumentException("The connection name cannot be empty.", nameof(name));
        }

        Name = trimmedName;
        _responder = responder;
    }

    public string Name { get; }

    public IReadOnlyList<ModelRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    public Task<string> AskAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (_responder is not null)
        {
            lock (_gate)
            {
                _requests.Add(request);
            }

            return _responder(request, cancellationToken);
        }

        string reply;
        lock (_gate)
        {
            _requests.Add(request);
            if (_replies is null || _replies.Count == 0)
            {
                throw new ModelConnectionException($"Model connection '{Name}' has no recorded reply left.");
            }

            reply = _replies.Dequeue();
        }

        return Task.FromResult(reply);
    }
}
