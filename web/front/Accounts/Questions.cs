using System.Buffers.Text;
using System.Security.Cryptography;

namespace AgniWeb.Front;

internal sealed record QuestionState(string Purpose, string State, long Person, byte[]? Invitation, StoredPasskey? Proof = null,
    long Device = 0, StoredPasskey? Confirmation = null, byte[]? Session = null, string? SecondFor = null,
    SignInBrake.Browser? Browser = null)
{
    public override string ToString() => nameof(QuestionState);
}

internal sealed class Questions(TimeProvider clock, int capacity)
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, (QuestionState State, long Start)> entries = new(StringComparer.Ordinal);
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    internal string? Issue(QuestionState question)
    {
        string handle = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        lock (gate)
        {
            long now = clock.GetTimestamp();
            if (entries.Count >= capacity)
            {
                foreach (var (key, entry) in entries)
                {
                    if (clock.GetElapsedTime(entry.Start, now) >= Lifetime)
                    {
                        entries.Remove(key);
                    }
                }
            }

            return entries.Count < capacity && entries.TryAdd(handle, (question, now)) ? handle : null;
        }
    }

    internal QuestionState? Take(string? handle, string purpose)
    {
        lock (gate)
        {
            return handle is { Length: 43 } && entries.Remove(handle, out var entry)
                && clock.GetElapsedTime(entry.Start) < Lifetime && entry.State.Purpose == purpose ? entry.State : null;
        }
    }
}
