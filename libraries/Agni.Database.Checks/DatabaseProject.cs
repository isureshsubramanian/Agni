using Agni.CheckedText;

namespace Agni.Database.Checks;

public sealed class DatabaseProject : IProjectLibrary
{
    private const string Credentials = "AGNI3769";
    private const string UnknownKey = "AGNI3765";
    private const string KindInvalid = "AGNI3766";
    private const string ChangesInvalid = "AGNI3767";
    private const string WrittenTwice = "AGNI3602";
    private const string InLibrary = "AGNI3764";
    private const string KindHint = "Set kind to \"sqlite\", \"postgresql\" or \"sqlserver\" under [database].";

    private static readonly string[] QueryRunningFunctions =
        ["query_to_xml", "query_to_xml_and_xmlschema", "ts_stat", "dblink", "dblink_exec"];

    public string Section => "database";

    public string SavedName => DatabaseDescription.FileName;

    public ApprovalWords Approval { get; } = new("databaseCommands", "database command", "command", "reads data", "changes data");

    public SettingsAnswer CheckSettings(SettingsQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        var problems = new List<SettingProblem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        DatabaseEngine? engine = null;
        bool changes = false;
        for (int i = 0; i < question.Settings.Count; i++)
        {
            LibrarySetting setting = question.Settings[i];
            if (IsCredential(setting.Name))
            {
                problems.Add(Credential(i));
            }
            else if (setting.Name is not ("kind" or "changes"))
            {
                string nearest = Distance(setting.Name, "kind") <= Distance(setting.Name, "changes") ? "kind" : "changes";
                problems.Add(new SettingProblem(UnknownKey, $"Use {nearest} here. The settings under [database] are kind and changes.", SettingPlace.Name, i));
            }
            else if (!seen.Add(setting.Name))
            {
                problems.Add(new SettingProblem(WrittenTwice, $"Keep one {setting.Name} setting under [database].", SettingPlace.Name, i));
            }
            else if (setting.Name == "kind")
            {
                engine = setting.IsText ? DatabaseDescription.EngineNamed(setting.Value) : null;
                if (engine is null)
                {
                    problems.Add(new SettingProblem(KindInvalid, KindHint, SettingPlace.Value, i));
                }
            }
            else if (!setting.IsText && setting.Value is "true" or "false")
            {
                changes = setting.Value == "true";
            }
            else
            {
                problems.Add(new SettingProblem(ChangesInvalid, "Write changes = true or changes = false.", SettingPlace.Value, i));
            }
        }

        if (!seen.Contains("kind"))
        {
            problems.Add(new SettingProblem(KindInvalid, KindHint, SettingPlace.Section, -1));
        }

        if (question.ForLibrary)
        {
            problems.Add(new SettingProblem(InLibrary,
                "A library cannot use a database. Remove [database] here and put it in the agni.toml of the program that uses the library.", SettingPlace.Section, -1));
        }

        return engine is not { } known || problems.Count > 0
            ? new SettingsAnswer(problems, new Dictionary<string, string>())
            : new SettingsAnswer([], new Dictionary<string, string> { ["kind"] = DatabaseDescription.KindName(known), ["changes"] = changes ? "true" : "false" })
            {
                Packages = [RunningDatabase.DriverPackage(known)],
                NeedsCultures = known == DatabaseEngine.SqlServer,
            };
    }

    public SettingProblem? CheckOutside(string name) => IsCredential(name) ? Credential(0) : null;

    public string? ReadSaved(string saved) => DatabaseDescription.Read(saved).Description?.ToText();

    public string Caution(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return QueryRunningFunctions.FirstOrDefault(name => NamesFunction(text, name)) is { } found
            ? $"Caution: it uses {found}, which runs its text value as a query, so the value decides what runs. Make sure only safe values reach it."
            : string.Empty;
    }

    private static bool IsCredential(string key) => key.ToLowerInvariant() is
        "address" or "url" or "database_url" or "database_test_url" or "password" or "connection_string" or "connection-string" or "connectionstring";

    private static SettingProblem Credential(int setting) => new(Credentials, "Put the connection address in DATABASE_URL.", SettingPlace.Name, setting);

    private static bool NamesFunction(string text, string name)
    {
        int at = 0;
        while ((at = text.IndexOf(name, at, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            int end = at + name.Length;
            if ((at == 0 || !IsIdentifierChar(text[at - 1])) && (end >= text.Length || !IsIdentifierChar(text[end])))
            {
                return true;
            }

            at = end;
        }

        return false;
    }

    private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    private static int Distance(string a, string b)
    {
        int[] previous = [.. Enumerable.Range(0, b.Length + 1)];
        for (int i = 1; i <= a.Length; i++)
        {
            int[] current = new int[b.Length + 1];
            current[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                current[j] = Math.Min(Math.Min(current[j - 1], previous[j]) + 1, previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            }

            previous = current;
        }

        return previous[b.Length];
    }
}
