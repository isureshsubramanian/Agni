using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Diagnostics;

internal static class SamplesTests
{
    [Test]
    private static Task Diagnostic_sample_outputs_and_fixes(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("sample JSON and documented positions", Every_sample_matches_its_expected_json_and_reports_its_own_code_at_the_documented_position),
                ("machine-safe sample fixes", Every_machine_safe_fix_in_a_sample_makes_the_file_pass_check),
            ],
            cancellationToken);

    private static Task Every_sample_matches_its_expected_json_and_reports_its_own_code_at_the_documented_position(CancellationToken cancellationToken) =>
        EachSampleAsync(SamplesKit.SampleNames(), Sample_matches_its_expected_json_and_reports_its_own_code_at_the_documented_position, cancellationToken);

    private static async Task EachSampleAsync(string[] names, Func<string, CancellationToken, Task> check, CancellationToken cancellationToken)
    {
        var failures = new Exception?[names.Length];
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 8), CancellationToken = cancellationToken };
        await System.Threading.Tasks.Parallel.ForEachAsync(Enumerable.Range(0, names.Length), options, async (index, token) =>
        {
            try
            {
                await check(names[index], token).ConfigureAwait(false);
            }
            catch (Exception failure) when (!token.IsCancellationRequested)
            {
                failures[index] = failure;
            }
        }).ConfigureAwait(false);
        Exception[] found = [.. failures.Where(static f => f is not null).Select(static f => f!)];
        if (found is [CheckFailedException only])
        {
            ExceptionDispatchInfo.Capture(only).Throw();
        }

        if (found.Length > 0)
        {
            IEnumerable<string> lines = failures.Select((f, i) => f is null ? null : $"{names[i]}: {(f is CheckFailedException ? f.Message : f.ToString())}").OfType<string>();
            throw new CheckFailedException($"{found.Length} samples failed, in sample order:\n" + string.Join("\n", lines), found[0]);
        }
    }

    private static async Task Sample_matches_its_expected_json_and_reports_its_own_code_at_the_documented_position(string name, CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f04-samples");
        string code = SamplesKit.CodeOf(name);
        string text = await SamplesKit.ReadSampleAsync(name, cancellationToken).ConfigureAwait(false);
        string expected = (await File.ReadAllTextAsync(SamplesKit.ExpectedPath(name), cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n");
        if (code == "AGNI3619")
        {
            await kit.WriteAsync(name, text, cancellationToken).ConfigureAwait(false);
            ProcessResult msbuild = await kit.AgniAsync(cancellationToken, "build", name, "--msbuild").ConfigureAwait(false);
            using JsonDocument snapshot = JsonDocument.Parse(expected);
            string? message = snapshot.RootElement.GetProperty("message").GetString();
            (int? msbuildLine, int? msbuildColumn, _) = SamplesKit.DocumentedPositions[code];
            string diagnostic = string.Create(CultureInfo.InvariantCulture,
                $"{name}({msbuildLine},{msbuildColumn}): error {code}: {message}\n");
            string written = msbuild.Error.ReplaceLineEndings("\n");
            Check.Equal(1, msbuild.ExitCode, name + " exit code");
            Check.Equal(string.Empty, msbuild.Output, name + " standard output");
            Check.Equal(diagnostic, written, name + " MSBuild diagnostic");
            return;
        }

        ProcessResult result = await SamplesKit.AgniOnCopyAsync(kit, name, text, cancellationToken, "--json").ConfigureAwait(false);
        bool onlyNote = DiagnosticCodes.Find(code) is { } found && SamplesKit.NoteCodes.Contains(found.Code, StringComparer.Ordinal);
        bool usage = SamplesKit.IsUsageCode(code);
        Check.Equal(usage ? 2 : onlyNote ? 0 : 1, result.ExitCode, name + " exit code");
        Check.Equal(string.Empty, result.Error, name + " standard error");
        Check.Equal(expected, result.Output, name + " json");

        using JsonDocument doc = JsonDocument.Parse(result.Output);
        if (usage)
        {
            Check.Equal(1, doc.RootElement.GetProperty("problems").EnumerateArray().Count(p => p.GetString()!.StartsWith(code + ":", StringComparison.Ordinal)), name + " reports its own code exactly once");
            Check.True(DiagnosticCodes.Find(code) is not null, name + " names a registered code");
            return;
        }

        JsonElement own = default;
        int ownCount = 0;
        foreach (JsonElement diagnostic in doc.RootElement.GetProperty("diagnostics").EnumerateArray())
        {
            if (diagnostic.GetProperty("code").GetString() == code)
            {
                own = diagnostic;
                ownCount++;
            }
        }

        Check.Equal(1, ownCount, name + " reports its own code exactly once");
        (int? line, int? column, string? underlined) = SamplesKit.DocumentedPositions[code];
        if (line is int expectedLine && column is int expectedColumn)
        {
            Check.Equal(expectedLine, own.GetProperty("start").GetProperty("line").GetInt32(), name + " line");
            Check.Equal(expectedColumn, own.GetProperty("start").GetProperty("column").GetInt32(), name + " column");
        }
        else
        {
            Check.True(!own.TryGetProperty("start", out _) && !own.TryGetProperty("end", out _)
                && !own.TryGetProperty("offset", out _) && !own.TryGetProperty("length", out _), name + " no position");
        }

        string diagnosticFile = own.GetProperty("file").GetString()!;
        string diagnosticText = string.Equals(name, diagnosticFile, StringComparison.Ordinal)
            ? text
            : await File.ReadAllTextAsync(Path.Combine(SamplesKit.Dependencies(name), diagnosticFile), cancellationToken).ConfigureAwait(false);
        if (underlined is not null)
        {
            int offset = own.GetProperty("offset").GetInt32();
            int length = own.GetProperty("length").GetInt32();
            Check.Equal(underlined, diagnosticText.Substring(offset, length), name + " underlined text");
        }

        Check.True(string.Equals(name, diagnosticFile, StringComparison.Ordinal)
            || File.Exists(Path.Combine(SamplesKit.Dependencies(name), diagnosticFile)), name + " file");
        Check.True(DiagnosticCodes.Find(code) is not null, name + " names a registered code");
    }

    [Test]
    private static Task Diagnostic_sample_inventory(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("sample snapshots and positions", Every_sample_has_an_expected_file_and_a_documented_position),
                ("every code that can be produced has a sample", Every_code_that_can_be_produced_has_a_sample),
                ("packaged library samples", LibrarySamples.CheckAsync),
            ],
            cancellationToken);

    private static async Task Every_sample_has_an_expected_file_and_a_documented_position(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string[] names = SamplesKit.SampleNames();
        foreach (string name in names)
        {
            Check.True(File.Exists(SamplesKit.ExpectedPath(name)), name + " has an .expected.json file");
            Check.True(SamplesKit.DocumentedPositions.ContainsKey(SamplesKit.CodeOf(name)) || SamplesKit.IsUsageCode(SamplesKit.CodeOf(name)), name + " has a documented position or is a usage error");
        }

        string[] expectedFiles = [.. Directory.EnumerateFiles(SamplesKit.Folder, "*.expected.json").Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal)];
        Check.SameItems(names.Select(n => Path.ChangeExtension(n, ".expected.json")), expectedFiles, "expected files without a sample");
        Check.SameItems(names.Select(SamplesKit.CodeOf).Distinct(StringComparer.Ordinal), names.Select(SamplesKit.CodeOf), "one sample per code");
    }

    private static async Task Every_machine_safe_fix_in_a_sample_makes_the_file_pass_check(CancellationToken cancellationToken)
    {
        string[] names = SamplesKit.SampleNames();
        var outcomes = new (bool Fixed, string? Failure)[names.Length];
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 8), CancellationToken = cancellationToken };
        await System.Threading.Tasks.Parallel.ForEachAsync(Enumerable.Range(0, names.Length), options, async (index, token) =>
        {
            try
            {
                outcomes[index] = await Machine_safe_fix_outcome(names[index], token).ConfigureAwait(false);
            }
            catch (Exception failure) when (!token.IsCancellationRequested)
            {
                outcomes[index] = (false, $"{names[index]}: the check stopped with {failure}");
            }
        }).ConfigureAwait(false);
        string[] failures = [.. outcomes.Where(static o => o.Failure is not null).Select(static o => o.Failure!)];
        Check.True(failures.Length == 0, string.Join("\n", failures));
        Check.True(outcomes.Any(static o => o.Fixed), "some samples have a machine-safe fix");
    }

    private static async Task<(bool Fixed, string? Failure)> Machine_safe_fix_outcome(string name, CancellationToken cancellationToken)
    {
        string expected = await File.ReadAllTextAsync(SamplesKit.ExpectedPath(name), cancellationToken).ConfigureAwait(false);
        using JsonDocument doc = JsonDocument.Parse(expected);
        if (!SamplesKit.HasMachineSafeFix(doc.RootElement))
        {
            return (false, null);
        }

        string text = await SamplesKit.ReadSampleAsync(name, cancellationToken).ConfigureAwait(false);
        FixResult applied = await SamplesKit.ApplySafeFixesAsync(name, text, cancellationToken).ConfigureAwait(false);
        if (!applied.Succeeded || applied.AppliedFixes == 0 || applied.Text == text)
        {
            return (true, $"{name}: the fixes did not apply: {string.Join("; ", applied.Problems)}");
        }

        using CliKit kit = CliKit.Open("f04-fixes");
        ProcessResult result = await SamplesKit.AgniOnCopyAsync(kit, name, applied.Text, cancellationToken).ConfigureAwait(false);
        return result.ExitCode != 0
            ? (true, $"{name}: still fails after the fixes (exit {result.ExitCode}):\n{result.Error}")
            : (true, null);
    }

    private static async Task Every_code_that_can_be_produced_has_a_sample(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var sampled = new HashSet<string>(SamplesKit.SampleNames().Select(SamplesKit.CodeOf), StringComparer.Ordinal);
        sampled.UnionWith(LibrarySamples.Codes);
        sampled.UnionWith(OwnerSqlSampleCodes());
        var missing = new List<string>();
        foreach (DiagnosticCodeInfo info in DiagnosticCodes.All)
        {
            bool listed = SamplesKit.NotProducibleYet.Contains(info.Code, StringComparer.Ordinal)
                || SamplesKit.ProducedOnlyWithAModel.Contains(info.Code, StringComparer.Ordinal);
            if (!sampled.Contains(info.Code) && !listed)
            {
                missing.Add(info.Code);
            }

            if (sampled.Contains(info.Code) && listed)
            {
                Check.Fail($"{info.Code} has a sample, so remove it from the list of codes that cannot be produced yet.");
            }
        }

        Check.True(missing.Count == 0, "add a sample in tests/F04-diagnostics/Samples for: " + string.Join(", ", missing));
        foreach (string code in SamplesKit.NotProducibleYet.Concat(SamplesKit.ProducedOnlyWithAModel))
        {
            Check.True(DiagnosticCodes.Find(code) is not null, code + " in the not-producible list is a registered code");
        }

        foreach (string code in sampled)
        {
            Check.True(DiagnosticCodes.Find(code) is not null, code + " has a sample but is not registered");
        }
    }

    private static IEnumerable<string> OwnerSqlSampleCodes()
    {
        var structure = new OwnerDatabaseStructure(
            [new("orders", [new("owner_id", "int", false), new("note", "text", false)])],
            []);
        var access = new OwnerAccess(false, true, [], []);
        OwnerRule[] owned = [new OwnedTable("orders", "owner_id", [], [])];
        foreach (var (command, rules, code) in new[]
        {
            ("select note from orders", owned, DiagnosticCodes.OwnerSqlCommand.Code),
            ("select note from orders", new OwnerRule[] { new ThroughTable("orders", "owner_id", "orders", "owner_id") }, DiagnosticCodes.OwnerSqlStructure.Code),
            ("select note from orders where note = 3 and owner_id = $owner", owned, DiagnosticCodes.OwnerSqlType.Code),
        })
        {
            OwnerSqlResult result = OwnerSql.Check(command, DatabaseEngine.Sqlite, structure, rules, access);
            Check.Equal(code, result.Diagnostics.Single().Code, command);
            yield return code;
        }
    }
}
