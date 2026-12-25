using Agni.Core;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Web.Tests.Values;

internal static class SettingsKit
{
    public static readonly string[] Names =
        ["WSX_RATES_KEY", "WSX_MAIL_SENDER", "WSX_PORT", "WSX_RATIO", "WSX_SMALL", "WSX_TITLE", "WSX_DEBUG", "WSX_SIZE", "WSX_DAY"];

    public static readonly string[] Good = ["hunter2", "shop@example.com", "8080", "0.5", "7", "Tea shop", "", "Large", "2026-12-25"];

    public static string[] With(params (int Index, string Value)[] changes)
    {
        string[] values = [.. Good];
        foreach ((int index, string value) in changes)
        {
            values[index] = value;
        }

        return values;
    }

    public static void Put(string[] values)
    {
        for (int i = 0; i < Names.Length; i++)
        {
            Environment.SetEnvironmentVariable(Names[i], values[i].Length == 0 ? null : values[i]);
        }
    }

    public static void Clear() => Put([.. Names.Select(static _ => string.Empty)]);

    public static CoreProgram Lowered(string source)
    {
        CheckedFile file = Checker.Check(Parser.Parse(new Agni.Diagnostics.SourceFile("settings.agni", source)), null, null);
        Check.True(!file.HasErrors, Agni.Diagnostics.DiagnosticText.Format(file.AllDiagnostics));
        return CoreLowering.Lower(file);
    }

    public static async Task<object?> Interpreted(CoreProgram program, string function, CancellationToken cancellationToken)
    {
        CoreRunResult run = await CoreInterpreter.CallAsync(program, function, [], TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
        return run.StopMessage ?? run.Value;
    }
}
