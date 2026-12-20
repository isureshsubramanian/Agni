using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class CodeGenInterpreterTests
{
    private static readonly (string Name, string Source)[] Programs =
    [
        ("decimals", "fn main() {\n    let third = 1.0 / 3.0\n    print(\"{third} {1.0e15} {1.0e14} {2.0e-5} {1.0e-5} {-0.0} {1.0 / 0.0} {0.0 / 0.0} {5.0e-324}\")\n}\n"),
        ("mixed", "fn pick(n: Int) -> Text {\n    let word = if n % 3 == 0 {\n        let x = n / 3\n        \"three {x}\"\n    } else if n % 2 == 0 { \"even\" } else { \"odd\" }\n    return word\n}\n\n"
            + "fn main() -> Int {\n    var total = 0\n    for i in 0..12 {\n        print(pick(i))\n        total += i * i\n    }\n    let r = (total.to_float() / 7.0).round()\n    print(\"{total} {r} {r > 70 and total < 600}\")\n    return r % 5\n}\n"),
        ("overflow", "fn grow(n: Int) -> Int {\n    return n * n\n}\n\nfn main() {\n    var x = 3\n    while true {\n        print(\"{x}\")\n        x = grow(x)\n    }\n}\n"),
        ("round", "fn main() {\n    var v = 0.5\n    while v < 1.0e30 {\n        print(\"{v.round()}\")\n        v = v * 1000.0\n    }\n}\n"),
        ("assert", "fn main() {\n    for i in 0..5 {\n        assert i < 3\n        print(\"{i}\")\n    }\n}\n"),
    ];

    [Test(Smoke = true)]
    private static async Task Compiled_programs_match_the_reference_interpreter(CancellationToken cancellationToken)
    {
        foreach ((string name, string source) in Programs)
        {
            string fileName = "same-" + name + ".agni";
            CheckedFile checkedFile = Checker.Check(Parser.Parse(new SourceFile(fileName, source)));
            Check.True(!checkedFile.HasErrors, name + " should check cleanly: " + DiagnosticText.Format(checkedFile.AllDiagnostics));
            CoreProgram program = CoreLowering.Lower(checkedFile);
            using var expectedOutput = new StringWriter();
            CoreRunResult expected = await CoreInterpreter.RunMainAsync(program, expectedOutput, limits: null, cancellationToken).ConfigureAwait(false);

            using CodeGenKit kit = CodeGenKit.Open("same-" + name);
            ProcessResult run = await kit.CompileAndRunAsync(source, fileName, cancellationToken).ConfigureAwait(false);
            Check.Equal(expectedOutput.ToString().ReplaceLineEndings("\n"), run.Output, name + ": printed output");
            Check.Equal(expected.ExitCode ?? 0, run.ExitCode, name + ": exit code. " + run.Error);
            Check.Equal((expected.StopMessage ?? string.Empty).Trim(), run.Error.Trim(), name + ": stop message");
        }
    }
}
