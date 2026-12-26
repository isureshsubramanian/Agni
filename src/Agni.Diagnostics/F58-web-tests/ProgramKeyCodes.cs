namespace Agni.Diagnostics;

public static class ProgramKeyCodes
{
    public static readonly DiagnosticCodeInfo TestProgramWrong = new(
        "AGNI4070", "Program of a web test written wrongly",
        "Another program that calls the service with a key is written shop.program(keys: [StockFeed]): a list, written directly, of cases of the choice the route lines use after 'key'. It takes nothing else.");

    public static readonly DiagnosticCodeInfo TestProgramNeedsAccounts = new(
        "AGNI4071", "Program with a key in a program without accounts",
        "A key belongs to a person who can sign in, so nobody can make one for a program without an 'accounts' line. Use shop.stranger(), or add the accounts line.");

    public static IReadOnlyList<DiagnosticCodeInfo> All { get; } = [TestProgramWrong, TestProgramNeedsAccounts];
}
