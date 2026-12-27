using System.Text;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Cli;

public sealed record ProjectPackage(string Name, string Version);

public sealed record LibrarySection(string Package, IReadOnlyDictionary<string, string> Values)
{
    public IReadOnlyList<string> Packages { get; init; } = [];

    public bool NeedsCultures { get; init; }
}

public sealed record ProjectFile(
    string Path,
    string? Name,
    string? Version,
    TargetProfile Target,
    string Kind,
    IReadOnlyList<ProjectPackage> Packages)
{
    public LibrarySection? Library { get; init; }

    public string? Checks { get; init; }

    public string? Authors { get; init; }

    public string? Description { get; init; }

    public string? License { get; init; }

    public string? Repository { get; init; }
}

public sealed record ProjectFileReading(ProjectFile? Project, IReadOnlyList<Diagnostic> Diagnostics)
{
    public bool Succeeded => Project is not null;
}

public static partial class ProjectFileReader
{
    public const string FileName = "agni.toml";

    public const string PackagesSection = "packages";

    public const string ProgramKind = "program";

    public const string LibraryKind = "library";

    public const string StrictChecks = "strict";

    private const int LongestName = 64;

    private static readonly UTF8Encoding Utf8NoMark = new(false, true);

    private static readonly string[] Keys = ["name", "version", "target", "kind", "checks", "authors", "description", "license", "repository"];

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

    internal static async Task<ProjectFileReading> ReadWithSourcesAsync(
        string path, string shown, byte[] bytes, CancellationToken cancellationToken)
    {
        ProjectFileReading reading = Read(shown, bytes);
        if (!reading.Diagnostics.Any(static diagnostic => diagnostic.Code == DiagnosticCodes.ProjectDatabaseInLibrary.Code))
        {
            return reading;
        }

        try
        {
            foreach (string source in Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.agni"))
            {
                string text = await File.ReadAllTextAsync(source, Utf8NoMark, cancellationToken).ConfigureAwait(false);
                SyntaxTree tree = Parser.ParseSource(new SourceFile(source, text), cancellationToken);
                if (PackageUses.CollectWritten(tree).Any(static use => use.Name is { } name
                    && name != HandleLibrary.SqlPackage && HandleLibrary.DatabaseLibraries.Contains(name, StringComparer.Ordinal)))
                {
                    return Read(shown, bytes, usesSplitDatabase: true);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            throw new IOException("Agni could not read the library sources beside agni.toml.", exception);
        }

        return reading;
    }

    public static ProjectFileReading Read(string path, byte[] bytes) => Read(path, bytes, usesSplitDatabase: false);

    private static ProjectFileReading Read(string path, byte[] bytes, bool usesSplitDatabase)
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

        return Read(path, text, usesSplitDatabase);
    }

    public static ProjectFileReading Read(string path, string text) => Read(path, text, usesSplitDatabase: false);

    private static ProjectFileReading Read(string path, string text, bool usesSplitDatabase)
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

        bool libraryProject = state.Values.GetValueOrDefault("kind") == LibraryKind;
        bool splitDatabase = usesSplitDatabase && state.Library?.Package == HandleLibrary.SqlPackage;
        LibrarySection? library = ReadLibrary(state, libraryProject && !splitDatabase);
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
            state.Packages)
        {
            Library = library,
            Checks = state.Values.GetValueOrDefault("checks"),
            Authors = state.Values.GetValueOrDefault("authors"),
            Description = state.Values.GetValueOrDefault("description"),
            License = state.Values.GetValueOrDefault("license"),
            Repository = state.Values.GetValueOrDefault("repository"),
        };
        return new ProjectFileReading(project, []);
    }

    public static bool IsProjectName(string? name) =>
        name is { Length: > 0 and <= LongestName }
        && char.IsAsciiLetter(name[0])
        && name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_');

    public const int LongestPackageText = 4000;

    private static readonly string Web = "https:" + new string('/', 2);

    internal static bool IsLicense(string value)
    {
        if (value.Length is 0 or > 200)
        {
            return false;
        }

        var tokens = new List<string>();
        int i = 0;
        while (i < value.Length)
        {
            char c = value[i];
            if (c == ' ')
            {
                i++;
            }
            else if (c is '(' or ')')
            {
                tokens.Add(c.ToString());
                i++;
            }
            else
            {
                int start = i;
                while (i < value.Length && value[i] is not (' ' or '(' or ')'))
                {
                    i++;
                }

                tokens.Add(value[start..i]);
            }
        }

        int at = 0;
        return Expression(tokens, ref at, 0) && at == tokens.Count;
    }

