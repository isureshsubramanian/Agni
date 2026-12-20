using System.Text;
using Agni.Diagnostics;
using Agni.Emit;

namespace Agni.Cli;

public sealed record ProjectPackage(string Name, string Version);

public sealed record ProjectFile(
    string Path,
    string? Name,
    string? Version,
    TargetProfile Target,
    string Kind,
    IReadOnlyList<ProjectPackage> Packages);

public sealed record ProjectFileReading(ProjectFile? Project, IReadOnlyList<Diagnostic> Diagnostics)
{
    public bool Succeeded => Project is not null;
}

public static class ProjectFileReader
{
    public const string FileName = "agni.toml";

    public const string PackagesSection = "packages";

    public const string ProgramKind = "program";

    public const string LibraryKind = "library";

    private const int LongestName = 64;

    private static readonly UTF8Encoding Utf8NoMark = new(false, true);

    private static readonly string[] Keys = ["name", "version", "target", "kind"];

    public static string? Find(string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        string? folder;
        try
        {
            folder = Path.GetDirectoryName(Path.GetFullPath(sourcePath));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return null;
        }

        while (!string.IsNullOrEmpty(folder))
        {
            string candidate = Path.Combine(folder, FileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            folder = Path.GetDirectoryName(folder);
        }

        return null;
    }

    public static string ShownPath(string sourcePath, string projectPath)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(projectPath);
        string near = Path.Join(Path.GetDirectoryName(sourcePath) ?? string.Empty, FileName);
        return ShownPaths.Slashes(string.Equals(Path.GetFullPath(near), projectPath, StringComparison.Ordinal) ? near : projectPath);
    }

    public static ProjectFileReading Read(string path, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(bytes);
        string text;
        try
        {
            text = Utf8NoMark.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            SourceFile empty = new(path, string.Empty);
            return new ProjectFileReading(null, [Problem(DiagnosticCodes.ProjectFileLineNotUnderstood, empty, 0, 0,
                "agni.toml is not valid UTF-8 text. Save it as UTF-8.")]);
        }

        return Read(path, text);
    }

