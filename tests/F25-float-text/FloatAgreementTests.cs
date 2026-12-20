using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using System.Text;
using Agni.Core;
using Agni.Emit;
using Agni.Kernel;
using Agni.Runtime;
using Agni.Tests.Functions;
using Agni.Tests.Kernel;
using Agni.TestRunner;

namespace Agni.Tests.FloatText;

internal static class FloatAgreementTests
{
    private const int Seed = 25_431;
    private const int BatchSize = 2_048;
    private const string ProgramName = "f25agreement";
    private const string RoundStop = ProgramStop.Prefix + "decimal does not fit in a whole number";

    private static readonly string[] CaseBounds = ["(<= 0 row)", "(<= row 0)"];

    private static readonly long[] FloatEdges =
    [
        Bits(0.0), Bits(-0.0), Bits(double.Epsilon), Bits(-double.Epsilon),
        Bits(double.MaxValue), Bits(double.MinValue), Bits(double.PositiveInfinity), Bits(double.NegativeInfinity),
        Bits(double.NaN), 0x7FF0_0000_0000_0001, 0x7FF8_0000_0000_0042,
        0x000F_FFFF_FFFF_FFFF, 0x0010_0000_0000_0000,
        Bits(0.1), Bits(0.2), Bits(0.3), Bits(0.5), Bits(-0.5), Bits(1.5), Bits(-2.5),
        Bits(Math.BitDecrement(0.5)), Bits(Math.BitIncrement(0.5)),
        Bits(0x001F_FFFF_FFFF_FFFFL), Bits(0x0020_0000_0000_0000L), Bits(0x0020_0000_0000_0002L),
        Bits(long.MinValue), Bits(Math.BitDecrement((double)long.MinValue)),
        Bits((double)long.MaxValue), Bits(Math.BitDecrement((double)long.MaxValue)),
    ];

    private static readonly long[] IntEdges =
    [
        0, 1, -1, long.MinValue, long.MinValue + 1, long.MaxValue,
        (1L << 53) - 1, (1L << 53) + 1, (1L << 53) + 3,
        -(1L << 53) + 1, -(1L << 53) - 1, -(1L << 53) - 3,
    ];

    private static readonly Operation<double, double>[] Arithmetic =
    [
        new("add", "x + y", "Float", "Float", true, (x, y) => x + y, "fadd"),
        new("sub", "x - y", "Float", "Float", true, (x, y) => x - y, "fsub"),
        new("mul", "x * y", "Float", "Float", true, (x, y) => x * y, "fmul"),
        new("div", "x / y", "Float", "Float", true, (x, y) => x / y, "fdiv"),
        new("rem", "x % y", "Float", "Float", true, (x, y) => x % y, "frem"),
    ];

    private static readonly Operation<double, bool>[] Predicates =
    [
        new("lt", "x < y", "Float", "Bool", true, (x, y) => x < y, "<"),
        new("le", "x <= y", "Float", "Bool", true, (x, y) => x <= y, "<="),
        new("gt", "x > y", "Float", "Bool", true, (x, y) => x > y, "<"),
        new("ge", "x >= y", "Float", "Bool", true, (x, y) => x >= y, "<="),
        new("same", "x == y", "Float", "Bool", true, (x, y) => x == y, "="),
        new("nan", "x.is_nan()", "Float", "Bool", false, (x, _) => double.IsNaN(x), ""),
        new("finite", "x.is_finite()", "Float", "Bool", false, (x, _) => double.IsFinite(x), ""),
    ];

    private static readonly Operation<long, double> FromInt =
        new("from_int", "x.to_float()", "Int", "Float", false, (x, _) => x, "ffrom");

    private static readonly Operation<double, long?> Round =
        new("rounded", "x.round()", "Float", "Int", false, (x, _) => RoundedInt(x), "fto");

    [Test]
    private static Task Binary64_agrees_on_edge_values_and_seeded_samples(CancellationToken cancellationToken) =>
        AgreeAsync(2_000, cancellationToken);

