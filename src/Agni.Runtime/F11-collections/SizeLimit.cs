using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Agni.Runtime;

public static class SizeLimit
{
    public const int LargestCollection = 2_147_483_587;

    public const int LargestText = 1_073_741_791;

    private const string MappedRoot = "/_/";

    public static int Grown(int length) => (int)Math.Min(Math.Max(4L, length * 2L), LargestCollection);

    public static string Details(string kind, string unit, long limit) =>
        "a " + kind + " would grow past " + limit.ToString("N0", CultureInfo.InvariantCulture) + " " + unit + ", the largest " + kind + " Agni can hold";

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void TooLarge(string kind, string unit, long limit) =>
        ProgramStop.Stop(StopKind.TooLarge, Caller(), Details(kind, unit, limit));

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void TooLarge(string kind, string unit, long limit, SourceLocation location) =>
        ProgramStop.Stop(StopKind.TooLarge,
            location.File is null ? Caller() : location,
            Details(kind, unit, limit));

    public static string Concat(string first, string second) => Concat(first, second, default);

    public static string Concat(string first, string second, SourceLocation location) =>
        ConcatAt(first, second, LegacyLocation(location));

    public static string ConcatAt(string first, string second, SourceLocation location)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        if ((long)first.Length + second.Length > LargestText)
        {
            TooLarge("text", "UTF-16 code units", LargestText, location);
        }

        return string.Concat(first, second);
    }

    internal static SourceLocation LegacyLocation(SourceLocation location) =>
        RuntimeFeature.IsDynamicCodeSupported ? default : location;

    internal static SourceLocation Caller()
    {
        if (RuntimeFeature.IsDynamicCodeSupported && AgniFrame() is { } location)
        {
            return location;
        }

        return new SourceLocation("the running program", 0, 0);
    }

    private static SourceLocation? AgniFrame()
    {
        foreach (StackFrame frame in new StackTrace(true).GetFrames())
        {
            string? file = frame.GetFileName();
            if (file is not null && file.EndsWith(".agni", StringComparison.Ordinal) && frame.GetFileLineNumber() > 0)
            {
                string name = file.StartsWith(MappedRoot, StringComparison.Ordinal) ? file[MappedRoot.Length..] : Path.GetFileName(file);
                return new SourceLocation(name, frame.GetFileLineNumber(), frame.GetFileColumnNumber());
            }
        }

        return null;
    }
}