    public static ProjectFileReading Read(string path, string text)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }

        var file = new SourceFile(path, text);
        var state = new ReadState(file);
        for (int line = 1; line <= file.LineCount; line++)
        {
            TextSpan span = file.GetLineSpan(line);
            ReadLine(state, span.Start, LineEnd(text, span));
        }

        if (state.Diagnostics.Count > 0)
        {
            return new ProjectFileReading(null, state.Diagnostics);
        }

        var project = new ProjectFile(
            path,
            state.Values.GetValueOrDefault("name"),
            state.Values.GetValueOrDefault("version"),
            state.Target,
            state.Values.GetValueOrDefault("kind") ?? ProgramKind,
            state.Packages);
        return new ProjectFileReading(project, []);
    }

    public static bool IsProjectName(string? name) =>
        name is { Length: > 0 and <= LongestName }
        && char.IsAsciiLetter(name[0])
        && name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_');

    public static bool IsProjectVersion(string? version)
    {
        if (version is null)
        {
            return false;
        }

        string[] parts = version.Split('.');
        return parts.Length == 3 && parts.All(IsWholeNumber);
    }

    public static bool IsExactPackageVersion(string? version)
    {
        if (string.IsNullOrEmpty(version))
        {
            return false;
        }

        int dash = version.IndexOf('-', StringComparison.Ordinal);
        string numbers = dash < 0 ? version : version[..dash];
        string[] parts = numbers.Split('.');
        if (parts.Length is < 3 or > 4 || !parts.All(IsWholeNumber))
        {
            return false;
        }

        if (dash < 0)
        {
            return true;
        }

        string label = version[(dash + 1)..];
        return label.Split('.').All(static part => part.Length > 0 && part.All(static c => char.IsAsciiLetterOrDigit(c) || c == '-'));
    }

    private static bool IsWholeNumber(string part) =>
        part.Length is > 0 and <= 9
        && part.All(char.IsAsciiDigit)
        && (part.Length == 1 || part[0] != '0');

    private static int LineEnd(string text, TextSpan span)
    {
        int end = span.End;
        while (end > span.Start && (text[end - 1] == '\n' || text[end - 1] == '\r'))
        {
            end--;
        }

        return end;
    }

    private static void ReadLine(ReadState state, int start, int end)
    {
        string text = state.File.Text;
        int first = SkipSpaces(text, start, end);
        int last = end;
        while (last > first && IsSpace(text[last - 1]))
        {
            last--;
        }

        if (first == last || text[first] == '#')
        {
            return;
        }

        if (text[first] == '[')
        {
            ReadSection(state, first, last);
            return;
        }

        int keyEnd = first;
        while (keyEnd < last && IsKeyCharacter(text[keyEnd]))
        {
            keyEnd++;
        }

        int equals = SkipSpaces(text, keyEnd, last);
        if (keyEnd == first || equals >= last || text[equals] != '=')
        {
            state.Add(DiagnosticCodes.ProjectFileLineNotUnderstood, first, last,
                "This line is not a setting. Write a setting as key = \"text\", a section as [packages], or a comment starting with #.");
            return;
        }

        string key = text[first..keyEnd];
        int valueStart = SkipSpaces(text, equals + 1, last);
        string? value = ReadQuotedText(state, valueStart, last);
        if (value is null)
        {
            return;
        }

        if (state.InPackages)
        {
            AddPackage(state, key, first, keyEnd, value, valueStart, last);
        }
        else
        {
            AddSetting(state, key, first, keyEnd, value, valueStart, last);
        }
    }

    private static void ReadSection(ReadState state, int first, int last)
    {
        string text = state.File.Text;
        if (text[last - 1] != ']')
        {
            state.Add(DiagnosticCodes.ProjectFileLineNotUnderstood, first, last,
                "A section header ends with ], as in [packages].");
            return;
        }

        string name = text[(first + 1)..(last - 1)].Trim(' ', '\t');
        if (!string.Equals(name, PackagesSection, StringComparison.Ordinal))
        {
            state.Add(DiagnosticCodes.ProjectFileUnknownSection, first, last,
                $"'[{name}]' is not a section of agni.toml. The only section is [packages].");
            return;
        }

        if (state.PackagesLine is int earlier)
        {
            state.Add(DiagnosticCodes.ProjectFileWrittenTwice, first, last,
                $"The section [packages] is already written on line {earlier}. Keep one [packages] section.");
            return;
        }

        state.PackagesLine = state.File.GetPosition(first).Line;
        state.InPackages = true;
    }

    private static string? ReadQuotedText(ReadState state, int valueStart, int last)
    {
        string text = state.File.Text;
        const string Hint = "Write the value as one text in double quotes, as in version = \"1.0.0\".";
        if (valueStart >= last)
        {
            state.Add(DiagnosticCodes.ProjectFileValueNotText, valueStart, valueStart, "The value is missing. " + Hint);
            return null;
        }

        if (text[valueStart] != '"')
        {
            state.Add(DiagnosticCodes.ProjectFileValueNotText, valueStart, last, "The value is not in double quotes. " + Hint);
            return null;
        }

        int close = text.IndexOf('"', valueStart + 1, last - valueStart - 1);
        if (close < 0)
        {
            state.Add(DiagnosticCodes.ProjectFileValueNotText, valueStart, last, "The text is not closed with a double quote. " + Hint);
            return null;
        }

        if (close + 1 < last)
        {
            state.Add(DiagnosticCodes.ProjectFileValueNotText, close + 1, last,
                "Nothing may follow the closing double quote. Put a comment on a line of its own.");
            return null;
        }

        string value = text[(valueStart + 1)..close];
        if (value.Contains('\\', StringComparison.Ordinal))
        {
            state.Add(DiagnosticCodes.ProjectFileValueNotText, valueStart, close + 1,
                "A backslash is not allowed in an agni.toml value. " + Hint);
            return null;
        }

        return value;
    }

    private static void AddSetting(ReadState state, string key, int keyStart, int keyEnd, string value, int valueStart, int valueEnd)
    {
        if (!Keys.Contains(key, StringComparer.Ordinal))
        {
            state.Add(DiagnosticCodes.ProjectFileUnknownKey, keyStart, keyEnd,
                $"'{key}' is not a setting of agni.toml. The settings are name, version, target and kind; packages go under [packages].");
            return;
        }

        if (state.KeyLines.TryGetValue(key, out int earlier))
        {
            state.Add(DiagnosticCodes.ProjectFileWrittenTwice, keyStart, keyEnd,
                $"'{key}' is already set on line {earlier}. Keep one of the two lines.");
            return;
        }

        state.KeyLines[key] = state.File.GetPosition(keyStart).Line;
        switch (key)
        {
            case "name" when !IsProjectName(value):
                state.Add(DiagnosticCodes.ProjectNameInvalid, valueStart, valueEnd,
                    $"'{value}' is not a project name. Start with an English letter and use only English letters, digits and underscores, at most 64 characters, as in shop.");
                return;
            case "version" when !IsProjectVersion(value):
                state.Add(DiagnosticCodes.ProjectVersionInvalid, valueStart, valueEnd,
                    $"'{value}' is not a project version. Write three whole numbers separated by dots, as in 1.0.0.");
                return;
            case "kind" when value is not (ProgramKind or LibraryKind):
                state.Add(DiagnosticCodes.ProjectKindInvalid, valueStart, valueEnd,
                    $"'{value}' is not a project kind. Write \"program\" or \"library\".");
                return;
            case "target":
                Outcome<TargetProfile> choice = TargetChoice.Choose(value);
                if (!choice.Succeeded)
                {
                    string supported = string.Join(", ", TargetProfiles.All.Select(static p => p.Moniker));
                    string problem = choice.Problems.Count > 0 ? choice.Problems[0] : $"'{value}' is not a supported target.";
                    string message = problem.Contains("Agni supports", StringComparison.Ordinal)
                        ? problem
                        : problem + " Agni supports " + supported + ".";
                    state.Add(DiagnosticCodes.ProjectTargetUnsupported, valueStart, valueEnd, message);
                    return;
                }

                state.Target = choice.Value;
                break;
        }

        state.Values[key] = value;
    }

    private static void AddPackage(ReadState state, string name, int keyStart, int keyEnd, string version, int valueStart, int valueEnd)
    {
        if (!char.IsAsciiLetterOrDigit(name[0]) && name[0] != '_')
        {
            state.Add(DiagnosticCodes.ProjectFileLineNotUnderstood, keyStart, keyEnd,
                $"'{name}' is not a package name. A package name starts with an English letter, a digit or an underscore.");
            return;
        }

        if (state.PackageLines.TryGetValue(name, out int earlier))
        {
            state.Add(DiagnosticCodes.ProjectFileWrittenTwice, keyStart, keyEnd,
                $"The package '{name}' is already listed on line {earlier}. Keep one of the two lines.");
            return;
        }

        state.PackageLines[name] = state.File.GetPosition(keyStart).Line;
        if (!IsExactPackageVersion(version))
        {
            state.Add(DiagnosticCodes.PackageVersionNotExact, valueStart, valueEnd,
                $"'{version}' is not an exact version of the package '{name}'. Write one exact version, as in \"2.14.1\".");
            return;
        }

        state.Packages.Add(new ProjectPackage(name, version));
    }

    private static int SkipSpaces(string text, int index, int end)
    {
        while (index < end && IsSpace(text[index]))
        {
            index++;
        }

        return index;
    }

    private static bool IsSpace(char c) => c is ' ' or '\t';

    private static bool IsKeyCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.';

    private static Diagnostic Problem(DiagnosticCodeInfo code, SourceFile file, int start, int end, string message) =>
        new(code.Code, Severity.Error, message, new SourceLocation(file, TextSpan.FromBounds(start, end)));

    private sealed class ReadState(SourceFile file)
    {
        public SourceFile File { get; } = file;

        public List<Diagnostic> Diagnostics { get; } = [];

        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, int> KeyLines { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, int> PackageLines { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<ProjectPackage> Packages { get; } = [];

        public TargetProfile Target { get; set; } = TargetProfiles.Default;

        public bool InPackages { get; set; }

        public int? PackagesLine { get; set; }

        public void Add(DiagnosticCodeInfo code, int start, int end, string message) =>
            Diagnostics.Add(Problem(code, File, start, end, message));
    }
}