    [Test(FullGate = true, TimeoutSeconds = 600)]
    private static Task Binary64_agrees_on_one_million_seeded_samples_per_operation(CancellationToken cancellationToken) =>
        AgreeAsync(1_000_000, cancellationToken);

    [Test]
    private static async Task Multiply_add_rounds_twice_in_both_execution_modes(CancellationToken cancellationToken)
    {
        string source = await SampleTests.SampleAsync("fr4", cancellationToken).ConfigureAwait(false);
        source += "\nfn main() {}\n";
        const string Name = "f25multiplyadd";
        using CodeGenKit kit = CodeGenKit.Open(Name);
        ProgramFiles files = await kit.CompileOrFailAsync(source, Name + ".agni", cancellationToken).ConfigureAwait(false);
        byte[] image = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext(Name, isCollectible: true);
        try
        {
            using var stream = new MemoryStream(image);
            Type type = context.LoadFromStream(stream).GetType(Name)!;
            var compiled = type.GetMethod("multiply_add", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<Func<double, double, double, double>>();
            double next = Math.BitIncrement(1.0);
            (double A, double B, double C, double Expected)[] rows =
            [
                (next, next, -Math.BitIncrement(next), 0.0),
                (double.MaxValue, 2.0, -double.MaxValue, double.PositiveInfinity),
                (-0.0, 1.0, -0.0, -0.0),
                (double.Epsilon, 0.5, 0.0, 0.0),
                (2.0, 3.0, -1.0, 5.0),
            ];
            Check.True(Math.FusedMultiplyAdd(rows[0].A, rows[0].B, rows[0].C) != rows[0].Expected,
                "the first row detects fused evaluation");
            foreach (var (a, b, c, expected) in rows)
            {
                CoreRunResult run = await CoreKit.CallAsync(source, "multiply_add", [a, b, c], cancellationToken).ConfigureAwait(false);
                Check.Equal(CoreRunOutcome.Finished, run.Outcome, run.StopMessage ?? "");
                Check.Equal(Bits(expected), Bits((double)run.Value!), "interpreter bits");
                Check.Equal(Bits(expected), Bits(compiled(a, b, c)), "compiled bits");
                string term = $"(fadd (fmul {Word(Bits(a))} {Word(Bits(b))}) {Word(Bits(c))})";
                var claim = new Claim($"(= {term} {Word(Bits(expected))})", $"eval {term}", null, false);
                KernelResult checkedClaim = CheckClaim(claim);
                Check.True(checkedClaim.IsAccepted, checkedClaim.Reason);
            }
        }
        finally
        {
            context.Unload();
        }
    }

    [Test(FullGate = true)]
    private static async Task Seeded_decimal_programs_agree_in_both_execution_modes(CancellationToken cancellationToken)
    {
        const string Name = "f25decimalprograms";
        string[] literals = ["0.0", "-0.0", "1.0", "-2.0", "0.1", "5.0e-324", "1.0e308", "9007199254740992.0"];
        string[] operators = ["+", "-", "*", "/", "%"];
        var random = new Random(Seed);
        var source = new StringBuilder("fn main() {\n");
        for (int row = 0; row < 128; row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string a = literals[random.Next(literals.Length)];
            string b = literals[random.Next(literals.Length)];
            string c = literals[random.Next(literals.Length)];
            string first = operators[random.Next(operators.Length)];
            string second = operators[random.Next(operators.Length)];
            source.Append("    print(\"{(").Append(a).Append(' ').Append(first).Append(' ').Append(b)
                .Append(") ").Append(second).Append(' ').Append(c).Append("}\")\n");
        }

        string program = source.Append("}\n").ToString();
        CoreKit.Run interpreted = await CoreKit.RunAsync(program, cancellationToken, path: Name + ".agni").ConfigureAwait(false);
        CoreKit.Finished(interpreted);
        await BehaviourKit.SameAsInterpreterAsync(Name, program, interpreted.Output, 0, null, cancellationToken).ConfigureAwait(false);
    }

    private static async Task AgreeAsync(int randomCount, CancellationToken cancellationToken)
    {
        string source = string.Concat(Arithmetic.Select(x => x.Source))
            + string.Concat(Predicates.Select(x => x.Source))
            + FromInt.Source + Round.Source + "fn main() {}\n";
        string path = ProgramName + ".agni";
        CoreProgram program = CoreKit.Lower(source, path);
        using CodeGenKit kit = CodeGenKit.Open(ProgramName);
        ProgramFiles files = await kit.CompileOrFailAsync(source, path, cancellationToken).ConfigureAwait(false);
        byte[] image = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext(ProgramName, isCollectible: true);
        try
        {
            using var stream = new MemoryStream(image);
            Type compiled = context.LoadFromStream(stream).GetType(ProgramName)
                ?? throw new CheckFailedException("The emitted Agni program has no class " + ProgramName);
            foreach (Operation<double, double> operation in Arithmetic)
            {
                await CompareAsync<double, double, double>(operation, program, compiled, Rows(randomCount, operation.Binary),
                    FromBits, cancellationToken).ConfigureAwait(false);
            }

            await CompareAsync<long, double, double>(FromInt, program, compiled, Rows(randomCount, false, integers: true),
                x => x, cancellationToken).ConfigureAwait(false);
            await CompareAsync<double, long?, long>(Round, program, compiled, Rows(randomCount, false, rounding: true),
                FromBits, cancellationToken).ConfigureAwait(false);

            foreach (Operation<double, bool> operation in Predicates)
            {
                await CompareAsync<double, bool, bool>(operation, program, compiled, Rows(randomCount, operation.Binary),
                    FromBits, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            context.Unload();
        }
    }

    private static async Task CompareAsync<TInput, TExpected, TResult>(
        Operation<TInput, TExpected> operation, CoreProgram program, Type compiled, IEnumerable<Row[]> batches,
        Func<long, TInput> decode, CancellationToken cancellationToken)
    {
        MethodInfo method = compiled.GetMethod(operation.Name)
            ?? throw new CheckFailedException("The emitted Agni program has no method " + operation.Name);
        Func<AgniList<TInput>, AgniList<TInput>, AgniList<TResult>> call;
        if (operation.Binary)
        {
            call = method.CreateDelegate<Func<AgniList<TInput>, AgniList<TInput>, AgniList<TResult>>>();
        }
        else
        {
            var unary = method.CreateDelegate<Func<AgniList<TInput>, AgniList<TResult>>>();
            call = (left, _) => unary(left);
        }

        var failures = new ConcurrentDictionary<int, Exception>();
        var options = new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount, CancellationToken = cancellationToken };
        await System.Threading.Tasks.Parallel.ForEachAsync(batches.Select(static (rows, index) => (Rows: rows, Index: index)), options, async (batch, token) =>
        {
            try
            {
                await CompareBatchAsync<TInput, TExpected, TResult>(operation, program, compiled, call, batch.Rows, decode, token).ConfigureAwait(false);
            }
            catch (Exception failure) when (!token.IsCancellationRequested)
            {
                failures[batch.Index] = failure;
            }
        }).ConfigureAwait(false);
        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures.Values.Single()).Throw();
        }

        if (failures.Count > 1)
        {
            Exception first = failures[failures.Keys.Min()];
            string text = first is CheckFailedException ? first.Message : first.ToString();
            throw new CheckFailedException($"{text}\n(and {failures.Count - 1} more batches of {operation.Expression} failed)", first);
        }
    }

