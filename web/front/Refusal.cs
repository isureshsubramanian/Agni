using AgniWatch;

namespace AgniWeb.Front;

internal sealed record Refusal(int Status, string Sentence, EventKind Kind, string Detail = "", bool CloseConnection = false, int? RetryAfterSeconds = null, string? Allow = null);
