using System.Globalization;

namespace Agni.Runtime;

public static class FileAccessChecks
{
    public const string InTests = "a test does not touch the files folder; files.keep and files.remove run only in the served program, so test the parts around them with plain values";

    public const string ShownNameField = "shown_name";

    public const string UploadNumberField = "$upload";

    public const long Kept = 0;

    public const long TooLarge = 1;

    public const long WrongKind = 2;

    public const long NotStored = 3;

    public static string? Refusal() => AgniDatabase.ForTests ? InTests : null;

    public static string Answer(long kind, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return kind is < Kept or > NotStored
            ? throw new ArgumentOutOfRangeException(nameof(kind), kind, "This is not a kind of keep answer.")
            : kind.ToString(CultureInfo.InvariantCulture) + (kind == Kept ? path : string.Empty);
    }
}
