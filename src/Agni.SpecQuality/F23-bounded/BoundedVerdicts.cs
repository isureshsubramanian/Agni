using System.Globalization;

namespace Agni.SpecQuality;

public static class BoundedVerdicts
{
    public static bool IsLower(Verdict now, int? nowBound, Verdict before, int? beforeBound) =>
        now < before
        || (now == Verdict.Bounded && before == Verdict.Bounded && (nowBound ?? 0) < (beforeBound ?? 0));

    public static string Name(Verdict verdict, int? bound) =>
        verdict == Verdict.Bounded && bound is { } n
            ? Verdicts.Name(verdict) + " up to " + n.ToString(CultureInfo.InvariantCulture)
            : Verdicts.Name(verdict);
}
