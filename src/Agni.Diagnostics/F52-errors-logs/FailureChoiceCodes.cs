namespace Agni.Diagnostics;

public static class FailureChoiceCodes
{
    public static readonly DiagnosticCodeInfo ChoiceFromField = new(
        "AGNI3900", "Failure conversion needs a matching field",
        "A case marked 'from X' needs exactly one field of type X.");

    public static readonly DiagnosticCodeInfo ChoiceFromTwice = new(
        "AGNI3901", "Failure conversion is ambiguous",
        "A choice may have only one 'from' case for a given failure type.");

    public static readonly DiagnosticCodeInfo ChoiceFromSelf = new(
        "AGNI3902", "Failure conversion uses its own choice",
        "A 'from' case cannot take the choice itself as its failure type.");

    public static readonly DiagnosticCodeInfo ChoiceStatusNeedsWeb = new(
        "AGNI3903", "Choice status needs a web project",
        "Choice statuses are available in projects with a [web] section in agni.toml.");

    public static readonly DiagnosticCodeInfo ChoiceStatusNumber = new(
        "AGNI3904", "Choice status number is invalid",
        "Write a whole status number from 400 to 599, excluding 401 and 403.");

    public static readonly DiagnosticCodeInfo ChoiceStatusText = new(
        "AGNI3905", "Choice status text is invalid",
        "Write a fixed status text of 1 to 200 characters without line breaks or inserted values.");

    public static readonly DiagnosticCodeInfo ChoiceStatusMissing = new(
        "AGNI3906", "Choice case is missing a status",
        "Give every case of the choice a status or remove all its statuses.");
}
