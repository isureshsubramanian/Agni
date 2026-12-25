using Agni.Core;
using Agni.Runtime;
using Agni.TestRunner;

namespace Agni.Web.Tests.Values;

internal static class SettingsRunTests
{
    private const string Port = "WSX_PORT: wanted a Port, a whole number such as 42 that must be from 1 to 65535; ";

    private static readonly string Settings = CheckedValuesKit.Sample("settings");

    [Test]
    private static async Task Compiled_and_interpreted_programs_read_each_setting_strictly(CancellationToken cancellationToken)
    {
        using ValueProgram code = await ValueProgram.Compile("settings_run", Settings, cancellationToken).ConfigureAwait(false);
        CoreProgram program = SettingsKit.Lowered(Settings);
        (string[] Values, string Expected)[] rows =
        [
            (SettingsKit.Good, "shop@example.com 8080 0.5 7 Tea shop None Some(Large) Some(\"2026-12-25\") true"),
            (SettingsKit.With((6, "true"), (7, ""), (8, "")), "shop@example.com 8080 0.5 7 Tea shop Some(true) None None true"),
            (SettingsKit.With((2, "1"), (3, "-2.5e3"), (4, "255"), (6, "false")), "shop@example.com 1 -2500.0 255 Tea shop Some(false) Some(Large) Some(\"2026-12-25\") true"),
            (SettingsKit.With((2, "65535"), (3, "0"), (4, "0")), "shop@example.com 65535 0.0 0 Tea shop None Some(Large) Some(\"2026-12-25\") true"),
            (SettingsKit.With((2, "0")), Port + "it breaks that rule"),
            (SettingsKit.With((2, "65536")), Port + "it breaks that rule"),
            (SettingsKit.With((2, " 8080")), Port + "it is not a whole number written plainly, without spaces, '+', leading zeros or '_'"),
            (SettingsKit.With((2, "+8080")), Port + "it is not a whole number written plainly, without spaces, '+', leading zeros or '_'"),
            (SettingsKit.With((2, "08080")), Port + "it is not a whole number written plainly, without spaces, '+', leading zeros or '_'"),
            (SettingsKit.With((2, "8_080")), Port + "it is not a whole number written plainly, without spaces, '+', leading zeros or '_'"),
            (SettingsKit.With((2, "99999999999999999999")), Port + "it is too large for an Int"),
            (SettingsKit.With((3, ".5")), "WSX_RATIO: wanted a number such as 2.5; it is not a number written fully, as in 2.5 or -0.25, without spaces or '_'"),
            (SettingsKit.With((3, "1e999")), "WSX_RATIO: wanted a number such as 2.5; it is not a number written fully, as in 2.5 or -0.25, without spaces or '_'"),
            (SettingsKit.With((3, "NaN")), "WSX_RATIO: wanted a number such as 2.5; it is not a number written fully, as in 2.5 or -0.25, without spaces or '_'"),
            (SettingsKit.With((4, "256")), "WSX_SMALL: wanted a whole number from 0 to 255; it is not from 0 to 255"),
            (SettingsKit.With((6, "True")), "WSX_DEBUG: wanted true or false; it is not exactly true or false"),
            (SettingsKit.With((6, "1")), "WSX_DEBUG: wanted true or false; it is not exactly true or false"),
            (SettingsKit.With((7, "large")), "WSX_SIZE: wanted a Size, one of Small, Large; it is none of them"),
            (SettingsKit.With((8, "2027-02-29")), "WSX_DAY: wanted a Date, a real day written as YYYY-MM-DD, such as 2026-12-25; it does not have that form"),
            (SettingsKit.With((1, "shop")), "WSX_MAIL_SENDER: wanted an Email, an email address such as name@example.com; it does not have that form"),
            (SettingsKit.With((5, "Tea\nshop")), "WSX_TITLE: wanted a text; it holds a line break"),
            (SettingsKit.With((0, "")), "WSX_RATES_KEY: wanted a Secret; it is missing"),
        ];
        try
        {
            foreach ((string[] values, string expected) in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SettingsKit.Put(values);
                string row = string.Join("|", values);
                Check.Equal(expected, code.Call("shop"), "compiled " + row);
                Check.Equal(expected, await SettingsKit.Interpreted(program, "shop", cancellationToken).ConfigureAwait(false), "interpreted " + row);
            }
        }
        finally
        {
            SettingsKit.Clear();
        }

        (string Value, string Kind, string Expected)[] direct =
        [
            ("hunter\0", SettingsKinds.Secret, "it holds a null character"),
            ("a\u2028b", SettingsKinds.Text, "it holds a line break"),
            ("-0", SettingsKinds.Whole, "it is not a whole number written plainly, without spaces, '+', leading zeros or '_'"),
            ("-9223372036854775808", SettingsKinds.Whole, ""),
            ("1.", SettingsKinds.Real, "it is not a number written fully, as in 2.5 or -0.25, without spaces or '_'"),
            ("-0.25", SettingsKinds.Real, ""),
        ];
        foreach ((string value, string kind, string expected) in direct)
        {
            Check.Equal(expected, SettingsSteps.Problem(value, kind), kind + " " + value);
        }
    }

