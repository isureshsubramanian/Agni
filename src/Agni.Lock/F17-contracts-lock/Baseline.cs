using System.Text.Json;
using Agni.SpecQuality;

namespace Agni.Lock;

public sealed record AssistReviewItem(string Declaration, string Promise)
{
    public const string Field = "assistReview";

    public const string Status = "added by assist, waiting for review";

    public string Display => $"{Declaration}: {Promise} ({Status})";
}

public sealed record BaselinePromise(string Kind, string Text, Verdict Verdict)
{
    public string? InheritedFrom { get; init; }

    public bool AcceptedLower { get; init; }

    public int? Bound { get; init; }

    public bool FromInterface { get; init; }

    public string? Key { get; init; }

    public IReadOnlyList<BaselineHelper> Helpers { get; init; } = [];
}

public sealed record BaselineHelper(string Name, string Key);

public sealed record BaselineTypeFact(string Name, string Text)
{
    public string? Key { get; init; }

    public IReadOnlyList<BaselineHelper> Helpers { get; init; } = [];

    public IReadOnlyList<string>? Uses { get; init; }
}

public sealed record BaselineFunction(string Name, IReadOnlyList<BaselinePromise> Promises)
{
    public string? ApprovedIntent { get; init; }

    public string Header { get; init; } = string.Empty;
}

