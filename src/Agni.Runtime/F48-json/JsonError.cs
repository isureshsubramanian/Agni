namespace Agni.Runtime;

public sealed class JsonError : IAgniData, IAgniDataMetadata<JsonError>
{
    public JsonError(string kind, AgniList<JsonProblem> problems)
    {
        Kind = kind;
        Problems = problems;
    }

    public string Kind { get; }

    public AgniList<JsonProblem> Problems { get; }
}

public sealed class JsonProblem : IAgniData, IAgniDataMetadata<JsonProblem>
{
    public JsonProblem(string place, string message)
    {
        Place = place;
        Message = message;
    }

    public string Place { get; }

    public string Message { get; }
}
