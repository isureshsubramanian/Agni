using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Diagnostics;

namespace Agni.SpecQuality;

public static class SheetOutput
{
    public static string Text(ContractSheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        var text = new StringBuilder();
        LibraryAssumption[] trusted = [.. sheet.LibraryAssumptions.Where(static p => p.Verdict != "Guarded")];
        LibraryAssumption[] guarded = [.. sheet.LibraryAssumptions.Where(static p => p.Verdict == "Guarded")];
        if (sheet.Refinement is { } refinement)
        {
            text.Append("refines ").Append(refinement.Target).Append('\n');
        }

        text.Append(CultureInfo.InvariantCulture, $"Contract sheet for {ShownPaths.Source(sheet.Path)}: {Count(sheet.Functions.Count, "function")}, ");
        if (sheet.Interfaces.Count > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"{Count(sheet.Interfaces.Count, "interface")}, ");
        }

        List<SheetTypeFact> unused = [.. sheet.RulesOutsideTypeFacts()];
        text.Append(CultureInfo.InvariantCulture, $"{Count(sheet.TypeFacts.Count, "type rule")}, ");
        text.Append(CultureInfo.InvariantCulture, $"{Count(unused.Count, "unused type rule")}, ");
        text.Append(CultureInfo.InvariantCulture, $"{Count(sheet.KeeperRules.Count, "keeper rule")}, ");
        text.Append(CultureInfo.InvariantCulture, $"{Count(sheet.Foreign.Count, ".NET binding")}");
        if (trusted.Length > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $", {Count(trusted.Length, "library promise")} taken on trust");
        }

        if (guarded.Length > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $", {Count(guarded.Length, "Guarded library promise")} checked at run time");
        }

        if (sheet.DatabaseCommands.Count > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $", {Count(sheet.DatabaseCommands.Count, "database command")}");
        }

        text.Append(".\n");
        int number = 0;
        foreach (SheetFunction function in sheet.Functions)
        {
            number++;
            text.Append(CultureInfo.InvariantCulture, $"\n{number}. {function.Name}\n");
            EntryText(text, function, "   ", interfaceMember: false);
        }

        if (sheet.Interfaces.Count > 0)
        {
            text.Append("\nInterfaces:\n");
            foreach (SheetInterface iface in sheet.Interfaces)
            {
                text.Append("   ").Append(iface.Header).Append('\n');
                foreach (SheetFunction member in iface.Members)
                {
                    EntryText(text, member, "      ", interfaceMember: true);
                }
            }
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
                IReadOnlyList<string> uses = fact.TextUses;
                if (uses.Count > 0)
                {
                    text.Append("     Applies to: ").Append(string.Join("; ", uses)).Append('\n');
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

        foreach (IGrouping<string, SheetTypeFact> keeper in sheet.KeeperRules.GroupBy(static rule => rule.Name, StringComparer.Ordinal))
        {
            text.Append("\nkeeper ").Append(keeper.Key).Append('\n');
            foreach (SheetTypeFact rule in keeper)
            {
                text.Append("   ").Append(rule.Text).Append('\n');
                text.Append("   Reading. ").Append(rule.Reading).Append('\n');
                Calls(text, "     ", rule.Helpers);
            }
        }

        if (trusted.Length > 0)
        {
            text.Append("\nLibrary promises taken on trust:\n");
            foreach (LibraryAssumption assumption in trusted)
            {
                text.Append("   ").Append(assumption.Reading).Append('\n');
            }
        }

        if (guarded.Length > 0)
        {
            text.Append("\nGuarded library promises checked at run time:\n");
            foreach (LibraryAssumption promise in guarded)
            {
                text.Append("   ").Append(promise.Reading).Append('\n');
            }
        }

        JsonNameSheet.WriteText(text, sheet.JsonNames);
        DatabaseSheet.WriteText(text, sheet.DatabaseCommands);
        TableLineSheet.WriteText(text, sheet.TableLines);
        StaticLineSheet.WriteText(text, sheet.StaticLines);
        text.Append(CultureInfo.InvariantCulture, $"\nTaken on trust: {sheet.AssumptionCount - guarded.Length} ");
        if (trusted.Length > 0)
        {
            string[] parts =
            [
                .. sheet.Foreign.Count > 0 ? [Count(sheet.Foreign.Count, ".NET binding")] : Array.Empty<string>(),
                .. sheet.ProofHoles > 0 ? [Count(sheet.ProofHoles, "proof hole")] : Array.Empty<string>(),
                .. sheet.AcceptedLowerCount > 0 ? [Count(sheet.AcceptedLowerCount, "accepted lower verdict")] : Array.Empty<string>(),
                Count(trusted.Length, "library promise"),
            ];
            text.Append('(').Append(parts.Length == 1 ? parts[0] : string.Join(", ", parts[..^1]) + " and " + parts[^1]).Append(").");
            return text.ToString();
        }

        text.Append(sheet.ProofHoles == 0 && sheet.AcceptedLowerCount == 0
            ? "(one for each .NET binding)."
            : "(one for each .NET binding, proof hole and accepted lower verdict).");
        return text.ToString();
    }

    private static void EntryText(StringBuilder text, SheetFunction function, string indent, bool interfaceMember)
    {
        foreach (string intent in function.Intent)
        {
            text.Append(indent).Append(intent).Append('\n');
        }

        text.Append(indent).Append(function.Header).Append('\n');
        foreach (string member in function.KeepsPromisesOf)
        {
            text.Append(indent).Append(PlainReading.KeepsPromiseOf(member)).Append('\n');
        }

        foreach (SheetPromise promise in function.Promises.Concat(function.InheritedPromises))
        {
            string margin = indent + "    ";
            text.Append(margin).Append(promise.DisplayText?.Replace("\n", "\n" + margin, StringComparison.Ordinal) ?? promise.Text).Append('\n');
            if (interfaceMember)
            {
                text.Append(indent).Append("      Reading. ").Append(promise.Reading).Append('\n');
            }

            if (promise.Verdict == Verdict.Bounded && promise.Bound is { } bound)
            {
                text.Append(CultureInfo.InvariantCulture, $"{indent}      Bounded: no input breaks it while loops run at most {bound} times and recursive calls nest at most {bound} deep\n");
            }

            if (promise.Broken is { } broken)
            {
                text.Append(indent).Append("      Broken: fails when run as ").Append(broken).Append('\n');
            }

            Calls(text, indent + "      ", promise.Helpers);
        }

        if (function.Twin is { } twin)
        {
            text.Append(indent).Append("    ").Append(twin.Reading).Append(" (").Append(twin.Verdict);
            if (twin.Bound is { } limit)
            {
                text.Append(CultureInfo.InvariantCulture, $" {limit}");
            }

            text.Append(")\n");
            if (twin.RuntimeNote is { } note)
            {
                text.Append(indent).Append("      ").Append(note).Append('\n');
            }

            if (twin.Broken is { } inputs)
            {
                text.Append(indent).Append("      Broken: fails when run as ").Append(inputs).Append('\n');
            }

            if (twin.Reason is { Length: > 0 } reason)
            {
                text.Append(indent).Append("      ").Append(reason).Append('\n');
            }
        }

        LabelSheet.WriteText(text, function.Labels, indent);
        if (!interfaceMember)
        {
            text.Append(indent).Append("Reading. ").Append(function.Reading).Append('\n');
        }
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

    public static void Write(Utf8JsonWriter writer, ContractSheet sheet, bool forBaseline = false)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(sheet);
        writer.WriteNumber("sheetVersion", ContractSheet.SheetVersion);
        if (forBaseline)
        {
            writer.WriteBoolean("providerPromises", true);
            writer.WriteBoolean("checksPromiseText", true);
            LabelSheet.WriteMark(writer, sheet);
        }
        if (sheet.Refinement is { } refinement)
        {
            writer.WriteString("refines", refinement.Target);
        }

        writer.WriteStartArray("functions");
        foreach (SheetFunction function in sheet.Functions)
        {
            WriteEntry(writer, function, sheet.Path, forBaseline);
        }

        writer.WriteEndArray();
        writer.WriteStartArray("interfaces");
        foreach (SheetInterface iface in sheet.Interfaces)
        {
            writer.WriteStartObject();
            writer.WriteString("name", iface.Name);
            writer.WriteString("header", iface.Header);
            writer.WriteStartArray("members");
            foreach (SheetFunction member in iface.Members)
            {
                WriteEntry(writer, member, sheet.Path, forBaseline);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("foreign");
        foreach (SheetForeign binding in sheet.Foreign)
        {
            writer.WriteStartObject();
            writer.WriteString("name", binding.Name);
            writer.WriteString("file", ShownPaths.Source(sheet.Path));
            writer.WriteString("type", binding.TypeName);
            writer.WriteString("header", binding.Header);
            writer.WriteString("reading", binding.Reading);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        WriteTypeFacts(writer, "typeFacts", sheet.TypeFacts, sheet.Path, true);
        if (sheet.DeclaredTypeRules.Count > 0)
        {
            WriteTypeFacts(writer, "declaredTypeRules", sheet.DeclaredTypeRules, sheet.Path, false);
        }

        if (sheet.KeeperRules.Count > 0)
        {
            WriteTypeFacts(writer, "keeperRules", sheet.KeeperRules, sheet.Path, false);
        }

        if (sheet.ProofHoles > 0)
        {
            writer.WriteNumber("proofHoles", sheet.ProofHoles);
        }

        JsonNameSheet.Write(writer, sheet.JsonNames);
        DatabaseSheet.Write(writer, sheet.DatabaseCommands, forBaseline);
        TableLineSheet.Write(writer, sheet.TableLines, forBaseline);
        StaticLineSheet.Write(writer, sheet.StaticLines, forBaseline);
        if (forBaseline)
        {
            LibraryAssumption.Write(writer, sheet.LibraryAssumptions);
            writer.WriteNumber("assumptionCount", sheet.AssumptionCount);
            return;
        }

        LibraryAssumption[] guarded = [.. sheet.LibraryAssumptions.Where(static p => p.Verdict == "Guarded")];
        LibraryAssumption.Write(writer, [.. sheet.LibraryAssumptions.Where(static p => p.Verdict != "Guarded")]);
        LibraryAssumption.Write(writer, guarded, "guardedLibraryPromises");
        writer.WriteNumber("assumptionCount", sheet.AssumptionCount - guarded.Length);
    }

    private static void WriteEntry(Utf8JsonWriter writer, SheetFunction function, string path, bool forBaseline)
    {
        writer.WriteStartObject();
        writer.WriteString("name", function.Name);
        writer.WriteString("file", ShownPaths.Source(path));
        writer.WriteStartArray("intent");
        foreach (string intent in function.Intent)
        {
            writer.WriteStringValue(intent);
        }

        writer.WriteEndArray();
        if (forBaseline && function.ApprovalIntent is { } intentText)
        {
            writer.WriteString("approvedIntent", intentText);
        }

        writer.WriteString("header", function.Header);
        if (function.KeepsPromisesOf.Count > 0)
        {
            writer.WriteStartArray("keepsPromisesOf");
            foreach (string member in function.KeepsPromisesOf)
            {
                writer.WriteStringValue(member);
            }

            writer.WriteEndArray();
        }

        writer.WriteStartArray("promises");
        foreach (SheetPromise promise in forBaseline ? function.Promises.Concat(function.ProviderPromises) : function.Promises)
        {
            writer.WriteStartObject();
            writer.WriteString("kind", promise.Kind);
            writer.WriteString("file", ShownPaths.Source(path));
            writer.WriteString("text", promise.Text);
            writer.WriteString("verdict", Verdicts.Name(promise.Verdict));
            if (promise.Verdict == Verdict.Bounded && promise.Bound is { } bound)
            {
                writer.WriteNumber("bound", bound);
            }
            writer.WriteString("reading", promise.Reading);
            if (promise.InheritedFrom is { } origin)
            {
                writer.WriteString("inheritedFrom", origin);
            }

            if (promise.FromInterface)
            {
                writer.WriteBoolean("fromInterface", true);
            }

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
                if (forBaseline)
                {
                    writer.WriteString("textKey", PromiseTextKey.Bind(key, promise.Text));
                }

                Helpers(writer, promise.Helpers);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        LabelSheet.Write(writer, function.Labels, forBaseline);
        if (!forBaseline && function.InheritedPromises.Count > 0)
        {
            WriteInherited(writer, function.InheritedPromises);
        }

        if (function.Twin is { } twin)
        {
            writer.WriteStartObject("twin");
            writer.WriteString("target", twin.Target);
            writer.WriteString("verdict", twin.Verdict);
            writer.WriteString("reading", twin.Reading);
            if (twin.Bound is { } bound)
            {
                writer.WriteNumber("bound", bound);
            }

            if (twin.RuntimeNote is { } note)
            {
                writer.WriteString("runtimeNote", note);
            }

            if (twin.Broken is { } inputs)
            {
                writer.WriteString("broken", inputs);
            }

            if (twin.Reason is { Length: > 0 } reason)
            {
                writer.WriteString("reason", reason);
            }

            writer.WriteEndObject();
        }

        string reading = function.KeepsPromisesOf.Count == 0 ? function.Reading
            : string.Join(". ", function.KeepsPromisesOf.Select(PlainReading.KeepsPromiseOf)) + ". " + function.Reading;
        writer.WriteString("reading", reading);
        writer.WriteEndObject();
    }

    private static void WriteInherited(Utf8JsonWriter writer, IReadOnlyList<SheetPromise> promises)
    {
        writer.WriteStartArray("inheritedPromises");
        foreach (SheetPromise promise in promises)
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
            writer.WriteString("inheritedFrom", promise.InheritedFrom);
            if (promise.Broken is { } broken)
            {
                writer.WriteString("broken", broken);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteTypeFacts(Utf8JsonWriter writer, string field, IReadOnlyList<SheetTypeFact> facts, string path, bool withUses)
    {
        writer.WriteStartArray(field);
        foreach (SheetTypeFact fact in facts)
        {
            writer.WriteStartObject();
            writer.WriteString("name", fact.Name);
            writer.WriteString("file", ShownPaths.Source(path));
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
