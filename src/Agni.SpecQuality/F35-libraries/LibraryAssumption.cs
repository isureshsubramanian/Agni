using System.Text.Json;
using Agni.Core;

namespace Agni.SpecQuality;

public sealed record LibraryAssumption(string Library, string Version, string Function, string Promise, string Verdict)
{
    public string Reading => $"{Library} {Version}, {Function}, {Promise} ({Verdict})";

    public static IReadOnlyList<LibraryAssumption> From(IEnumerable<CoreLibraryFunction> calls) =>
        [.. calls.SelectMany(f => f.ProvedEnsures.Select(p => new LibraryAssumption(f.Package, f.Version, f.Member, p, "Proved"))
                .Concat(f.UnprovedInterfaceEnsures.Select(p => new LibraryAssumption(f.Package, f.Version, f.Member, p, "Guarded"))))
            .Distinct().OrderBy(static item => item.Reading, StringComparer.Ordinal)];

    public static void Write(Utf8JsonWriter writer, IReadOnlyList<LibraryAssumption> assumptions, string property = "libraryAssumptions")
    {
        if (assumptions.Count == 0)
        {
            return;
        }

        writer.WriteStartArray(property);
        foreach (LibraryAssumption item in assumptions)
        {
            writer.WriteStartObject();
            writer.WriteString("library", item.Library);
            writer.WriteString("version", item.Version);
            writer.WriteString("function", item.Function);
            writer.WriteString("promise", item.Promise);
            writer.WriteString("verdict", item.Verdict);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }
}
