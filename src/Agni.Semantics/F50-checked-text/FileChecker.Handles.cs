using Agni.CheckedText;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private HandleLibrary[]? _handleLibraries;

    private HandleLibrary[] HandleLibraries => _handleLibraries ??=
        [.. PackageUses.CollectWritten(_tree).Select(static use => use.Name).OfType<string>().Distinct(StringComparer.Ordinal).Select(HandleLibrary.Find).OfType<HandleLibrary>()];

    private IEnumerable<HandleLibrary> UsableHandleLibraries =>
        HandleLibraries.Append(HandleLibrary.Find(HandleLibrary.DatabasePackage)).OfType<HandleLibrary>().Distinct();

    private static bool IsDatabaseTypeName(string name) => name is DatabaseTypes.DatabaseName or DatabaseTypes.ErrorName;

    private static string An(string noun) => ("aeiou".Contains(noun[0], StringComparison.OrdinalIgnoreCase) ? "an " : "a ") + noun;

    private static string ExampleOf(HandleFunction function) => function.Example ?? function.Name + "(...)";

    private bool IsOldForm(HandleLibrary library) => library.Package == HandleLibrary.DatabasePackage && !HandleLibraries.Contains(library);

    private string OpenNameOf(HandleLibrary library) =>
        IsOldForm(library) ? DatabaseTypes.OpenName : $"{library.Declaration.ModuleName}.{library.Declaration.OpenName}";

    private string TypeNameOf(HandleLibrary library, string name) => IsOldForm(library) ? name : $"{library.Declaration.ModuleName}.{name}";

    private static string SubjectOf(AgniType handle) => HandleLibrary.Of(handle)?.Declaration.Subject ?? "library";

    private void ReportLibraryMissing(TextSpan at) =>
        Report(DiagnosticCodes.UnknownName, at, $"The library {HandleLibrary.DatabasePackage} is not beside the compiler, so nothing of it can be used or checked. Install Agni again.");

    private readonly HashSet<string> _reportedLibraryModules = new(StringComparer.Ordinal);

    private HandleLibrary? LibraryModuleNamed(string name) =>
        HandleLibraries.FirstOrDefault(library => library.Declaration.ModuleName == name);

    private static string LibraryNameClash(string name) =>
        $"'{name}' is already the name of a library used by this file ('use package'), so '{name}.' would mean two things.";

    private HandleLibrary? HandleLibraryNamed(SyntaxToken? module)
    {
        if (module is not { Kind: TokenKind.Name, IsMissing: false })
        {
            return null;
        }

        string name = TextOf(module);
        if (_scope?.Lookup(name) is not null)
        {
            return null;
        }

        HandleLibrary? library = LibraryModuleNamed(name);
        if (library is not null && _fileScope.Modules?.Contains(name) == true && _reportedLibraryModules.Add(name))
        {
            Report(DiagnosticCodes.ModuleNameConflict, module.Span, LibraryNameClash(name) + " Rename the module file you use.");
        }

        return library;
    }

    private AgniType? ResolveHandleType(SyntaxNode type)
    {
        SyntaxToken[] tokens = [.. type.ChildTokens()];
        if (tokens is not [var module, { Kind: TokenKind.Dot }, { IsMissing: false } name, ..] || HandleLibraryNamed(module) is not { } library)
        {
            return null;
        }

        if (TextOf(name) == library.Declaration.HandleName)
        {
            return library.Handle;
        }

        if (TextOf(name) == library.Declaration.ErrorName)
        {
            return library.Error;
        }

        Report(DiagnosticCodes.UnknownType, name.Span, $"The library '{library.Declaration.ModuleName}' has no type '{TextOf(name)}'. It has '{library.Declaration.HandleName}' and '{library.Declaration.ErrorName}'.");
        return AgniType.Error;
    }

    private AgniType? HandleTypeReferenced(SyntaxNode node)
    {
        SyntaxToken[] tokens = [.. node.ChildTokens()];
        return tokens is [var module, { Kind: TokenKind.Dot }, { IsMissing: false } name, ..]
            ? HandleLibraryNamed(module) is { } library && TextOf(name) == library.Declaration.HandleName ? library.Handle : null
            : TreeReader.NameToken(node) is { IsMissing: false } plain && TextOf(plain) == DatabaseTypes.DatabaseName ? AgniType.Database : null;
    }

    private AgniType? CheckLibraryCall(SyntaxNode call, SyntaxNode callee, SyntaxNode receiver, SyntaxToken nameToken, SyntaxNode[] arguments)
    {
        if (receiver.Kind != SyntaxKind.NameExpression || HandleLibraryNamed(receiver.FirstToken) is not { } library)
        {
            return null;
        }

        if (TextOf(nameToken) is var made && (made == library.Declaration.HandleName || made == library.Declaration.ErrorName))
        {
            return ReportHandleTypeMade(nameToken, arguments, library);
        }

        if (TextOf(nameToken) != library.Declaration.OpenName)
        {
            CheckArgumentsQuietly(arguments);
            Report(DiagnosticCodes.UnknownName, nameToken.Span, $"The library '{library.Declaration.ModuleName}' has no function '{TextOf(nameToken)}'. It has '{library.Declaration.OpenName}'.");
            return AgniType.Error;
        }

        _symbols[callee] = library.Open;
        return CheckNamedCall(call, library.Open, arguments, call.ChildNode(SyntaxKind.ArgumentList), nameToken);
    }

    private void NoteHandleOpened(SyntaxNode call, FunctionSymbol function)
    {
        if (ReferenceEquals(function, DatabaseFunctions.Open) && HandleLibrary.Find(HandleLibrary.DatabasePackage) is null)
        {
            ReportLibraryMissing(call.Span);
        }
        else if (HandleLibrary.Owner(function) is { } library && ReferenceEquals(library.Open, function))
        {
            HasSection(library, call.Span);
            _handleCalls[call] = new HandleCall(library, null, null, []);
        }
    }

    private HandleLibrary? BlockLibrary(LibraryBlockSyntax block)
    {
        if (block.Module is not { } module)
        {
            if (HandleLibrary.Find(HandleLibrary.DatabasePackage) is not { } old)
            {
                ReportLibraryMissing(block.Keyword.Span);
                return null;
            }

            return old;
        }

        if (HandleLibraryNamed(module) is not { } library)
        {
            Report(DiagnosticCodes.UnknownName, module.Span, $"No library named '{TextOf(module)}' is in use here. Name it at the top of the file with 'use package'.");
            return null;
        }

        if (TextOf(block.Keyword) != library.Declaration.BlockName)
        {
            Report(DiagnosticCodes.UnknownName, block.Keyword.Span, $"The library '{TextOf(module)}' has no block '{TextOf(block.Keyword)}'. It has '{library.Declaration.BlockName}'.");
            return null;
        }

        return library;
    }
}