    [Test]
    private static async Task Every_wrong_setting_is_reported_in_record_order_without_its_value(CancellationToken cancellationToken)
    {
        using ValueProgram code = await ValueProgram.Compile("settings_report", Settings, cancellationToken).ConfigureAwait(false);
        CoreProgram program = SettingsKit.Lowered(Settings);
        const string Password = "hunter2-very-secret";
        (string[] Values, string[] Names)[] rows =
        [
            ([.. SettingsKit.Names.Select(static _ => string.Empty)], ["WSX_RATES_KEY", "WSX_MAIL_SENDER", "WSX_PORT", "WSX_RATIO", "WSX_SMALL", "WSX_TITLE"]),
            (SettingsKit.With((1, Password), (2, Password), (3, Password), (4, Password), (6, Password), (7, Password), (8, Password)),
                ["WSX_MAIL_SENDER", "WSX_PORT", "WSX_RATIO", "WSX_SMALL", "WSX_DEBUG", "WSX_SIZE", "WSX_DAY"]),
            (SettingsKit.With((0, ""), (8, "25-12-2026")), ["WSX_RATES_KEY", "WSX_DAY"]),
        ];
        try
        {
            foreach ((string[] values, string[] names) in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SettingsKit.Put(values);
                string report = (string)code.Call("shop")!;
                string[] lines = report.Split('\n');
                Check.Equal(string.Join(" ", names), string.Join(" ", lines.Select(static line => line[..line.IndexOf(':', StringComparison.Ordinal)])), report);
                Check.DoesNotContain(Password, report);
                Check.Equal(report, await SettingsKit.Interpreted(program, "shop", cancellationToken).ConfigureAwait(false), "interpreted");
                Check.Equal(lines.Length, code.Call("shop_lines") is AgniList<string> list ? (int)list.Length : -1, "the lines as a list");
                ContainedStop? stopped = await ContainedWork.Run(() =>
                {
                    code.Call("strict_port");
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
                string expected = ProgramStop.Prefix + SettingsReport.Heading + " at settings_report.agni:";
                string message = stopped?.Message ?? "the program went on";
                Check.Contains(expected, message);
                Check.Contains(string.Concat(lines.Select(static line => "\n" + SettingsReport.Indent + line)) + "\n", message);
                Check.DoesNotContain(Password, message);
                string interpreted = (string)(await SettingsKit.Interpreted(program, "strict_port", cancellationToken).ConfigureAwait(false))!;
                Check.Contains(string.Concat(lines.Select(static line => "\n" + SettingsReport.Indent + line)), interpreted);
                Check.Contains("Err(", (string)ValueText.Of(code.Call("passed_on")!, new SourceLocation("x", 1, 1)));
            }
        }
        finally
        {
            SettingsKit.Clear();
        }
    }
}