    private static async Task CompareBatchAsync<TInput, TExpected, TResult>(
        Operation<TInput, TExpected> operation, CoreProgram program, Type compiled, Func<AgniList<TInput>, AgniList<TInput>, AgniList<TResult>> call,
        Row[] rows, Func<long, TInput> decode, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var compiledLeft = new AgniList<TInput>(rows.Length);
        var compiledRight = new AgniList<TInput>(rows.Length);
        var interpretedLeft = ImmutableList.CreateBuilder<object?>();
        var interpretedRight = ImmutableList.CreateBuilder<object?>();
        foreach (Row row in rows)
        {
            TInput left = decode(row.Left);
            compiledLeft.Add(left);
            interpretedLeft.Add(left);
            if (operation.Binary)
            {
                TInput right = decode(row.Right);
                compiledRight.Add(right);
                interpretedRight.Add(right);
            }
        }

        object[] arguments = operation.Binary
            ? [interpretedLeft.ToImmutable(), interpretedRight.ToImmutable()]
            : [interpretedLeft.ToImmutable()];
        CoreRunResult interpreted = await CoreInterpreter.CallAsync(
            program, operation.Name, arguments, TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
        var interpretedValues = interpreted.Value as ImmutableList<object?>;
        AgniList<TResult>? compiledValues = null;
        Stopped? compiledStop = null;
        string? stopMessage = null;
        using (ProgramStop.Redirected(message => stopMessage = message, code => throw new CapturedStop(code)))
        {
            try
            {
                compiledValues = call(compiledLeft, compiledRight);
            }
            catch (CapturedStop stop)
            {
                compiledStop = new Stopped(stop.Code, stopMessage);
            }
        }

        if (rows.Length > 1 && (interpreted.Outcome != CoreRunOutcome.Finished || compiledStop is not null))
        {
            foreach (Row row in rows)
            {
                await CompareBatchAsync<TInput, TExpected, TResult>(operation, program, compiled, call, [row], decode, cancellationToken).ConfigureAwait(false);
            }
        }

        object?[] expectedAnswers = rows.Select(row =>
            (object?)operation.Dotnet(decode(row.Left), operation.Binary ? decode(row.Right) : default!)).ToArray();
        var claims = new Claim[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            claims[i] = KernelClaim(operation.KernelHead, operation.Name, rows[i], expectedAnswers[i], operation.Binary);
        }

        bool acceptedBatch = CheckBatch(claims);
        for (int i = 0; i < rows.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Row row = rows[i];
            object? expected = expectedAnswers[i];
            object? interpretedAnswer = interpreted.Outcome == CoreRunOutcome.Finished
                ? interpretedValues?.Count == rows.Length ? interpretedValues[i] : new MissingRows(interpretedValues?.Count, rows.Length)
                : new Stopped(interpreted.ExitCode, interpreted.StopMessage);
            object? compiledAnswer = compiledStop is not null
                ? compiledStop
                : compiledValues?.Length == rows.Length ? compiledValues.ItemAt(i) : new MissingRows(compiledValues?.Length, rows.Length);
            Claim claim = claims[i];
            KernelResult? kernel = acceptedBatch && claim.Refusal is null ? null : CheckClaim(claim);
            bool kernelMatches = claim.Refusal is null
                ? kernel is null || kernel.IsAccepted
                : kernel is { IsAccepted: false, Step: 2 } && kernel.Reason.Contains(claim.Refusal, StringComparison.Ordinal);
            if (!kernelMatches || !Matches(expected, interpretedAnswer) || !Matches(expected, compiledAnswer))
            {
                string inputs = operation.Binary ? $"0x{row.Left:X16}, 0x{row.Right:X16}" : $"0x{row.Left:X16}";
                string kernelAnswer = kernel is { IsAccepted: false }
                    ? $"refused at step {kernel.Step} ({kernel.Reason})"
                    : "accepted " + (expected is double number && !double.IsNaN(number) ? Describe(number) : claim.Formula);
                Check.Fail($"seed {Seed}, {operation.Expression}, inputs {inputs}; kernel = {kernelAnswer}; "
                    + $".NET = {Describe(expected)}; interpreter = {Describe(interpretedAnswer)}; IL = {Describe(compiledAnswer)}");
            }
        }

        Check.True(acceptedBatch, $"seed {Seed}, {operation.Expression}: the kernel refused a batch whose individual claims all passed");
    }

    private static Claim KernelClaim(string head, string name, Row row, object? expected, bool binary)
    {
        string a = Word(row.Left);
        if (expected is bool truth)
        {
            string proposition = name switch
            {
                "nan" => IsNaN(a),
                "finite" => $"(<= (band {a} 9223372036854775807) 9218868437227405311)",
                _ => Comparison(head, a, Word(row.Right), name is "gt" or "ge"),
            };
            return new Claim(truth ? proposition : $"(not {proposition})", "cases #1 #2", null, true);
        }

        string term = binary ? $"({head} {a} {Word(row.Right)})" : $"({head} {a})";
        string? answer = NumericClaim(name, row, expected);
        string? refusal = answer is not null ? null
            : expected is double ? "gives NaN" : "'fto' of a decimal that is not finite";
        return new Claim($"(= {term} {answer ?? "0"})", $"eval {term}", refusal, false);
    }

    private static bool CheckBatch(Claim[] claims)
    {
        var certificate = new StringBuilder().Append(ProofKernel.Header).Append('\n');
        bool boolean = claims[0].Boolean;
        int step = 1;
        if (boolean)
        {
            certificate.Append(CultureInfo.InvariantCulture, $"{step++} hyp 1 : {CaseBounds[0]}\n");
            certificate.Append(CultureInfo.InvariantCulture, $"{step++} hyp 2 : {CaseBounds[1]}\n");
        }

        int firstFact = step;
        string? goal = null;
        foreach (Claim claim in claims)
        {
            if (claim.Refusal is null)
            {
                goal ??= claim.Formula;
                certificate.Append(CultureInfo.InvariantCulture, $"{step++} {claim.Rule} : {claim.Formula}\n");
            }
        }

        if (goal is null)
        {
            return true;
        }

        certificate.Append(CultureInfo.InvariantCulture, $"{step} goal : (not {goal})\n");
        certificate.Append(CultureInfo.InvariantCulture, $"{step + 1} contra #{firstFact} #{step} : false\n");
        return ProofKernel.Check(goal, boolean ? CaseBounds : [], certificate.ToString()).IsAccepted;
    }

    private static KernelResult CheckClaim(Claim claim) =>
        claim.Boolean
            ? ProofKernel.Check(claim.Formula, CaseBounds, KernelTrapTests.Certificate(
                $"1 hyp 1 : {CaseBounds[0]}", $"2 hyp 2 : {CaseBounds[1]}", $"3 goal : (not {claim.Formula})",
                $"4 {claim.Rule} : {claim.Formula}", "5 contra #4 #3 : false"))
            : ProofKernel.Check(claim.Formula, [], KernelTrapTests.Certificate(
                $"1 goal : (not {claim.Formula})", $"2 {claim.Rule} : {claim.Formula}", "3 contra #2 #1 : false"));

    private static string IsNaN(string word) => $"(< 9218868437227405312 (band {word} 9223372036854775807))";

    private static string Comparison(string head, string a, string b, bool reverse)
    {
        string left = reverse ? b : a;
        string right = reverse ? a : b;
        return $"(and (not {IsNaN(a)}) (and (not {IsNaN(b)}) ({head} (fval {left}) (fval {right}))))";
    }

    private static string? NumericClaim(string name, Row row, object? expected) => expected switch
    {
        double number => double.IsNaN(number) ? null : Word(Bits(number)),
        long whole => Word(whole),
        _ when name == Round.Name && double.IsFinite(FromBits(row.Left)) =>
            new BigInteger(RoundDouble(FromBits(row.Left))).ToString(CultureInfo.InvariantCulture),
        _ => null,
    };

    private static bool Matches(object? expected, object? actual) => (expected, actual) switch
    {
        (double left, double right) => double.IsNaN(left) ? double.IsNaN(right) : Bits(left) == Bits(right),
        (null, Stopped stop) => stop.Code == ProgramStop.ExitCode && stop.Message?.StartsWith(RoundStop, StringComparison.Ordinal) == true,
        _ => expected is not null && expected.Equals(actual),
    };

    private static string Describe(object? answer) => answer switch
    {
        double value => $"0x{Bits(value):X16}",
        long value => $"{Word(value)} (0x{value:X16})",
        null => "rounded result does not fit in Int",
        _ => answer.ToString() ?? "(no value)",
    };

    private static IEnumerable<Row[]> Rows(int randomCount, bool binary, bool integers = false, bool rounding = false)
    {
        long[] edges = integers ? IntEdges : FloatEdges;
        var combined = new List<Row>();
        foreach (long left in edges)
        {
            if (rounding && RoundedInt(FromBits(left)) is null)
            {
                yield return [new Row(left, 0)];
            }
            else if (binary)
            {
                combined.AddRange(edges.Select(right => new Row(left, right)));
            }
            else
            {
                combined.Add(new Row(left, 0));
            }
        }

        var random = new Random(Seed);
        foreach (Row[] batch in combined.Concat(GenerateRandom()).Chunk(BatchSize))
        {
            yield return batch;
        }

        IEnumerable<Row> GenerateRandom()
        {
            for (int i = 0; i < randomCount; i++)
            {
                long left = integers ? RandomInt(random) : rounding ? RoundInput(random) : RandomFloat(random);
                long right = binary ? (i % 4) switch
                {
                    0 => left,
                    1 => left ^ long.MinValue,
                    2 => unchecked(left + random.Next(-2, 3)),
                    _ => RandomFloat(random),
                } : 0;
                yield return new Row(left, right);
            }
        }
    }

    private static long RandomWord(Random random) =>
        (random.NextInt64(1L << 32) << 32) | random.NextInt64(1L << 32);

    private static long RandomFloat(Random random)
    {
        long bits = RandomWord(random);
        return random.Next(6) switch
        {
            0 => FloatEdges[random.Next(FloatEdges.Length)],
            1 => bits & unchecked((long)0x803F_FFFF_FFFF_FFFFUL),
            2 => bits | 0x7FC0_0000_0000_0000,
            _ => bits,
        };
    }

    private static long RandomInt(Random random) => random.Next(3) == 0
        ? random.NextInt64(-(1L << 55), 1L << 55)
        : RandomWord(random);

    private static long RoundInput(Random random) => random.Next(3) == 0
        ? Bits(random.NextInt64(-(1L << 52), 1L << 52) + 0.5)
        : (RandomWord(random) & unchecked((long)0x800F_FFFF_FFFF_FFFFUL)) | ((long)random.Next(1086) << 52);

    private static double RoundDouble(double value) => Math.Round(value, MidpointRounding.AwayFromZero);

    private static long? RoundedInt(double value)
    {
        double rounded = RoundDouble(value);
        return rounded >= long.MinValue && rounded < -(double)long.MinValue ? (long)rounded : null;
    }

    private static long Bits(double value) => BitConverter.DoubleToInt64Bits(value);

    private static double FromBits(long bits) => BitConverter.Int64BitsToDouble(bits);

    private static string Word(long value) => value.ToString(CultureInfo.InvariantCulture);

    private readonly record struct Row(long Left, long Right);

    private readonly record struct Claim(string Formula, string Rule, string? Refusal, bool Boolean);

    private sealed record Stopped(int? Code, string? Message);

    private sealed record MissingRows(long? Actual, int Expected);

    private sealed class CapturedStop(int code) : Exception
    {
        public int Code { get; } = code;
    }

    private sealed record Operation<TInput, TResult>(
        string Name, string Expression, string InputType, string ResultType, bool Binary,
        Func<TInput, TInput, TResult> Dotnet, string KernelHead)
    {
        public string Source =>
            new string('/', 2) + " Evaluates one batch of decimal inputs.\n"
            + $"pub fn {Name}(xs: List<{InputType}>{(Binary ? $", ys: List<{InputType}>" : "")}) -> List<{ResultType}> {{\n"
            + $"    var results: List<{ResultType}> = []\n"
            + "    for i in 0..xs.length {\n"
            + "        let x = xs[i]\n"
            + (Binary ? "        let y = ys[i]\n" : "")
            + $"        mut results.push({Expression})\n"
            + "    }\n"
            + "    return results\n"
            + "}\n\n";
    }
}
