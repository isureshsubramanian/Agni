using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

namespace Agni.Cli;

internal sealed record NativeWarning(string Code, string Member, string Text, string? Library);

internal sealed record AcceptedWarning(string Library, string Code, string Member);

internal static partial class NativeWarnings
{
    public static IReadOnlyList<AcceptedWarning> Accepted { get; } =
    [
        new("Microsoft.Data.SqlClient.Extensions.Abstractions", "IL2026", "Microsoft.Data.SqlClient.SqlAuthenticationProviderRegistry.EnsureBootstrapped(Func`2<String,Object>,Func`1<Assembly>)"),
        new("Microsoft.Data.SqlClient.Extensions.Abstractions", "IL3050", "Microsoft.Data.SqlClient.SqlAuthenticationProviderRegistry.EnsureBootstrapped(Func`2<String,Object>,Func`1<Assembly>)"),
        new("Microsoft.Data.SqlClient", "IL2026", "Microsoft.Data.SqlClient.SqlConfigurableRetryLogicLoader.AssemblyLoadContext_Resolving(AssemblyLoadContext,AssemblyName)"),
        new("Microsoft.Data.SqlClient", "IL2026", "Microsoft.Data.SqlClient.SqlConfigurableRetryLogicLoader.AssemblyResolver(AssemblyName)"),
        new("Microsoft.Data.SqlClient", "IL2026", "Microsoft.Data.SqlClient.SqlConfigurableRetryLogicLoader.TypeResolver(Assembly,String,Boolean)"),
        new("Microsoft.Data.SqlClient", "IL2057", "Microsoft.Data.SqlClient.SqlConfigurableRetryLogicLoader.LoadType(String)"),
        new("Microsoft.Data.SqlClient", "IL2072", "Microsoft.Data.SqlClient.SqlConfigurableRetryLogicLoader.ResolveRetryLogicProvider(String,String,SqlRetryLogicOption)"),
        new("System.Configuration.ConfigurationManager", "IL2026", "System.Configuration.TypeUtil.GetImplicitType(String)"),
        new("System.Configuration.ConfigurationManager", "IL2057", "System.Configuration.TypeUtil.GetImplicitType(String)"),
        new("System.Configuration.ConfigurationManager", "IL2057", "System.Configuration.TypeUtil.GetType(String,Boolean)"),
        new("System.Configuration.ConfigurationManager", "IL2067", "System.Configuration.TypeUtil.CreateInstance(Type)"),
        new("System.Configuration.ConfigurationManager", "IL2070", "System.Configuration.TypeUtil.GetConstructor(Type,Type,Boolean)"),
        new("Microsoft.Data.SqlClient", "IL2057", "Microsoft.Data.SqlClient.SqlConnection.CheckGetExtendedUDTInfo(TdsTypeInfo,Boolean)"),
        new("Microsoft.Data.SqlClient", "IL2057", "Microsoft.Data.SqlClient.Server.SmiMetaData.Type.get"),
        new("Microsoft.Data.SqlClient", "IL2072", "Microsoft.Data.SqlClient.Server.BinaryOrderedUdtNormalizer.BinaryOrderedUdtNormalizer(Type)"),
        new("Microsoft.Data.SqlClient", "IL2072", "Microsoft.Data.SqlClient.Server.BinaryOrderedUdtNormalizer.DeNormalize(FieldInfo,Object,Stream)"),
        new("Microsoft.Data.SqlClient", "IL2072", "Microsoft.Data.SqlClient.Server.MetaDataUtilsSmi.SqlMetaDataToSmiExtendedMetaData(SqlMetaData)"),
        new("Microsoft.Data.SqlClient", "IL2072", "Microsoft.Data.SqlClient.Server.SerializationHelperSql9.Serialize(Stream,Object)"),
        new("Microsoft.Data.SqlClient", "IL2072", "Microsoft.Data.SqlClient.Server.SerializationHelperSql9.SizeInBytes(Object)"),
        new("Microsoft.Data.SqlClient", "IL2072", "Microsoft.Data.SqlClient.Server.ValueUtilsSmi.GetUdt_LengthChecked(ITypedGettersV3,Int32,SmiMetaData)"),
        new("Microsoft.Data.SqlClient", "IL2075", "Microsoft.Data.SqlClient.Server.ValueUtilsSmi.GetUdt_LengthChecked(ITypedGettersV3,Int32,SmiMetaData)"),
        new("Microsoft.Data.SqlClient", "IL2075", "Microsoft.Data.SqlClient.Server.ValueUtilsSmi.NullUdtInstance(SmiMetaData)"),
    ];

    private const string VersionQuestion = "xcode-select: error: tool 'xcodebuild' requires Xcode, but active developer directory";

    [GeneratedRegex(@"(?:warning|error) (IL\d{4}): (?:(\S[^:]*(?:\([^)]*\))?[^:]*): )?(.*?)(?: \[[^\]]*\])?$")]
    private static partial Regex Line();

