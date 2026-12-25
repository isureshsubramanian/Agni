using System.Collections.Immutable;

namespace Agni.Web.Access;

internal sealed record AccessTable(string Name, ImmutableArray<string> Columns, bool ReadOnly = false);
