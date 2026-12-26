using System.Text;
using System.Text.Json;
using Agni.Runtime;
using Agni.Semantics;

namespace Agni.SpecQuality;

public static class StaticLineSheet
{
    public const string Field = "staticLines";

    public static IReadOnlyList<SheetTableLine> Lines(CheckedFile? file) =>
        file is null ? [] : [.. file.WebCalls.Files.StaticLines.OrderBy(static line => line.Span.Start)
            .Select(line => new SheetTableLine(line.Written(file.Tree.File.Text), Meaning(line)))];

    public static string Meaning(CheckedStaticLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        string files = $" can read the files of {line.Folder} at {line.Address}";
        return line.IsPublic
            ? "Everybody" + files + ", also people who are not signed in."
            : "Only " + string.Join(" or ", line.Access.Select(Who)) + files + ".";
    }

    internal static void WriteText(StringBuilder text, IReadOnlyList<SheetTableLine> lines) => TableLineSheet.WriteText(text, lines, "Static files");

    internal static void Write(Utf8JsonWriter writer, IReadOnlyList<SheetTableLine> lines, bool forBaseline) =>
        TableLineSheet.Write(writer, lines, forBaseline, Field);

    private static string Who(RouteAccessTerm term) => term.Kind switch
    {
        WebAccessKind.Role => "a person with the role " + term.Case?.Name,
        WebAccessKind.Key => "a program with the key " + term.Case?.Name,
        _ => "a signed-in person",
    };
}
