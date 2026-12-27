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
        HandleLibraries.Append(HandleLibrary.LegacyDatabase).OfType<HandleLibrary>().Distinct();

    private static bool IsDatabaseTypeName(string name) => name is DatabaseTypes.DatabaseName or DatabaseTypes.ErrorName;

    private static string An(string noun) => ("aeiou".Contains(noun[0], StringComparison.OrdinalIgnoreCase) ? "an " : "a ") + noun;

    private static string ExampleOf(HandleFunction function) => function.Example ?? function.Name + "(...)";

    private string OpenNameOf(HandleLibrary library) =>
        library.IsLegacy ? DatabaseTypes.OpenName
        : library.Open is not null ? $"{library.Declaration.ModuleName}.{library.Declaration.OpenName}"
        : SettingsOf(library) is { } settings && OpeningLibrary.ForSettings(library, settings) is { } opening
            ? $"{opening.Declaration.ModuleName}.{opening.Declaration.OpenName}" : "the configured provider's open function";

    private static string TypeNameOf(HandleLibrary library, string name) => library.IsLegacy ? name : $"{library.Declaration.ModuleName}.{name}";

    private static string SubjectOf(AgniType handle) => HandleLibrary.Of(handle)?.Declaration.Subject ?? "library";

    private void ReportLibraryMissing(TextSpan at) =>
        Report(DiagnosticCodes.UnknownName, at, $"The library {HandleLibrary.DatabasePackage} is not beside the compiler, so nothing of it can be used or checked. Install Agni again.");

    private readonly HashSet<string> _reportedLibraryModules = new(StringComparer.Ordinal);

    private HandleLibrary? LibraryModuleNamed(string name) =>
        HandleLibraries.FirstOrDefault(library => library.Declaration.ModuleName == name);

    private static string LibraryNameClash(string name) =>
        $"'{name}' is already the name of a library used by this file ('use package'), so '{name}.' would mean two things.";

    private void CheckHandleModuleImports()
    {
        if (_fileScope.Modules is null)
        {
            return;
        }

        foreach (SyntaxNode line in _tree.Root.ChildNodes().Where(static node => node.Kind is SyntaxKind.UseLine or SyntaxKind.RefinesLine))
        {
            _ = HandleLibraryNamed(line.ChildTokens().FirstOrDefault(static token => token.Kind == TokenKind.Name));
        }
    }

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
        if (tokens is not [var module, { Kind: TokenKind.Dot }, { IsMissing: false } name, ..])
        {
            return null;
        }

        if (HandleLibraryNamed(module) is not { } library)
        {
            if (KnownHandleModule(module) is { } missing && (TextOf(name) == missing.Declaration.HandleName || TextOf(name) == missing.Declaration.ErrorName))
            {
                ReportMissingUse(DiagnosticCodes.UnknownType, type.Span, missing.Package, $"'{TextOf(module)}.{TextOf(name)}'");
                return AgniType.Error;
            }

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
        if (receiver.Kind != SyntaxKind.NameExpression || !AvailableModule(receiver.FirstToken))
        {
            return null;
        }

        if (OpeningLibrary.Named(TextOf(receiver)) is { } opening)
        {
            if (!HasPackage(opening.Package))
            {
                if (TextOf(nameToken) != opening.Declaration.OpenName)
                {
                    return null;
                }

                CheckArgumentsQuietly(arguments);
                ReportMissingUse(DiagnosticCodes.UnknownName, callee.Span, opening.Package, $"'{TextOf(callee)}'");
                return AgniType.Error;
            }

            if (TextOf(nameToken) != opening.Declaration.OpenName)
            {
                CheckArgumentsQuietly(arguments);
                Report(DiagnosticCodes.UnknownName, nameToken.Span, $"The library '{opening.Declaration.ModuleName}' has no function '{TextOf(nameToken)}'. It has '{opening.Declaration.OpenName}'.");
                return AgniType.Error;
            }

            _symbols[callee] = opening.Function;
            return CheckNamedCall(call, opening.Function, arguments, call.ChildNode(SyntaxKind.ArgumentList), nameToken);
        }

        if (HandleLibraryNamed(receiver.FirstToken) is not { } library)
        {
            if (KnownHandleModule(receiver.FirstToken) is { Open: not null } missing && TextOf(nameToken) == missing.Declaration.OpenName)
            {
                CheckArgumentsQuietly(arguments);
                ReportMissingUse(DiagnosticCodes.UnknownName, callee.Span, missing.Package, $"'{TextOf(callee)}'");
                return AgniType.Error;
            }

            return null;
        }

        if (TextOf(nameToken) is var made && (made == library.Declaration.HandleName || made == library.Declaration.ErrorName))
        {
            return ReportHandleTypeMade(nameToken, arguments, library);
        }

        if (library.Open is not { } open || TextOf(nameToken) != library.Declaration.OpenName)
        {
            CheckArgumentsQuietly(arguments);
            Report(DiagnosticCodes.UnknownName, nameToken.Span, $"The library '{library.Declaration.ModuleName}' has no function '{TextOf(nameToken)}'."
                + (library.Open is null ? string.Empty : $" It has '{library.Declaration.OpenName}'."));
            return AgniType.Error;
        }

        _symbols[callee] = open;
        return CheckNamedCall(call, open, arguments, call.ChildNode(SyntaxKind.ArgumentList), nameToken);
    }

    private void NoteHandleOpened(SyntaxNode call, FunctionSymbol function)
    {
        OpeningLibrary? opening = OpeningLibrary.Owner(function);
        if (opening is not null)
        {
            HandleLibrary owner = opening.Handle;
            HandleSetting? required = opening.Declaration.RequiredSetting;
            if (HasSection(owner, call.Span) && required is not null && SettingsOf(owner) is { } settings
                && settings.Values.GetValueOrDefault(required.Name) is { } configured && configured != required.Value)
            {
                Report(DiagnosticCodes.ProjectDatabaseKindInvalid, call.Span,
                    $"'{opening.Declaration.ModuleName}.{opening.Declaration.OpenName}()' requires {required.Name} = \"{required.Value}\", but agni.toml sets {required.Name} = \"{configured}\".");
            }

            _handleCalls[call] = new HandleCall(owner, null, null, []) { OpeningPackage = opening.Package, OpeningSetting = required };
        }
        else if (ReferenceEquals(function, DatabaseFunctions.Open) && HandleLibrary.LegacyDatabase is null)
        {
            ReportLibraryMissing(call.Span);
        }
        else if (HandleLibrary.Owner(function) is { } library && ReferenceEquals(library.Open, function))
        {
            HasSection(library, call.Span);
            _handleCalls[call] = new HandleCall(library, null, null, [])
            {
                OpeningPackage = library.IsLegacy ? HandleLibrary.DatabasePackage : library.Package,
            };
        }
    }

    private bool HasPackage(string package) => PackageUses.CollectWritten(_tree).Any(use => use.Name == package);

    private bool AvailableModule(SyntaxToken module) =>
        _scope?.Lookup(TextOf(module)) is null && _fileScope.Modules?.Contains(TextOf(module)) != true;

    private HandleLibrary? KnownHandleModule(SyntaxToken module) =>
        AvailableModule(module) ? TextLibraries.TrustedNames.Select(HandleLibrary.Find).OfType<HandleLibrary>()
            .FirstOrDefault(library => library.Declaration.ModuleName == TextOf(module)) : null;

    private void ReportMissingUse(DiagnosticCodeInfo code, TextSpan span, string package, string what) =>
        Report(code, span, $"{what} requires 'use package \"{package}\"' in this file.",
            fixes: [new SuggestedFix($"Add 'use package \"{package}\"'", [new TextEdit(Location(new TextSpan(0, 0)), $"use package \"{package}\"\n")], isMachineSafe: false)]);

    private HandleLibrary? BlockLibrary(LibraryBlockSyntax block)
    {
        if (block.Module is not { } module)
        {
            if (HandleLibrary.LegacyDatabase is not { } old)
            {
                ReportLibraryMissing(block.Keyword.Span);
                return null;
            }

            return old;
        }

        if (HandleLibraryNamed(module) is not { } library)
        {
            if (KnownHandleModule(module) is { } missing && TextOf(block.Keyword) == missing.Declaration.BlockName)
            {
                ReportMissingUse(DiagnosticCodes.UnknownName, module.Span, missing.Package, $"'{TextOf(module)}.{TextOf(block.Keyword)}'");
                return null;
            }

            Report(DiagnosticCodes.UnknownName, module.Span, $"No library named '{TextOf(module)}' is in use here. Name it at the top of the file with 'use package'.");
            return null;
        }

        string? name = library.Declaration.BlockName;
        if (name is null || TextOf(block.Keyword) != name)
        {
            string advice = name is null ? string.Empty : $" It has '{name}'.";
            Report(DiagnosticCodes.UnknownName, block.Keyword.Span, $"The library '{TextOf(module)}' has no block '{TextOf(block.Keyword)}'." + advice);
            return null;
        }

        return library;
    }
}
