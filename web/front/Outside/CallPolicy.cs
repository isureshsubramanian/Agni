namespace AgniWeb.Front;

public sealed record CallPolicy(string Name, string Address, string Method, IReadOnlyList<Field> Takes, IReadOnlyList<Field> Gives,
    int MaximumInputBytes, int MaximumOutputBytes, bool HonorsRequestNumber)
{
    public override string ToString() => nameof(CallPolicy);

    internal CallPolicy? Snapshot(CallPolicy reviewed)
    {
        if (Takes is null || Gives is null || reviewed.Takes is null || reviewed.Gives is null
            || Name != reviewed.Name || Address != reviewed.Address || Method != reviewed.Method
            || HonorsRequestNumber != reviewed.HonorsRequestNumber || MaximumInputBytes != reviewed.MaximumInputBytes
            || MaximumOutputBytes != reviewed.MaximumOutputBytes || MaximumOutputBytes is <= 0 or > Frame.Most
            || MaximumInputBytes is < 0 or > Frame.Most || !SiteCheck.IsFieldName(Name)
            || Method is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE")
            || Method == "GET" && (HonorsRequestNumber || MaximumInputBytes != 0 || Takes.Count != 0)
            || Takes.Count != reviewed.Takes.Count || Gives.Count != reviewed.Gives.Count || Gives.Count == 0)
        {
            return null;
        }

        var frozen = this with { Takes = Takes.ToArray(), Gives = Gives.ToArray() };
        SiteAddress shape = new(Method, "/call", SiteAddress.SignedIn, frozen.Takes, frozen.Gives, MaximumInputBytes);
        return frozen.Takes.SequenceEqual(reviewed.Takes) && frozen.Gives.SequenceEqual(reviewed.Gives)
            && SiteCheck.Judge(new Site(0, [shape], []), new Settings()).Count == 0 ? frozen : null;
    }

    internal Uri? Resource()
    {
        if (Address is not { Length: > 0 and <= 2048 }
            || Address.Any(static c => c is <= ' ' or >= '\u007f' or '#' or '\\')
            || !Uri.TryCreate(Address, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || uri.HostNameType != UriHostNameType.Dns
            || uri.IsLoopback || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Port <= 0
            || !uri.Host.Contains('.') || uri.Host.EndsWith('.')
            || uri.AbsoluteUri != Address || !Address.StartsWith("https://" + uri.Authority + "/", StringComparison.Ordinal))
        {
            return null;
        }

        return uri;
    }
}

public sealed record CallLimits(TimeSpan Timeout, int Retries, TimeSpan Delay, int Failures, TimeSpan Pause, int Concurrent)
{
    internal bool Valid => Timeout > TimeSpan.Zero && Timeout <= TimeSpan.FromMinutes(5) && Retries is >= 0 and <= 2
        && Delay >= TimeSpan.Zero && Delay < Timeout && Failures > 0 && Pause > TimeSpan.Zero && Concurrent is > 0 and <= 100;
}

public enum CallState { Unavailable, Complete, Uncertain }

public sealed record CallResult(CallState State, string? Body = null)
{
    public override string ToString() => State.ToString();
}
