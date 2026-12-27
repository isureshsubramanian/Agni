using Agni.Diagnostics;
using Agni.Metadata.Foreign;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly HashSet<SyntaxNode> _refusedDatabaseBlocks = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<SyntaxToken> _refusedDatabaseBindings = new(ReferenceEqualityComparer.Instance);

    private void CheckDatabasePackageUses()
    {
        foreach (PackageUse package in PackageUses.CollectWritten(_tree))
        {
            if (package.Name == HandleLibrary.DatabasePackage)
            {
                var fix = new SuggestedFix("Use the shared SQL library", [new TextEdit(package.Location, $"\"{HandleLibrary.SqlPackage}\"")], isMachineSafe: false);
                Report(DiagnosticCodes.DatabasePackageUse, package.Location.Span,
                    $"'{HandleLibrary.DatabasePackage}' has been split. Use '{HandleLibrary.SqlPackage}' for commands and types, and import the configured provider to open a connection.", fixes: [fix]);
            }
            else if (package.Name is { } name && DatabaseInterop.IsDatabaseLibrary(name))
            {
                Report(DiagnosticCodes.DatabasePackageUse, package.Location.Span, DatabaseInterop.UseDatabase);
            }
        }
    }

    private bool RefuseDatabaseForeignBlock(ForeignSyntax syntax)
    {
        if (syntax.TypeNameText is not { } written || syntax.TypeName is not { } typeNode)
        {
            return false;
        }

        string name = written.Trim();
        if (!DatabaseInterop.IsDatabaseType(name)
            && (References is null || ForeignLookup.FindType(References, name).Location is not { } location
                || !DatabaseInterop.IsDatabaseLibrary(location.Library.Name)))
        {
            return false;
        }

        _refusedDatabaseBlocks.Add(syntax.Node);
        Report(DiagnosticCodes.DatabaseForeignBlock, typeNode.Span, DatabaseInterop.UseDatabase);
        return true;
    }

    private bool RefuseDatabaseSignature(SyntaxToken name, ForeignMember? selected, IEnumerable<ForeignMember> candidates)
    {
        bool refused = selected is null ? candidates.Any(DatabaseInterop.UsesDatabaseLibrary)
            : DatabaseInterop.UsesDatabaseLibrary(selected);
        if (refused)
        {
            _refusedDatabaseBindings.Add(name);
            Report(DiagnosticCodes.DatabaseForeignSignature, name.Span, DatabaseInterop.UseDatabase);
        }

        return refused;
    }
}
