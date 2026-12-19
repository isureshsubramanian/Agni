using Agni.Diagnostics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.RangeTypes;

internal sealed record DiagnosticCase(
    string Label,
    string Source,
    DiagnosticCodeInfo? Code = null,
    bool IncludeWarnings = false,
    string? Message = null,
    string? Underlined = null,
    string? Fix = null,
    bool NoFix = false,
    string? AdditionalMessage = null)
{
    public void CheckResult()
    {
        try
        {
            if (Code is null)
            {
                if (IncludeWarnings)
                {
                    Accepted(CheckText(Source));
                }
                else
                {
                    RangeKit.NoErrors(Source);
                }

                return;
            }

            Diagnostic error = IncludeWarnings ? RejectedWith(Source, Code) : RangeKit.OnlyError(Source, Code);
            if (Message is not null)
            {
                Check.Contains(Message, error.Message);
            }

            if (AdditionalMessage is not null)
            {
                Check.Contains(AdditionalMessage, error.Message);
            }

            if (Underlined is not null)
            {
                Check.Equal(Underlined, Agni.Tests.Functions.CheckerKit.Underlined(error), "underlined");
            }

            if (Fix is not null)
            {
                Check.Equal(Fix, error.Fixes.Single().Edits.Single().Replacement, "fix");
                Check.True(!error.Fixes.Single().IsMachineSafe, "the fix changes what the line gives back, so it is not machine-safe");
            }

            if (NoFix)
            {
                Check.True(error.Fixes.Count == 0, "no fix is offered");
            }
        }
        catch (Exception error) when (error is CheckFailedException or InvalidOperationException)
        {
            throw new CheckFailedException(Label + ": " + error.Message, error);
        }
    }
}
