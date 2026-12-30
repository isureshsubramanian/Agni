using System.Text.Json.Serialization;

namespace AgniWeb.Front;

internal sealed record CallRoute(SiteAddress Address, string[] Calls);

internal sealed record FileOperations(string Name, string Upload, string Read, string Remove,
    string Kind, int MaximumBytes, long MaximumPixels, string UploadPath, string ReadPath, string RemovePath);

internal sealed record SavedChange(string Name, Guid Operation, SiteAddress Address, long RetentionMs, int MaximumAnswerBytes, string PreparePath);

internal sealed record OperationPlan(FileOperations[] Files, SavedChange[] Changes, CallPolicy[] Calls)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CallRoute[]? CallRoutes { get; init; }

    internal IEnumerable<ServiceRoute> Endpoints()
    {
        foreach (var file in Files)
        {
            yield return new(file.Name, ServiceVerb.Upload, new("POST", file.UploadPath, SiteAddress.SignedIn, [],
                [new("file_id", Field.TextKind, 32, 32, true)], file.MaximumBytes), 32);
            yield return new(file.Name, ServiceVerb.Read,
                new("GET", file.ReadPath, SiteAddress.SignedIn, [], [], 0), file.MaximumBytes);
            yield return new(file.Name, ServiceVerb.Remove,
                new("DELETE", file.RemovePath, SiteAddress.SignedIn, [], [], 0), 0);
        }

        foreach (var change in Changes)
        {
            yield return new(change.Name, ServiceVerb.Prepare, new("POST", change.PreparePath, SiteAddress.SignedIn, [],
                [new("request_number", Field.TextKind, 1, ServiceMessage.NumberLimit, true)], 0), ServiceMessage.NumberLimit);
            yield return new(change.Name, ServiceVerb.Submit, change.Address, change.MaximumAnswerBytes);
        }

        foreach (var route in CallRoutes ?? [])
        {
            yield return new(route.Address.Name, ServiceVerb.Call, route.Address, ServiceMessage.BodyLimit);
        }
    }

    internal bool Valid(ActionRoute[]? routes = null)
    {
        long count = (long)Files.Length + Changes.Length + Calls.Length;
        if (count is <= 0 or > 1000 || CallRoutes is { Length: > 1000 })
        {
            return false;
        }

        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        HashSet<Guid> identities = [];
        foreach (var file in Files)
        {
            if (file is null || !SiteCheck.IsFieldName(file.Name) || !names.Add(file.Name)
                || !SiteCheck.IsFieldName(file.Upload) || !SiteCheck.IsFieldName(file.Read) || !SiteCheck.IsFieldName(file.Remove)
                || file.MaximumBytes is <= 0 or > ServiceMessage.BodyLimit || file.MaximumPixels <= 0
                || !Enum.TryParse(file.Kind, out FileKind kind) || !Enum.IsDefined(kind)
                || kind == FileKind.Unknown || kind.ToString() != file.Kind)
            {
                return false;
            }
        }

        foreach (var change in Changes)
        {
            if (change is null || !SiteCheck.IsFieldName(change.Name) || !names.Add(change.Name)
                || change.Operation == Guid.Empty || !identities.Add(change.Operation)
                || change.RetentionMs <= 0 || change.RetentionMs > TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMillisecond
                || change.MaximumAnswerBytes is < 0 or > ServiceMessage.BodyLimit || change.Address.MostBytes > ServiceMessage.BodyLimit
                || change.Address.Method is not ("POST" or "PATCH" or "PUT" or "DELETE")
                || change.Address.Access != SiteAddress.SignedIn || change.Address.Gives.Count > 0 && change.MaximumAnswerBytes == 0)
            {
                return false;
            }
        }

        foreach (var call in Calls)
        {
            if (call is null || !names.Add(call.Name) || call.Resource() is null || call.Snapshot(call) is null)
            {
                return false;
            }
        }

        if (CallRoutes is { Length: > 0 } && !ValidCallRoutes(CallRoutes))
        {
            return false;
        }

        if (Files.Length + Changes.Length + (CallRoutes?.Length ?? 0) > 0
            && SiteCheck.Judge(new Site(0, [.. Endpoints().Select(static e => e.Address)], []),
                new Settings { BodyBytes = ServiceMessage.BodyLimit, AnswerBytes = ServiceMessage.BodyLimit }).Count != 0)
        {
            return false;
        }

        return routes is null || !routes.Any(route => route.Actions.Any(action => action is null || names.Contains(action.Name)));
    }

    private bool ValidCallRoutes(CallRoute[] routes)
    {
        var known = Calls.ToDictionary(static call => call.Name, StringComparer.Ordinal);
        foreach (var route in routes)
        {
            if (route is null || route.Address.Access != SiteAddress.SignedIn || route.Address.Name.Length > ServiceMessage.RouteLimit
                || route.Calls.Length == 0 || route.Calls.Length > Calls.Length)
            {
                return false;
            }

            HashSet<string> selected = new(StringComparer.Ordinal);
            foreach (string name in route.Calls)
            {
                if (name is null || !selected.Add(name) || !known.TryGetValue(name, out var call)
                    || route.Address.Method != call.Method || route.Address.MostBytes > call.MaximumInputBytes
                    || !route.Address.Takes.SequenceEqual(call.Takes) || !route.Address.Gives.SequenceEqual(call.Gives))
                {
                    return false;
                }
            }
        }

        return true;
    }

    internal OperationPlan Ordered() => new(
        [.. Files.OrderBy(static f => f.Name, StringComparer.Ordinal)],
        [.. Changes.OrderBy(static c => c.Name, StringComparer.Ordinal)],
        [.. Calls.OrderBy(static c => c.Name, StringComparer.Ordinal)])
    {
        CallRoutes = CallRoutes is { Length: > 0 }
            ? [.. CallRoutes.OrderBy(static r => r.Address.Name, StringComparer.Ordinal)
                .Select(static r => r with { Calls = [.. r.Calls.Order(StringComparer.Ordinal)] })]
            : null,
    };
}
