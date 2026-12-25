using System.Collections.Immutable;

namespace Agni.Web.Access;

internal sealed record ResetWindow(ImmutableArray<DateTimeOffset> Issued);
