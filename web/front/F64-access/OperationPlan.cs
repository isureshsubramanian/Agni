namespace AgniWeb.Front;

internal sealed record FileOperations(string Name, string Upload, string Read, string Remove,
    string Kind, int MaximumBytes, long MaximumPixels, string UploadPath, string ReadPath, string RemovePath);

internal sealed record SavedChange(string Name, Guid Operation, SiteAddress Address, long RetentionMs, int MaximumAnswerBytes, string PreparePath);

internal sealed record OperationPlan(FileOperations[] Files, SavedChange[] Changes, CallPolicy[] Calls)
{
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
    }

    internal bool Valid(ActionRoute[]? routes = null)
    {
        long count = (long)Files.Length + Changes.Length + Calls.Length;
        if (count is <= 0 or > 1000)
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

        if (Files.Length + Changes.Length > 0
            && SiteCheck.Judge(new Site(0, [.. Endpoints().Select(static e => e.Address)], []),
                new Settings { BodyBytes = ServiceMessage.BodyLimit, AnswerBytes = ServiceMessage.BodyLimit }).Count != 0)
        {
            return false;
        }

        return routes is null || !routes.Any(route => route.Actions.Any(action => action is null || names.Contains(action.Name)));
    }

    internal OperationPlan Ordered() => new(
        [.. Files.OrderBy(static f => f.Name, StringComparer.Ordinal)],
        [.. Changes.OrderBy(static c => c.Name, StringComparer.Ordinal)],
        [.. Calls.OrderBy(static c => c.Name, StringComparer.Ordinal)]);
}
