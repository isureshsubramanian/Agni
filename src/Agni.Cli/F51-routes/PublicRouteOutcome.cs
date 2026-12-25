using Agni.Lock;

namespace Agni.Cli;

internal sealed record PublicRouteOutcome(IReadOnlyList<OpenApproval> Approved, IReadOnlyList<string> Changes, string? Refusal);
