using System.Diagnostics.CodeAnalysis;

namespace Agni.Runtime;

public static class SettingsSteps
{
    public const string InWebTest = "a route read the machine's settings in a test; a test never sees them. Give the settings record to 'serve' in main and to 'test_server', and take it as a parameter of the route";

    public static string Value(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (AgniDatabase.ForTests && CurrentAsker.Now is not null)
        {
            throw new InvalidOperationException(InWebTest);
        }

        return Environment.GetEnvironmentVariable(name) ?? string.Empty;
    }

    public static string Problem(string value, string kind)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(kind);
        if (value.Length == 0)
        {
            return SettingsKinds.Missing;
        }

        if (value.Any(static letter => letter is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029'))
        {
            return "it holds a line break";
        }

        if (value.Contains('\0', StringComparison.Ordinal))
        {
            return "it holds a null character";
        }

        bool fits = kind switch
        {
            SettingsKinds.Text or SettingsKinds.Secret => true,
            SettingsKinds.Whole => SettingsNumbers.TryWhole(value, out _),
            SettingsKinds.Real => SettingsNumbers.TryReal(value, out _),
            SettingsKinds.Bool => value is "true" or "false",
            SettingsKinds.Byte => SettingsNumbers.TryWhole(value, out long small) && small is >= 0 and <= byte.MaxValue,
            _ when kind.StartsWith(SettingsKinds.ChoicePrefix, StringComparison.Ordinal) => SettingsKinds.Cases(kind).Contains(value, StringComparer.Ordinal),
            _ => WebValueChecks.Fits(value, kind),
        };
        return fits ? string.Empty : Wrong(kind, value);
    }

    public static long ReadWhole(string value) => SettingsNumbers.TryWhole(value, out long whole) ? whole : 0;

    public static double ReadReal(string value) => SettingsNumbers.TryReal(value, out double real) ? real : 0;

    public static bool ReadBool(string value) => string.Equals(value, "true", StringComparison.Ordinal);

    public static byte ReadByte(string value) => SettingsNumbers.TryWhole(value, out long whole) && whole is >= 0 and <= byte.MaxValue ? (byte)whole : (byte)0;

    public static long ReadCase(string value, string kind)
    {
        int found = SettingsKinds.Cases(kind).ToList().IndexOf(value);
        return found < 0 ? 0 : found;
    }

    [DoesNotReturn]
    public static void Stop(string report, SourceLocation location) => ProgramStop.Stop(StopKind.SettingsWrong, location, report);

    private static string Wrong(string kind, string value) => kind switch
    {
        SettingsKinds.Whole when SettingsNumbers.IsPlainWhole(value) => "it is too large for an Int",
        SettingsKinds.Byte when SettingsNumbers.IsPlainWhole(value) => "it is not from 0 to 255",
        SettingsKinds.Whole or SettingsKinds.Byte => "it is not a whole number written plainly, without spaces, '+', leading zeros or '_'",
        SettingsKinds.Real => "it is not a number written fully, as in 2.5 or -0.25, without spaces or '_'",
        SettingsKinds.Bool => "it is not exactly true or false",
        _ when kind.StartsWith(SettingsKinds.ChoicePrefix, StringComparison.Ordinal) => "it is none of them",
        _ => "it does not have that form",
    };
}
