namespace AgniWeb.Front;

internal readonly record struct ReservedBytes(long Reserved, long StoredBefore, long Limit)
{
    internal static ReservedBytes? TryReserve(long stored, long requested, long limit)
    {
        var candidate = new ReservedBytes(requested, stored, limit);
        return candidate.IsValid() ? candidate : null;
    }

    internal long? ReleaseAfter(long actual)
    {
        if (!IsValid() || actual < 0 || actual > Reserved)
        {
            return null;
        }

        return Reserved - actual;
    }

    private bool IsValid() => UploadCapacity.TotalIfWithinLimit(StoredBefore, Reserved, Limit) is not null;
}
