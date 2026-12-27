namespace Agni.CheckedText;

public interface IProjectLibrary
{
    string Section { get; }

    string SavedName { get; }

    ApprovalWords Approval { get; }

    SettingsAnswer CheckSettings(SettingsQuestion question);

    SettingProblem? CheckOutside(string name);

    string? ReadSaved(string saved);

    string Caution(string text);
}

public sealed record ApprovalWords(string Field, string Name, string ShortName, string Reads, string Changes);

public sealed record LibrarySetting(string Name, string Value, bool IsText);

public sealed record SettingsQuestion(IReadOnlyList<LibrarySetting> Settings, bool ForLibrary);

public enum SettingPlace
{
    Section,

    Name,

    Value,
}

public sealed record SettingProblem(string Code, string Message, SettingPlace Place, int Setting);

public sealed record SettingsAnswer(IReadOnlyList<SettingProblem> Problems, IReadOnlyDictionary<string, string> Values)
{
    public IReadOnlyList<string> Packages { get; init; } = [];

    public bool NeedsCultures { get; init; }
}
