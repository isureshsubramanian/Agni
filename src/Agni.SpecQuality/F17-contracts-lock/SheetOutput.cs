using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Agni.SpecQuality;

public static class SheetOutput
{
    public static string Text(ContractSheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Contract sheet for {sheet.Path}: {Count(sheet.Functions.Count, "function")}, ");
        List<SheetTypeFact> unused = [.. sheet.RulesOutsideTypeFacts()];
        text.Append(CultureInfo.InvariantCulture, $"{Count(sheet.TypeFacts.Count, "type rule")}, ");
        text.Append(CultureInfo.InvariantCulture, $"{Count(unused.Count, "unused type rule")}, ");
        text.Append(CultureInfo.InvariantCulture, $"{Count(sheet.Foreign.Count, ".NET binding")}.\n");
        int number = 0;
        foreach (SheetFunction function in sheet.Functions)
        {
            number++;
            text.Append(CultureInfo.InvariantCulture, $"\n{number}. {function.Name}\n");
            foreach (string intent in function.Intent)
            {
                text.Append("   ").Append(intent).Append('\n');
            }

            text.Append("   ").Append(function.Header).Append('\n');
            foreach (SheetPromise promise in function.Promises)
            {
                text.Append("       ").Append(promise.Text).Append('\n');
                if (promise.Verdict == Verdict.Bounded && promise.Bound is { } bound)
                {
                    text.Append(CultureInfo.InvariantCulture, $"         Bounded: no input breaks it while loops run at most {bound} times and recursive calls nest at most {bound} deep\n");
                }
                if (promise.Broken is { } broken)
                {
                    text.Append("         Broken: fails when run as ").Append(broken).Append('\n');
                }

                Calls(text, "         ", promise.Helpers);
            }

            text.Append("   Reading. ").Append(function.Reading).Append('\n');
        }

        foreach (SheetForeign binding in sheet.Foreign)
        {
            number++;
            text.Append(CultureInfo.InvariantCulture, $"\n{number}. {binding.Name}\n");
            text.Append(CultureInfo.InvariantCulture, $"   foreign \"{binding.TypeName}\" {binding.Header}\n");
            text.Append("   Reading. ").Append(binding.Reading).Append('\n');
        }

        if (sheet.TypeFacts.Count > 0)
        {
            text.Append("\nType facts:\n");
            foreach (SheetTypeFact fact in sheet.TypeFacts)
            {
                text.Append("   ").Append(fact.Reading).Append('\n');
                if (fact.Uses.Count > 0)
                {
                    text.Append("     Applies to: ").Append(string.Join("; ", fact.Uses)).Append('\n');
                }

                Calls(text, "     ", fact.Helpers);
            }
        }

        if (unused.Count > 0)
        {
            text.Append("\nType rules no function header uses:\n");
            foreach (SheetTypeFact fact in unused)
            {
                text.Append("   ").Append(fact.Reading).Append('\n');
                Calls(text, "     ", fact.Helpers);
            }
        }

        text.Append(CultureInfo.InvariantCulture, $"\nTaken on trust: {sheet.AssumptionCount} ");
        text.Append(sheet.ProofHoles == 0 && sheet.AcceptedLowerCount == 0
            ? "(one for each .NET binding)."
            : "(one for each .NET binding, proof hole and accepted lower verdict).");
        return text.ToString();
    }

    private static void Calls(StringBuilder text, string indent, IReadOnlyList<SheetHelper> helpers)
    {
        if (helpers.Count > 0)
        {
            text.Append(indent).Append("Calls: ").Append(string.Join(", ", helpers.Select(static h => h.Name))).Append('\n');
        }
    }

    private static string Count(int count, string noun) =>
        count == 1 ? "1 " + noun : count.ToString(CultureInfo.InvariantCulture) + " " + noun + "s";

    public static void Write(Utf8JsonWriter writer, ContractSheet sheet)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(sheet);
        writer.WriteNumber("sheetVersion", ContractSheet.SheetVersion);
        writer.WriteStartArray("functions");
        foreach (SheetFunction function in sheet.Functions)
        {
            writer.WriteStartObject();
            writer.WriteString("name", function.Name);
            writer.WriteStartArray("intent");
            foreach (string intent in function.Intent)
            {
                writer.WriteStringValue(intent);
            }

            writer.WriteEndArray();
            writer.WriteString("header", function.Header);
            writer.WriteStartArray("promises");
            foreach (SheetPromise promise in function.Promises)
            {
                writer.WriteStartObject();
                writer.WriteString("kind", promise.Kind);
                writer.WriteString("text", promise.Text);
                writer.WriteString("verdict", Verdicts.Name(promise.Verdict));
                if (promise.Verdict == Verdict.Bounded && promise.Bound is { } bound)
                {
                    writer.WriteNumber("bound", bound);
                }
                writer.WriteString("reading", promise.Reading);
                if (promise.AcceptedLower)
                {
                    writer.WriteBoolean("acceptedLower", true);
                }

                if (promise.Broken is { } broken)
                {
                    writer.WriteString("broken", broken);
                }

                if (promise.Key is { } key)
                {
                    writer.WriteString("key", key);
                    Helpers(writer, promise.Helpers);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteString("reading", function.Reading);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("foreign");
        foreach (SheetForeign binding in sheet.Foreign)
        {
            writer.WriteStartObject();
            writer.WriteString("name", binding.Name);
            writer.WriteString("type", binding.TypeName);
            writer.WriteString("header", binding.Header);
            writer.WriteString("reading", binding.Reading);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        WriteTypeFacts(writer, "typeFacts", sheet.TypeFacts, true);
        if (sheet.DeclaredTypeRules.Count > 0)
        {
            WriteTypeFacts(writer, "declaredTypeRules", sheet.DeclaredTypeRules, false);
        }

        if (sheet.ProofHoles > 0)
        {
            writer.WriteNumber("proofHoles", sheet.ProofHoles);
        }

        writer.WriteNumber("assumptionCount", sheet.AssumptionCount);
    }

    private static void WriteTypeFacts(Utf8JsonWriter writer, string field, IReadOnlyList<SheetTypeFact> facts, bool withUses)
    {
        writer.WriteStartArray(field);
        foreach (SheetTypeFact fact in facts)
        {
            writer.WriteStartObject();
            writer.WriteString("name", fact.Name);
            writer.WriteString("text", fact.Text);
            writer.WriteString("reading", fact.Reading);
            if (fact.Key is { } key)
            {
                writer.WriteString("key", key);
                Helpers(writer, fact.Helpers);
                if (withUses)
                {
                    writer.WriteStartArray("uses");
                    foreach (string use in fact.Uses)
                    {
                        writer.WriteStringValue(use);
                    }

                    writer.WriteEndArray();
                }
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void Helpers(Utf8JsonWriter writer, IReadOnlyList<SheetHelper> helpers)
    {
        writer.WriteStartArray("helpers");
        foreach (SheetHelper helper in helpers)
        {
            writer.WriteStartObject();
            writer.WriteString("name", helper.Name);
            writer.WriteString("key", helper.Key);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }
}
