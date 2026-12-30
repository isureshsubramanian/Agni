using System.Diagnostics.Tracing;

namespace Agni.Vault;

[EventSource(Name = "Agni-Vault")]
internal sealed class VaultEvents : EventSource
{
    public static readonly VaultEvents Log = new();

    private VaultEvents()
    {
    }

    [Event(1, Level = EventLevel.Informational)]
    public void CheckCompleted(string outcome, double duration)
    {
        if (IsEnabled())
        {
            WriteEvent(1, outcome, duration);
        }
    }
}
