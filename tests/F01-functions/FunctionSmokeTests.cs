using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class FunctionSmokeTests
{
    [Test(Smoke = true)]
    private static Task Lexer_smoke_rows(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Tokens and text", Lexer_tokens_and_text),
                ("Line boundaries and samples", Lexer_line_boundaries_and_samples),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Lexer_tokens_and_text(CancellationToken cancellationToken)
    {
        await LexerTokenTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await LexerTextTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await RulesLexerTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task Lexer_line_boundaries_and_samples(CancellationToken cancellationToken)
    {
        await LexerLineTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await LexerSampleTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
    }

    [Test(Smoke = true)]
    private static async Task Parser_syntax_and_samples(CancellationToken cancellationToken)
    {
        await ParserExpressionTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await ParserStatementTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await ParserSampleTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await RulesParserTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
    }

    [Test(Smoke = true)]
    private static async Task Parser_recovery(CancellationToken cancellationToken)
    {
        await ParserRecoveryTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await RecoveryTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
    }

    [Test(Smoke = true)]
    private static async Task Checker_acceptance_and_diagnostics(CancellationToken cancellationToken)
    {
        await CheckerAcceptTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await CheckerRejectTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await CascadeTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await RulesCheckerTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
    }

    [Test(Smoke = true)]
    private static async Task Checker_names_and_bytes(CancellationToken cancellationToken)
    {
        await NamingRuleTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await NamingUnderscoreTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await ByteLiteralTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
    }

    [Test(Smoke = true)]
    private static async Task Checker_nothing_and_branch_exits(CancellationToken cancellationToken)
    {
        await BehaviourCheckerTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await Owner171NothingTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await CrashTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
    }

    [Test(Smoke = true)]
    private static async Task Interpreter_lowering_and_text_order(CancellationToken cancellationToken)
    {
        await CoreLoweringTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await CoreInterpreterTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await CompareTextTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
    }

    [Test(Smoke = true)]
    private static Task Compiler_execution_smoke_rows(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Program output", Compiled_program_output),
                ("Stops and interpreter parity", Compiled_stops_and_interpreter_parity),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Compiled_program_output(CancellationToken cancellationToken)
    {
        await CodeGenRunTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task Compiled_stops_and_interpreter_parity(CancellationToken cancellationToken)
    {
        await CodeGenStopTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await BehaviourRunTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
    }

    [Test(Smoke = true)]
    private static async Task Emitted_programs_and_debug_files(CancellationToken cancellationToken)
    {
        await RunProgramTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await CodeGenOutputTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
        await WrittenFileTests.CheckSmokeRowsAsync(cancellationToken).ConfigureAwait(false);
    }
}
