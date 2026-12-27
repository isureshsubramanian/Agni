using Agni.CheckedText;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private HandleLibrary[]? _handleLibraries;

    private HandleLibrary[] HandleLibraries => _handleLibraries ??=
        [.. PackageUses.CollectWritten(_tree).Select(static use => use.Name).OfType<string>().Distinct(StringComparer.Ordinal).Select(HandleLibrary.Find).OfType<HandleLibrary>()];

    private HandleLibrary? HandleLibraryNamed(SyntaxToken? module) =>
        module is { Kind: TokenKind.Name, IsMissing: false } && TextOf(module) is var name && _scope?.Lookup(name) is null
            ? HandleLibraries.FirstOrDefault(library => library.Declaration.ModuleName == name)
            : null;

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

    private bool IsHandleTypeReference(SyntaxNode node)
    {
        SyntaxToken[] tokens = [.. node.ChildTokens()];
        return tokens is [var module, { Kind: TokenKind.Dot }, { IsMissing: false } name, ..]
            ? HandleLibraryNamed(module) is { } library && TextOf(name) == library.Declaration.HandleName
            : TreeReader.NameToken(node) is { IsMissing: false } plain && TextOf(plain) == DatabaseTypes.DatabaseName;
    }

    private AgniType? CheckLibraryCall(SyntaxNode call, SyntaxNode callee, SyntaxNode receiver, SyntaxToken nameToken, SyntaxNode[] arguments)
    {
        if (receiver.Kind != SyntaxKind.NameExpression || HandleLibraryNamed(receiver.FirstToken) is not { } library)
        {
            return null;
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

    private AgniType CheckHandleCall(SyntaxNode call, SyntaxNode callee, SyntaxNode receiver, SyntaxToken nameToken, SyntaxNode[] arguments, HandleLibrary library)
    {
        string name = TextOf(nameToken);
        if (library.Functions.FirstOrDefault(f => f.Name == name) is not { } function)
        {
            CheckArgumentsQuietly(arguments);
            Report(DiagnosticCodes.UnknownName, nameToken.Span,
                $"A {library.Handle} has no function '{name}'. It has {string.Join(", ", library.Functions.Select(static f => $"'{f.Name}'"))}.");
            return AgniType.Error;
        }

        _symbols[callee] = function;
        _symbols[call] = function;
        if (InParallelTask)
        {
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        CheckAwaitedCall(call, function);
        CheckArguments(call, function, arguments, call.ChildNode(SyntaxKind.ArgumentList));
        _databaseCalls[call] = new DatabaseCall(DatabaseCallKind.Named, null, receiver, [.. arguments.Select(TreeReader.FirstExpression).OfType<SyntaxNode>()], null, null)
        {
            Package = library.Package,
            Function = name,
        };
        return function.ReturnType;
    }

    private HandleLibrary? BlockLibrary(TransactionSyntax block)
    {
        if (block.Module is not { } module)
        {
            return HandleLibrary.Find(HandleLibrary.DatabasePackage);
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