    [GeneratedRegex(@"\b(?:warning|error)\b(?! IL\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex OtherLine();

    public static IReadOnlyList<NativeWarning> Read(string output, IReadOnlyList<string> libraries)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(libraries);
        var found = new List<NativeWarning>();
        Dictionary<string, string>? types = null;
        foreach (string line in Lines(output))
        {
            if (Line().Match(line) is { Success: true } match)
            {
                types ??= Types(libraries);
                string member = match.Groups[2].Value;
                found.Add(new NativeWarning(match.Groups[1].Value, member, match.Groups[3].Value, Owner(member, types)));
            }
        }

        return [.. found.Distinct()];
    }

    public static IReadOnlyList<string> Others(string output) =>
        [.. Lines(output).Where(static line => OtherLine().IsMatch(line) && !Line().IsMatch(line) && !line.StartsWith(VersionQuestion, StringComparison.Ordinal))];

    public static bool IsAccepted(NativeWarning warning) =>
        Accepted.Any(known => known.Library == warning.Library && known.Code == warning.Code && known.Member == warning.Member);

    public static IReadOnlyList<string> Problems(IReadOnlyList<NativeWarning> warnings, string program, string shownSource, IReadOnlyDictionary<string, string> packages)
    {
        var problems = new List<string>();
        foreach (IGrouping<string, NativeWarning> group in warnings.Where(static warning => !IsAccepted(warning)).GroupBy(static warning => warning.Library ?? string.Empty, StringComparer.Ordinal))
        {
            NativeWarning first = group.First();
            string details = $"{first.Member}: {first.Text} ({first.Code}{(group.Count() > 1 ? $", and {group.Count() - 1} more" : string.Empty)})";
            problems.Add(group.Key == program && group.FirstOrDefault(static warning => warning.Code == "IL3054") is { } growing
                ? $"A function of {shownSource} calls itself with a type that grows with every call, and a built program needs to know every type beforehand. Let the function call itself with the same types; agni run still runs it. .NET says: {growing.Text} ({growing.Code})"
                : group.Key == program
                ? $"{shownSource} calls something from .NET that looks up names or makes code while the program runs, and a built program cannot do that. Call something else; agni run still runs it. {Called(group, details)}"
                : packages.TryGetValue(group.Key, out string? package)
                    ? $"The package {package} cannot go into a built program: a part of it that this program uses looks up names or makes code while it runs, so it could fail later. Use another package or another version; agni run still runs it. .NET says: {details}"
                    : group.All(static warning => warning.Member.StartsWith("Agni.Runtime.LibraryHandle.", StringComparison.Ordinal))
                    ? "A package of this program opens one of Agni's own libraries, such as Agni.Redis, by itself, and a built program cannot do that. Open the library in your own program instead of through the package."
                    : $"A part of Agni or .NET that this program uses is not safe in a built program, so the program was not made. This is a mistake in Agni, not in your program. .NET says: {details}");
        }

        return problems;
    }

    private static string Called(IEnumerable<NativeWarning> warnings, string details)
    {
        string[] names = [.. warnings.SelectMany(static warning => QuotedName().Matches(warning.Text).Select(match => $"{match.Groups[1].Value} ({warning.Code})").Take(1)).Distinct(StringComparer.Ordinal)];
        return names.Length == 0 ? ".NET says: " + details : "It is this call: " + string.Join(", ", names) + ".";
    }

    [GeneratedRegex(@"'([A-Za-z_][^'\s]*\.[^']+\(.*?\))'", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedName();

    private static IEnumerable<string> Lines(string output) =>
        output.ReplaceLineEndings("\n").Split('\n').Select(static line => line.Trim()).Where(static line => line.Length > 0);

    private static string? Owner(string member, Dictionary<string, string> types)
    {
        int end = member.IndexOf('(', StringComparison.Ordinal);
        for (string name = end < 0 ? member : member[..end]; name.Length > 0;)
        {
            string plain = Plain(name);
            if (types.TryGetValue(plain, out string? library))
            {
                return library;
            }

            int dot = name.LastIndexOf('.');
            if (dot < 0)
            {
                return null;
            }

            name = name[..dot];
        }

        return null;
    }

    private static string Plain(string name)
    {
        var kept = new System.Text.StringBuilder(name.Length);
        int depth = 0;
        foreach (char c in name)
        {
            depth += c == '<' ? 1 : 0;
            if (depth == 0)
            {
                kept.Append(c is '/' or '+' ? '.' : c);
            }

            depth -= c == '>' && depth > 0 ? 1 : 0;
        }

        return ArityMark().Replace(kept.ToString(), string.Empty);
    }

    [GeneratedRegex(@"`\d+")]
    private static partial Regex ArityMark();

    private static Dictionary<string, string> Types(IReadOnlyList<string> libraries)
    {
        var types = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in libraries)
        {
            using FileStream stream = File.OpenRead(path);
            using var image = new PEReader(stream);
            if (!image.HasMetadata)
            {
                continue;
            }

            MetadataReader reader = image.GetMetadataReader();
            string library = Path.GetFileNameWithoutExtension(path);
            foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
            {
                types.TryAdd(Plain(FullName(reader, handle)), library);
            }
        }

        return types;
    }

    private static string FullName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        TypeDefinition type = reader.GetTypeDefinition(handle);
        string name = reader.GetString(type.Name);
        TypeDefinitionHandle outer = type.GetDeclaringType();
        string space = reader.GetString(type.Namespace);
        return !outer.IsNil ? FullName(reader, outer) + "." + name : space.Length == 0 ? name : space + "." + name;
    }
}
