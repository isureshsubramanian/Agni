using Agni.Metadata;
using Agni.Metadata.Foreign;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class ReferencePack
{
    public const string Target = "net11.0";

    private static readonly SemaphoreSlim OpenOnce = new(1, 1);
    private static ReferenceSet? _opened;

    public static string DotnetRoot =>
        ProcessRun.DotnetRoot() ?? throw new CheckFailedException("The .NET folder was not found.");

    public static string Folder
    {
        get
        {
            ReferenceFolderResult result = ReferenceFolders.Locate(DotnetRoot, Target);
            Check.True(result.Found, result.Problem ?? "no folder");
            return result.Folder!;
        }
    }

    public static async Task<ReferenceSet> OpenAsync(CancellationToken cancellationToken)
    {
        await OpenOnce.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _opened ??= await ReferenceSet.OpenAsync(Folder, cancellationToken).ConfigureAwait(false);
            return _opened;
        }
        finally
        {
            OpenOnce.Release();
        }
    }

    public static async Task<IReadOnlyList<ForeignMember>> MembersAsync(string type, string member, CancellationToken cancellationToken)
    {
        ReferenceSet references = await OpenAsync(cancellationToken).ConfigureAwait(false);
        MemberLookupResult result = ForeignLookup.FindMembers(references, type, member);
        Check.True(result.Found, result.Problem ?? "not found");
        return result.Members;
    }

    public static ForeignMember Single(IEnumerable<ForeignMember> members, string described)
    {
        ForeignMember[] matching = [.. members.Where(m => m.Describe() == described)];
        if (matching.Length != 1)
        {
            Check.Fail($"expected exactly one member described as <{described}> among:{Environment.NewLine}{string.Join(Environment.NewLine, members.Select(static m => m.Describe()))}");
        }

        return matching[0];
    }
}
