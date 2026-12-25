using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.SpecQuality;

namespace Agni.Cli;

internal static class PackageContractsCommand
{
    public const string Detail =
        " Given a .nupkg or a library .dll built by agni build --pack instead of a .agni file, it shows the package's contract: "
        + "every public function's first line, intent and promises with the verdict stored when the package was built, "
        + "the public types and interfaces, and the type rules. Nothing is checked again and no option but --json is taken.";

    public static bool Handles(string path) =>
        path.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        string path = input.Operands[0];
        if (input.Operands.Count > 1 || input.Options.Count > 0)
        {
            return await AgniCommandLine.ReportUsageAsync(
                [$"'agni contracts {path}' reads a package's contract: it takes that one file and no option but --json."],
                input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (!File.Exists(path))
        {
            return await AgniCommandLine.ReportUsageAsync([$"The file '{path}' was not found."], input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        string? package = null;
        string? version = null;
        LibraryContract? contract;
        IReadOnlyList<string> problems;
        ReadOnlyMemory<byte> stored;
        if (path.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase))
        {
            LibraryPackageRead read = LibraryPackages.Read(path);
            contract = read.Package?.Contract;
            package = read.Package?.Id;
            version = read.Package?.Version;
            problems = read.Problems;
            stored = read.StoredContract;
        }
        else
        {
            LibraryContractRead read = LibraryAssemblies.ReadContract(path);
            contract = read.Contract;
            problems = read.Problems;
            stored = read.StoredContract;
        }

        string shown = path.Replace('\\', '/');
        if (contract is null || problems.Count > 0)
        {
            string[] shownProblems = [.. problems.Select(p => p.StartsWith("AGNI", StringComparison.Ordinal) ? p : $"{DiagnosticCodes.LibraryContractUnreadable.Code}: {p}")];
            if (shownProblems.Length == 0)
            {
                shownProblems = [$"{DiagnosticCodes.LibraryContractUnreadable.Code}: '{shown}' holds no Agni contract that can be read."];
            }

            return await AgniCommandLine.ReportUsageAsync([.. shownProblems.Select(p => $"{shown}: {p}")], input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (input.Json)
        {
            await output.WriteLineAsync(Json(shown, package ?? contract.Library, version, stored, contract).AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await output.WriteAsync(Text(package ?? contract.Library, version, contract).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Success;
    }

    internal static string Text(string package, string? version, LibraryContract contract)
    {
        var text = new StringBuilder();
        int promises = contract.Functions.Sum(static f => f.Promises.Count) + contract.Interfaces.Sum(static i => i.Members.Sum(static m => m.Promises.Count));
        int proved = contract.Functions.Concat(contract.Interfaces.SelectMany(static i => i.Members))
            .SelectMany(static f => f.Promises).Count(static p => p.Verdict == Verdict.Proved && p.Broken is null);
        text.Append(CultureInfo.InvariantCulture, $"Package {package}{(version is null ? string.Empty : " " + version)}: ")
            .Append(Count(contract.Functions.Count, "public function")).Append(", ")
            .Append(Count(contract.Types.Count + contract.Interfaces.Count, "public type")).Append(", ")
            .Append(CultureInfo.InvariantCulture, $"{proved} of {Count(promises, "promise")} proved when the package was built.\n");
        if (contract.Functions.Count > 0)
        {
            text.Append("\nFunctions (verdicts stored when the package was built):\n");
            foreach (LibraryFunction function in contract.Functions)
            {
                AppendFunction(text, function, "  ");
            }
        }

        if (contract.Types.Count > 0)
        {
            text.Append("\nTypes:\n");
            foreach (LibraryType type in contract.Types)
            {
                text.Append("  ").Append(type.Header).Append('\n');
                foreach (string member in type.Members)
                {
                    text.Append("      ").Append(member).Append('\n');
                }
            }
        }

        if (contract.Interfaces.Count > 0)
        {
            text.Append("\nInterfaces:\n");
            foreach (LibraryInterface iface in contract.Interfaces)
            {
                text.Append("  ").Append(iface.Header).Append('\n');
                foreach (LibraryFunction member in iface.Members)
                {
                    AppendFunction(text, member, "      ");
                }
            }
        }

        if (contract.TypeRules.Count > 0)
        {
            text.Append("\nType rules:\n");
            foreach (LibraryRule rule in contract.TypeRules)
            {
                text.Append("  ").Append(rule.Name).Append(": ").Append(rule.Reading).Append('\n');
            }
        }

        return text.ToString();
    }

    private static void AppendFunction(StringBuilder text, LibraryFunction function, string indent)
    {
        text.Append(indent).Append(function.Header).Append("    ").Append(Shown(function.Verdict, null, null)).Append('\n');
        foreach (string line in function.Intent)
        {
            text.Append(indent).Append("    ").Append(line).Append('\n');
        }

        if (function.Labels is { } labels)
        {
            text.Append(indent).Append("    Touches: ").Append(LabelSheet.Shown(labels)).Append('\n');
        }

        foreach (LibraryPromise promise in function.Promises)
        {
            text.Append(indent).Append("    ").Append(promise.Text).Append("    ").Append(Shown(promise.Verdict, promise.Bound, promise.Broken)).Append('\n');
        }
    }

    private static string Shown(Verdict verdict, int? bound, string? broken) =>
        broken is not null ? "Broken: " + broken
        : bound is { } limit ? string.Create(CultureInfo.InvariantCulture, $"{verdict} (up to {limit})")
        : verdict.ToString();

    private static string Count(int count, string noun) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? string.Empty : "s")}");

    private static string Json(string path, string package, string? version, ReadOnlyMemory<byte> stored, LibraryContract contract)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("ok", true);
            writer.WriteString("command", "contracts");
            writer.WriteString("file", path);
            writer.WriteString("status", "package");
            writer.WriteNumber("exitCode", ExitCodes.Success);
            writer.WriteString("package", package);
            if (version is not null)
            {
                writer.WriteString("version", version);
            }

            writer.WritePropertyName("contract");
            using JsonDocument document = JsonDocument.Parse(stored);
            document.RootElement.WriteTo(writer);
            LibraryLabels.Write(writer, contract);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