    private static bool Expression(List<string> tokens, ref int at, int depth)
    {
        if (depth > 20 || !Term(tokens, ref at, depth))
        {
            return false;
        }

        while (at < tokens.Count && tokens[at] is "AND" or "OR")
        {
            at++;
            if (!Term(tokens, ref at, depth))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Term(List<string> tokens, ref int at, int depth)
    {
        if (at >= tokens.Count)
        {
            return false;
        }

        if (tokens[at] == "(")
        {
            at++;
            if (!Expression(tokens, ref at, depth + 1) || at >= tokens.Count || tokens[at] != ")")
            {
                return false;
            }

            at++;
            return true;
        }

        if (!IsLicenseId(tokens[at], allowPlus: true))
        {
            return false;
        }

        at++;
        if (at < tokens.Count && tokens[at] == "WITH")
        {
            at++;
            if (at >= tokens.Count || !IsLicenseId(tokens[at], allowPlus: false))
            {
                return false;
            }

            at++;
        }

        return true;
    }

    private static bool IsLicenseId(string token, bool allowPlus)
    {
        string id = allowPlus && token.EndsWith('+') ? token[..^1] : token;
        return id.Length > 0 && id is not ("AND" or "OR" or "WITH")
            && id.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.');
    }

    private static bool IsRepository(string value) =>
        value.Length <= 2000
        && Uri.TryCreate(value, UriKind.Absolute, out Uri? address)
        && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp)
        && !value.Any(char.IsWhiteSpace);

    private static bool HasUserPart(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out Uri? address) && address.UserInfo.Length > 0;

    internal static bool IsPackageText(string value)
    {
        if (value.Any(char.IsControl))
        {
            return false;
        }

        try
        {
            System.Xml.XmlConvert.VerifyXmlChars(value);
            return true;
        }
        catch (System.Xml.XmlException)
        {
            return false;
        }
    }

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
        if (state.InLibrary)
        {
            state.LibrarySettings.Add(new WrittenSetting(LibrarySettingAt(state, key, valueStart, last),
                TextSpan.FromBounds(first, keyEnd), TextSpan.FromBounds(valueStart, last), state.Diagnostics.Count));
            return;
        }

        if (!state.InPackages && RefusedOutside(state, key, first, keyEnd))
        {
            return;
        }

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
        if (name != PackagesSection && ProjectLibrary.OfSection(name) is { } library)
        {
            state.InPackages = false;
            state.InLibrary = true;
            if (state.Library is not null)
            {
                state.Add(DiagnosticCodes.ProjectDatabaseSectionRepeated, first, last, $"Keep one [{state.Library.Section}] section.");
            }
            else
            {
                state.Library = library;
                state.LibraryHeader = TextSpan.FromBounds(first, last);
            }

            return;
        }

        if (name != PackagesSection)
        {
            state.Add(DiagnosticCodes.ProjectFileUnknownSection, first, last,
                $"'[{name}]' is not a section of agni.toml. The sections are [packages]{string.Concat(ProjectLibrary.All.Select(static library => $" and [{library.Section}]"))}.");
            return;
        }

        state.InLibrary = false;
        state.InPackages = true;
        if (state.PackagesLine is int earlier)
        {
            state.Add(DiagnosticCodes.ProjectFileWrittenTwice, first, last,
                $"The section [packages] is already written on line {earlier}. Keep one [packages] section.");
            return;
        }

        state.PackagesLine = state.File.GetPosition(first).Line;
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
                $"'{key}' is not a setting of agni.toml. The settings are name, version, target, kind, checks, authors, description, license and repository; packages go under [packages].");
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
            case "authors" or "description" or "license" or "repository" when !IsPackageText(value):
                state.Add(DiagnosticCodes.ProjectFileValueNotText, valueStart, valueEnd,
                    $"'{key}' holds a control character or another character a package cannot hold. Write plain text on one line.");
                return;
            case "authors" or "description" when value.Length > LongestPackageText:
                state.Add(DiagnosticCodes.ProjectFileValueNotText, valueStart, valueEnd,
                    $"'{key}' is longer than {LongestPackageText} characters, which nuget.org refuses. Write a shorter text.");
                return;
            case "authors" or "description" when string.IsNullOrWhiteSpace(value):
                state.Add(DiagnosticCodes.ProjectFileValueNotText, valueStart, valueEnd,
                    $"'{key}' is empty. Write some text, as in {key} = \"{(key == "authors" ? "Asha Rao" : "Prices for a small shop.")}\".");
                return;
            case "license" when !IsLicense(value):
                state.Add(DiagnosticCodes.ProjectFileValueNotText, valueStart, valueEnd,
                    $"'{value}' is not an SPDX license expression. Write license names joined by AND, OR or WITH, such as MIT or Apache-2.0 OR MIT.");
                return;
            case "repository" when HasUserPart(value):
                state.Add(DiagnosticCodes.ProjectFileValueNotText, valueStart, valueEnd,
                    "The repository address holds a user name or password before '@'. A package is public, so write the address without them.");
                return;
            case "repository" when !IsRepository(value):
                state.Add(DiagnosticCodes.ProjectFileValueNotText, valueStart, valueEnd,
                    $"'{value}' is not a web address. Write the repository address starting with {Web}, as in {Web}example.com/shop.");
                return;
            case "kind" when value is not (ProgramKind or LibraryKind):
                state.Add(DiagnosticCodes.ProjectKindInvalid, valueStart, valueEnd,
                    $"'{value}' is not a project kind. Write \"program\" or \"library\".");
                return;
            case "checks" when value is not StrictChecks:
                state.Add(DiagnosticCodes.ProjectChecksInvalid, valueStart, valueEnd,
                    $"'{value}' is not a value of checks. Write \"strict\", or leave the line out.");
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

        if (Agni.Semantics.HandleLibrary.IsBundled(name) || string.Equals(name, Agni.Semantics.HandleLibrary.DatabasePackage, StringComparison.OrdinalIgnoreCase))
        {
            state.Add(DiagnosticCodes.ProjectFileValueNotText, keyStart, keyEnd,
                $"Remove the {name} line under [packages]. {name} comes with Agni.");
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

        public bool InLibrary { get; set; }

        public ProjectLibrary? Library { get; set; }

        public TextSpan LibraryHeader { get; set; }

        public List<WrittenSetting> LibrarySettings { get; } = [];

        public int? PackagesLine { get; set; }

        public void Add(DiagnosticCodeInfo code, int start, int end, string message) =>
            Diagnostics.Add(Problem(code, File, start, end, message));
    }
}
