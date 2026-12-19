using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Lock;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal static class ContractsCommand
{
    public const string Detail =
        "Lists every function's first line and promises, each with a plain reading, and every .NET binding, which Agni takes on trust. "
        + "The code inside the functions is not shown. With --json the sheet is written as JSON; a person approves the promises by "
        + "saving that JSON as name.baseline.json next to the file in a reviewed commit. While that file exists, agni check, build "
        + "and run refuse a changed, new or removed promise, a new .NET binding, more taken on trust, or a lower verdict until a "
        + "person approves the new sheet.";

    public static async Task<int> RunAsync(
        SingleFileCommands.SourceInput source, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        (CheckedFile checkedFile, ContractSheet? sheet) = await SheetAsync(source, cancellationToken).ConfigureAwait(false);
        Diagnostic[] diagnostics = [.. checkedFile.AllDiagnostics];
        if (sheet is null)
        {
            if (json)
            {
                await SingleFileCommands.WriteJsonAsync(output, "contracts", source.Path, "errors", ExitCodes.Failures, diagnostics, [], _ => { }, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
                await error.WriteLineAsync(
                    (SingleFileCommands.Summary(source.Path, diagnostics, []) + " The contract sheet is listed once the file has no errors.").AsMemory(),
                    cancellationToken).ConfigureAwait(false);
            }

            return ExitCodes.Failures;
        }

        if (json)
        {
            await output.WriteLineAsync(Json(source.Path, sheet, diagnostics).AsMemory(), cancellationToken).ConfigureAwait(false);
            return ExitCodes.Success;
        }

        await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync(SheetOutput.Text(sheet).AsMemory(), cancellationToken).ConfigureAwait(false);
        return ExitCodes.Success;
    }

    private static async Task<(CheckedFile File, ContractSheet? Sheet)> SheetAsync(
        SingleFileCommands.SourceInput source, CancellationToken cancellationToken)
    {
        SyntaxTree tree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(source.Path, source.Text)), cancellationToken).ConfigureAwait(false);
        CheckedFile checkedFile = await ForeignCheck.CheckAsync(tree, TargetProfiles.Default, SingleFileCommands.CompileRoot(), cancellationToken)
            .ConfigureAwait(false);
        if (checkedFile.HasErrors)
        {
            return (checkedFile, null);
        }

        ContractSheet sheet = await DeepWork.RunAsync(() => SheetBuilder.Build(tree), cancellationToken).ConfigureAwait(false);
        return (checkedFile, sheet);
    }

    public static async Task<IReadOnlyList<Diagnostic>> LockAsync(SingleFileCommands.SourceInput source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!File.Exists(Baseline.PathFor(source.Path)))
        {
            return [];
        }

        (CheckedFile checkedFile, ContractSheet? sheet) = await SheetAsync(source, cancellationToken).ConfigureAwait(false);
        return sheet is null ? [] : await ApprovalLock.CheckAsync(sheet, checkedFile.Tree.File, cancellationToken).ConfigureAwait(false);
    }

    private static string Json(string path, ContractSheet sheet, IReadOnlyList<Diagnostic> diagnostics)
    {
        using var stream = new MemoryStream();
        var options = new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, NewLine = "\n" };
        using (var writer = new Utf8JsonWriter(stream, options))
        {
            writer.WriteStartObject();
            writer.WriteString("command", "contracts");
            writer.WriteBoolean("ok", true);
            writer.WriteString("status", "listed");
            writer.WriteString("file", path);
            writer.WriteNumber("exitCode", ExitCodes.Success);
            SheetOutput.Write(writer, sheet);
            writer.WriteNumber("formatVersion", DiagnosticJson.FormatVersion);
            writer.WriteStartArray("diagnostics");
            foreach (Diagnostic diagnostic in diagnostics)
            {
                DiagnosticJson.WriteDiagnostic(writer, diagnostic);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("problems");
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
