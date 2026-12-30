namespace AgniWeb.Front;

internal static class UploadCapacity
{
    internal static long? TotalIfWithinLimit(long stored, long added, long maximum)
    {
        if (stored < 0 || added < 0 || maximum < stored || added > maximum - stored)
        {
            return null;
        }

        return stored + added;
    }
}