public sealed record Baseline(
    IReadOnlyList<BaselineFunction> Functions,
    IReadOnlyList<string> Foreign,
    int AssumptionCount)
{
    public string? Refines { get; init; }

    public bool ExamplesOnly { get; init; }

    public IReadOnlyDictionary<string, string> ApprovedExamples { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    public JsonElement? RejectedExamples { get; init; }

    public IReadOnlyList<BaselineFunction> InterfaceMembers { get; init; } = [];

    public IReadOnlyList<LibraryAssumption> LibraryAssumptions { get; init; } = [];

    public int ProofHoles { get; init; }

    public IReadOnlyList<BaselineTypeFact>? TypeFacts { get; init; }

    public IReadOnlyList<BaselineTypeFact>? DeclaredTypeRules { get; init; }

    public IReadOnlyList<BaselineTypeFact> KeeperRules { get; init; } = [];

    public IReadOnlyList<string> Important { get; init; } = [];

    public IReadOnlyList<AssistReviewItem> AssistReview { get; init; } = [];

    public IReadOnlyList<ReReviewFlag> Flags { get; init; } = [];

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Approvals { get; init; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, QualityRecord> Quality { get; init; } = new Dictionary<string, QualityRecord>(StringComparer.Ordinal);

    public IReadOnlyList<BaselineJsonType> JsonNames { get; init; } = [];

    public IReadOnlyList<BaselineLibraryText> LibraryTexts { get; init; } = [];

    public IReadOnlyList<BaselineMayUse> MayUse { get; init; } = [];

    public bool ProviderPromises { get; init; }

    public bool ChecksPromiseText { get; init; }

    public bool Sealed { get; init; }

    public ApprovalStamp? LastApproval { get; init; }

    public const string Extension = ".baseline.json";

    public static string PathFor(string sourcePath)
    {
        IReadOnlyList<string> paths = PathsFor(sourcePath);
        return paths.FirstOrDefault(ApprovalLock.BaselineMayExist) ?? paths[^1];
    }

    public static IReadOnlyList<string> PathsFor(string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        string full = Path.GetFullPath(sourcePath);
        int links = 0;
        var hops = new List<string>();
        string resolved = Resolve(full, sourceLeaf: true);
        if (hops.Count == 0)
        {
            return [Sidecar(sourcePath)];
        }

        StringComparer comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        return [.. hops.Append(resolved).Select(Sidecar).DistinctBy(Path.GetFullPath, comparer)];

        static string Sidecar(string path) => Path.ChangeExtension(path, null) + Extension;

        string Resolve(string path, bool sourceLeaf)
        {
            string root = Path.GetPathRoot(path)!;
            string current = root;
            string[] parts = path[root.Length..].Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            for (int index = 0; index < parts.Length; index++)
            {
                string part = parts[index];
                if (part == ".")
                {
                    continue;
                }

                if (part == "..")
                {
                    current = Path.GetDirectoryName(current) ?? current;
                    continue;
                }

                string candidate = Path.Combine(current, part);
                if (new FileInfo(candidate).LinkTarget is not { } target)
                {
                    current = candidate;
                    continue;
                }

                if (++links > 40)
                {
                    throw new IOException("The source path contains too many symbolic links.");
                }

                bool atSource = sourceLeaf && index == parts.Length - 1;
                if (atSource)
                {
                    hops.Add(hops.Count == 0 ? sourcePath : candidate);
                }

                current = Resolve(Path.IsPathRooted(target) ? target : Path.Combine(current, target), atSource);
            }

            return current;
        }
    }

    public static Task WriteTextAtomicallyAsync(string path, string text, string? readText, CancellationToken cancellationToken, bool approve = false) =>
        WriteBytesAtomicallyAsync(path, new System.Text.UTF8Encoding(false).GetBytes(ApprovalSeal.Apply(text, approve || readText is null)), readText, cancellationToken);

    public static async Task WriteBytesAtomicallyAsync(string path, byte[] bytes, string? readText, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(bytes);
        if (ApprovalLock.BaselineMayExist(path))
        {
            using var checkWrite = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        }

        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            string? current;
            try
            {
                current = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                current = null;
            }

            if (!string.Equals(current, readText, StringComparison.Ordinal))
            {
                throw new BaselineChangedException(
                    $"another command changed {Path.GetFileName(path)} while this one was working, so nothing was written. Run the command again");
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static bool IsOwnField(string name) =>
        name is "sheetVersion" or "functions" or "interfaces" or "foreign" or "assumptionCount"
            or "refines" or "providerPromises" or "checksPromiseText" or "typeFacts" or "declaredTypeRules"
            or "keeperRules" or "proofHoles" or "libraryAssumptions" or "important" or "reReview"
            or "assistReview" or "approvals" or "quality" or "rejectedExamples" or "approvedExamples" or "examplesOnly"
            or ApprovalSeal.Field or ApprovalStamp.Field
            or JsonNameSheet.Field or MayUseSheet.Field;

    internal static bool IsUnrelated(string text)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = int.MaxValue });
            JsonElement root = document.RootElement;
            return root.ValueKind switch
            {
                JsonValueKind.Object => root.EnumerateObject().Any() && !root.EnumerateObject().Any(static property =>
                    IsOwnField(property.Name) || LibraryTextApprovals.IsField(property.Name)),
                JsonValueKind.Array => root.GetArrayLength() > 0,
                JsonValueKind.String => root.GetString()!.Length > 0,
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => true,
                _ => false,
            };
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static (Baseline? Baseline, IReadOnlyList<string> Problems) Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var problems = new List<string>();
        try
        {
            using JsonDocument document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
            return ReadDocument(document.RootElement, problems);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            problems.Add("it is not valid JSON (" + exception.Message + ")");
            return (null, problems);
        }
    }

    private static (Baseline? Baseline, IReadOnlyList<string> Problems) ReadDocument(JsonElement root, List<string> problems)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            problems.Add("it is not a JSON object");
            return (null, problems);
        }

        bool? seal = ApprovalSeal.Fits(root);
        if (seal == false)
        {
            problems.Add(ApprovalSeal.Changed);
            return (null, problems);
        }

        ApprovalStamp? lastApproval = ApprovalStamp.Read(root, problems);

        if (!root.TryGetProperty("sheetVersion", out JsonElement version) || version.ValueKind != JsonValueKind.Number
            || !version.TryGetInt32(out int number) || number != ContractSheet.SheetVersion)
        {
            problems.Add("its \"sheetVersion\" is not 1");
        }

        string? refines = StringOf(root, "refines");
        if (root.TryGetProperty("refines", out _) && string.IsNullOrWhiteSpace(refines))
        {
            problems.Add("its \"refines\" must name a module");
        }

        bool providerPromises = HasFlag(root, "providerPromises");
        bool checksPromiseText = HasFlag(root, "checksPromiseText");
        if (root.TryGetProperty("checksPromiseText", out _) || root.TryGetProperty("providerPromises", out _))
        {
            if (!checksPromiseText)
            {
                problems.Add("its \"checksPromiseText\" must be true");
            }

            if (!providerPromises)
            {
                problems.Add("its \"providerPromises\" must be true");
            }
        }
        List<BaselineFunction> functions = ReadFunctions(root, problems, checksPromiseText);
        List<BaselineFunction> interfaceMembers = ReadInterfaceMembers(root, problems, checksPromiseText);
        List<string> foreign = ReadForeign(root, problems);
        List<BaselineTypeFact>? typeFacts = ReadTypeFacts(root, "typeFacts", problems);
        List<BaselineTypeFact>? declaredTypeRules = ReadTypeFacts(root, "declaredTypeRules", problems);
        List<BaselineTypeFact> keeperRules = ReadTypeFacts(root, "keeperRules", problems, keeperRules: true) ?? [];
        int holes = 0;
        if (root.TryGetProperty("proofHoles", out JsonElement holeCount)
            && (holeCount.ValueKind != JsonValueKind.Number || !holeCount.TryGetInt32(out holes) || holes < 0))
        {
            problems.Add("its \"proofHoles\" is not a whole number of 0 or more");
        }

        IReadOnlyList<LibraryAssumption> libraries = ReadLibraries(root, problems);
        IReadOnlyList<BaselineJsonType> jsonNames = JsonApprovals.Read(root, problems);
        IReadOnlyList<BaselineMayUse> mayUse = MayUseApprovals.Read(root, problems);
        IReadOnlyList<BaselineLibraryText> libraryTexts = LibraryTextApprovals.Read(root, [.. root.EnumerateObject().Select(static property => property.Name).Where(static name => !IsOwnField(name))], problems);
        int lower = functions.Sum(static f => f.Promises.Count(static p => p.AcceptedLower));
        int count = -1;
        if (!root.TryGetProperty("assumptionCount", out JsonElement assumptions) || assumptions.ValueKind != JsonValueKind.Number
            || !assumptions.TryGetInt32(out count) || count < 0)
        {
            problems.Add("its \"assumptionCount\" is not a whole number of 0 or more");
        }
        else if (count != foreign.Count + holes + lower + libraries.Count)
        {
            string binds = $"{foreign.Count} .NET binding{(foreign.Count == 1 ? string.Empty : "s")}";
            problems.Add(libraries.Count > 0 ? $"its assumptionCount is {count}, but the listed assumptions total {foreign.Count + holes + lower + libraries.Count}"
                : holes == 0 && lower == 0
                ? $"its \"assumptionCount\" is {count}, but it lists {binds} taken on trust"
                : $"its \"assumptionCount\" is {count}, but it lists {binds}, {holes} proof hole{(holes == 1 ? string.Empty : "s")} and {lower} accepted lower verdict{(lower == 1 ? string.Empty : "s")} taken on trust");
        }

        (IReadOnlyList<string> important, IReadOnlyList<ReReviewFlag> flags) = Importance.Read(root, problems);
        IReadOnlyList<AssistReviewItem> assistReview = ReadAssistReview(root, problems);
        var approvals = NamedApprovals.Read(root, problems);
        var quality = QualityRecord.Read(root, problems);
        if (root.TryGetProperty("rejectedExamples", out JsonElement rejections) && rejections.ValueKind != JsonValueKind.Null)
        {
            if (rejections.ValueKind != JsonValueKind.Array)
            {
                problems.Add("rejectedExamples must be a list");
            }
            else
            {
                foreach (JsonElement rejection in rejections.EnumerateArray())
                {
                    if (StringOf(rejection, "function") is not { Length: > 0 }
                        || StringOf(rejection, "reading") is not { Length: > 0 }
                        || StringOf(rejection, "fingerprint") is not { Length: 4 } fingerprint
                        || !fingerprint.All(static c => char.IsAsciiHexDigitLower(c)))
                    {
                        problems.Add("a rejected example needs function, reading and a four digit lowercase fingerprint");
                    }
                }
            }
        }
        var approvedExamples = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("approvedExamples", out JsonElement examples))
        {
            if (examples.ValueKind != JsonValueKind.Object)
            {
                problems.Add("approvedExamples must list the approved tests by name");
            }
            else
            {
                foreach (JsonProperty test in examples.EnumerateObject())
                {
                    if (test.Name.Length == 0 || test.Value.ValueKind != JsonValueKind.String
                        || !approvedExamples.TryAdd(test.Name, test.Value.GetString()!))
                    {
                        problems.Add("each approved example must have a unique test name and test text");
                    }
                }
            }
        }

        bool examplesOnly = HasFlag(root, "examplesOnly");
        if (root.TryGetProperty("examplesOnly", out _) && (!examplesOnly || functions.Count > 0
            || count != 0 || interfaceMembers.Count > 0 || typeFacts?.Count > 0 || declaredTypeRules?.Count > 0
            || keeperRules.Count > 0 || jsonNames.Count > 0 || libraryTexts.Count > 0 || refines is not null))
        {
            problems.Add("an examples-only baseline cannot contain approved contracts");
        }

        return problems.Count > 0
            ? (null, problems)
            : (new Baseline(functions, foreign, count) { Sealed = seal == true, LastApproval = lastApproval, ExamplesOnly = examplesOnly, ApprovedExamples = approvedExamples, ProviderPromises = providerPromises, ChecksPromiseText = checksPromiseText, Refines = refines, LibraryAssumptions = libraries, JsonNames = jsonNames, MayUse = mayUse, LibraryTexts = libraryTexts, InterfaceMembers = interfaceMembers, ProofHoles = holes, TypeFacts = typeFacts, DeclaredTypeRules = declaredTypeRules, KeeperRules = keeperRules, Important = important, Flags = flags, AssistReview = assistReview, Approvals = approvals, Quality = quality, RejectedExamples = root.TryGetProperty("rejectedExamples", out JsonElement rejected) ? rejected.Clone() : null }, problems);
    }

    private static List<AssistReviewItem> ReadAssistReview(JsonElement root, List<string> problems)
    {
        if (!root.TryGetProperty(AssistReviewItem.Field, out JsonElement list))
        {
            return [];
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            problems.Add("assistReview must be a list");
            return [];
        }

        var entries = new List<AssistReviewItem>();
        foreach (JsonElement entry in list.EnumerateArray())
        {
            if (StringOf(entry, "declaration") is { Length: > 0 } declaration
                && StringOf(entry, "promise") is { Length: > 0 } promise)
            {
                entries.Add(new AssistReviewItem(declaration, promise));
            }
            else
            {
                problems.Add("an assistReview entry needs a declaration and promise");
            }
        }

        return entries;
    }

    private static IReadOnlyList<LibraryAssumption> ReadLibraries(JsonElement root, List<string> problems)
    {
        var assumptions = new HashSet<LibraryAssumption>();
        if (!root.TryGetProperty("libraryAssumptions", out JsonElement list))
        {
            return [];
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            problems.Add("libraryAssumptions must be a list");
            return [];
        }

        foreach (JsonElement item in list.EnumerateArray())
        {
            if (StringOf(item, "library") is not { Length: > 0 } library
                || StringOf(item, "version") is not { Length: > 0 } version
                || StringOf(item, "function") is not { Length: > 0 } function
                || StringOf(item, "promise") is not { Length: > 0 } promise
                || StringOf(item, "verdict") is not { } verdict
                || verdict is not ("Proved" or "Guarded")
                || !assumptions.Add(new LibraryAssumption(library, version, function, promise, verdict)))
            {
                problems.Add("libraryAssumptions contains an invalid or duplicate library promise");
            }
        }

        return [.. assumptions];
    }

    private static List<BaselineFunction> ReadFunctions(JsonElement root, List<string> problems, bool checksPromiseText)
    {
        if (!root.TryGetProperty("functions", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
        {
            problems.Add("it has no \"functions\" list");
            return [];
        }

        return ReadEntries(list, null, problems, checksPromiseText);
    }

    private static List<BaselineFunction> ReadInterfaceMembers(JsonElement root, List<string> problems, bool checksPromiseText)
    {
        var members = new List<BaselineFunction>();
        if (!root.TryGetProperty("interfaces", out JsonElement list))
        {
            return members;
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            problems.Add("its \"interfaces\" is not a list");
            return members;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement item in list.EnumerateArray())
        {
            if (StringOf(item, "name") is not { Length: > 0 } name || name.Contains('.', StringComparison.Ordinal))
            {
                problems.Add("an interface in \"interfaces\" has no valid \"name\"");
                continue;
            }

            if (!names.Add(name))
            {
                problems.Add($"the interface {name} is listed twice");
            }

            if (!item.TryGetProperty("members", out JsonElement entries) || entries.ValueKind != JsonValueKind.Array)
            {
                problems.Add($"the interface {name} has no \"members\" list");
                continue;
            }

            members.AddRange(ReadEntries(entries, name, problems, checksPromiseText));
        }

        return members;
    }

    private static List<BaselineFunction> ReadEntries(JsonElement list, string? iface, List<string> problems, bool checksPromiseText)
    {
        var entries = new List<BaselineFunction>();
        string declaration = iface is null ? "function" : "interface member";
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement item in list.EnumerateArray())
        {
            string? name = StringOf(item, "name");
            if (name is null || name.Length == 0)
            {
                problems.Add(iface is null ? "a function in \"functions\" has no \"name\"" : $"a member of {iface} has no \"name\"");
                continue;
            }

            if (iface is not null && (!name.StartsWith(iface + ".", StringComparison.Ordinal)
                || name.Length == iface.Length + 1 || name.IndexOf('.', iface.Length + 1) >= 0))
            {
                problems.Add($"the interface member {name} needs a qualified name starting with {iface}.");
                continue;
            }

            if (!names.Add(name))
            {
                problems.Add($"the {declaration} {name} is listed twice");
            }

            string? header = StringOf(item, "header");
            if (header is null || header.Length == 0)
            {
                problems.Add($"the {declaration} {name} has no \"header\"");
                continue;
            }

            var promises = new List<BaselinePromise>();
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("promises", out JsonElement promiseList)
                || promiseList.ValueKind != JsonValueKind.Array)
            {
                problems.Add($"the {declaration} {name} has no \"promises\" list");
                continue;
            }

            foreach (JsonElement promise in promiseList.EnumerateArray())
            {
                string? kind = StringOf(promise, "kind");
                string? text = StringOf(promise, "text");
                string? verdictText = StringOf(promise, "verdict");
                if (kind is not ("requires" or "ensures") || text is null || !text.StartsWith(kind + " ", StringComparison.Ordinal))
                {
                    problems.Add($"a promise of {name} has no \"kind\" (requires or ensures) and a \"text\" that starts with it");
                    continue;
                }

                if (!Verdicts.TryParse(verdictText, out Verdict verdict))
                {
                    problems.Add($"the promise '{text}' of {name} has no \"verdict\" (Proved, Bounded, Tested or Guarded)");
                    continue;
                }

                bool acceptedLower = promise.TryGetProperty("acceptedLower", out JsonElement flag) && flag.ValueKind == JsonValueKind.True;
                int? bound = verdict == Verdict.Bounded && promise.TryGetProperty("bound", out JsonElement limit) && limit.ValueKind == JsonValueKind.Number
                    && limit.TryGetInt32(out int n) && n >= 1 ? n : null;
                string? key = StringOf(promise, "key");
                string? origin = StringOf(promise, "inheritedFrom");
                string? expected = PromiseTextKey.FromLegacyText(text, origin, requireContextFree: true,
                    canHaveFields: iface is null && name.Contains('.', StringComparison.Ordinal), out bool readable);
                bool hasTextKey = promise.TryGetProperty("textKey", out _);
                if (!readable)
                {
                    problems.Add($"the promise '{text}' of {name} could not be read");
                }
                else if (hasTextKey && !checksPromiseText)
                {
                    problems.Add($"the promise '{text}' of {name} has a text key but \"checksPromiseText\" is missing or false");
                }
                else if (checksPromiseText
                    ? key is not null && StringOf(promise, "textKey") != PromiseTextKey.Bind(key, text)
                        || key is null && (promise.TryGetProperty("key", out _) || hasTextKey)
                    : key is not null && expected is not null && key != expected)
                {
                    problems.Add(PromiseTextMismatch(name, text));
                }

                promises.Add(new BaselinePromise(kind, text, verdict) { FromInterface = HasFlag(promise, "fromInterface"), InheritedFrom = origin, AcceptedLower = acceptedLower, Bound = bound, Key = key, Helpers = ReadHelpers(promise, $"the promise '{text}' of {name}", problems) });
            }

            string? intent = StringOf(item, "approvedIntent");
            if (item.TryGetProperty("approvedIntent", out _) && intent is null)
            {
                problems.Add($"the approved description of {name} must be text");
            }

            entries.Add(new BaselineFunction(name, promises) { Header = header, ApprovedIntent = intent });
        }

        return entries;
    }

    internal static string PromiseTextMismatch(string name, string text) =>
        $"the key and text of the promise '{text}' of {name} do not agree";

    private static bool HasFlag(JsonElement element, string field) =>
        element.TryGetProperty(field, out JsonElement flag) && flag.ValueKind == JsonValueKind.True;

    private static List<string> ReadForeign(JsonElement root, List<string> problems)
    {
        var foreign = new List<string>();
        if (!root.TryGetProperty("foreign", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
        {
            problems.Add("it has no \"foreign\" list");
            return foreign;
        }

        foreach (JsonElement item in list.EnumerateArray())
        {
            string? type = StringOf(item, "type");
            string? header = StringOf(item, "header");
            if (type is null || header is null)
            {
                problems.Add("a .NET binding in \"foreign\" has no \"type\" and \"header\"");
                continue;
            }

            foreign.Add(ForeignKey(type, header));
        }

        return foreign;
    }

    private static List<BaselineTypeFact>? ReadTypeFacts(JsonElement root, string field, List<string> problems, bool keeperRules = false)
    {
        if (!root.TryGetProperty(field, out JsonElement list))
        {
            return null;
        }

        var facts = new List<BaselineTypeFact>();
        if (list.ValueKind != JsonValueKind.Array)
        {
            problems.Add($"its \"{field}\" is not a list");
            return facts;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        string noun = keeperRules ? "keeper rule" : "type fact";
        foreach (JsonElement item in list.EnumerateArray())
        {
            string? name = StringOf(item, "name");
            string? text = StringOf(item, "text");
            if (name is not { Length: > 0 } || text is not { Length: > 0 })
            {
                problems.Add($"a {noun} in \"{field}\" has no \"name\" and \"text\"");
                continue;
            }

            if (!keeperRules && !names.Add(name))
            {
                problems.Add($"the type fact {name} is listed twice");
                continue;
            }

            facts.Add(new BaselineTypeFact(name, text)
            {
                Key = StringOf(item, "key"),
                Helpers = ReadHelpers(item, $"the {noun} {name}", problems),
                Uses = ReadUses(item, name, problems),
            });
        }

        return facts;
    }

    private static List<BaselineHelper> ReadHelpers(JsonElement item, string owner, List<string> problems)
    {
        var helpers = new List<BaselineHelper>();
        if (!item.TryGetProperty("helpers", out JsonElement list))
        {
            return helpers;
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            problems.Add($"the \"helpers\" of {owner} is not a list");
            return helpers;
        }

        foreach (JsonElement helper in list.EnumerateArray())
        {
            if (StringOf(helper, "name") is not { Length: > 0 } name || StringOf(helper, "key") is not { Length: > 0 } key)
            {
                problems.Add($"a helper of {owner} has no \"name\" and \"key\"");
                continue;
            }

            helpers.Add(new BaselineHelper(name, key));
        }

        return helpers;
    }

    private static List<string>? ReadUses(JsonElement item, string name, List<string> problems)
    {
        if (!item.TryGetProperty("uses", out JsonElement list))
        {
            return null;
        }

        var uses = new List<string>();
        if (list.ValueKind != JsonValueKind.Array)
        {
            problems.Add($"the \"uses\" of the type fact {name} is not a list");
            return uses;
        }

        foreach (JsonElement use in list.EnumerateArray())
        {
            if (use.ValueKind != JsonValueKind.String || use.GetString() is not { Length: > 0 } place)
            {
                problems.Add($"a use of the type fact {name} is not a text");
                continue;
            }

            uses.Add(place);
        }

        return uses;
    }

    public static string ForeignKey(string type, string header) => "foreign \"" + type + "\" " + header;

    private static string? StringOf(JsonElement item, string property) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

public sealed class BaselineChangedException : IOException
{
    public BaselineChangedException()
    {
    }

    public BaselineChangedException(string message)
        : base(message)
    {
    }

    public BaselineChangedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
