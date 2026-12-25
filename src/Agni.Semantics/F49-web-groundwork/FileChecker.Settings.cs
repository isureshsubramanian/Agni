using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private const string SettingsAllowed = "A setting is Text, Int, Float, Bool, Byte, a type with a rule over one of them, Secret, Email, Date, Moment, FilePath, HeaderValue, SitePath, WebAddress, a choice whose cases have no fields, or one of these with '?'";

    private readonly Dictionary<SyntaxNode, SettingsCall> _settingsCalls = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, AgniType> _wantedSettings = new(ReferenceEqualityComparer.Instance);

    private void DeclareSettingsFunction()
    {
        if (_fileScope.Lookup(SettingsFunctions.ReadName) is null)
        {
            _fileScope.TryDeclare(SettingsFunctions.Read);
        }
    }

    private AgniType? SettingsTypeNamed(string name) =>
        string.Equals(name, SettingsTypes.ErrorName, StringComparison.Ordinal) && !IsOwnTypeName(name) ? BuiltInTypes.SettingsError : null;

    private void NoteWantedSettings(SyntaxNode expression, AgniType? expected)
    {
        if (expected is null || expected.IsError)
        {
            return;
        }

        SyntaxNode node = expression;
        AgniType wanted = expected;
        while (true)
        {
            if (node.Kind == SyntaxKind.TryExpression && TreeReader.FirstExpression(node) is { } tried)
            {
                node = TreeReader.Unwrap(tried);
            }
            else if (UnwrappedValue(node) is { } unwrapped)
            {
                node = unwrapped;
            }
            else
            {
                break;
            }

            wanted = BuiltInTypes.ResultOf(wanted, BuiltInTypes.SettingsError);
        }

        if (node.Kind == SyntaxKind.CallExpression && node.ChildNodes().FirstOrDefault() is { Kind: SyntaxKind.NameExpression } callee
            && string.Equals(TextOf(callee), SettingsFunctions.ReadName, StringComparison.Ordinal))
        {
            _wantedSettings.TryAdd(node, wanted);
        }
    }

    private SyntaxNode? UnwrappedValue(SyntaxNode node)
    {
        if (node.Kind != SyntaxKind.CallExpression || node.ChildNodes().FirstOrDefault() is not { Kind: SyntaxKind.FieldAccessExpression } callee)
        {
            return null;
        }

        var access = new FieldAccessSyntax(callee);
        bool empty = node.ChildNode(SyntaxKind.ArgumentList) is not { } list || !list.ChildNodes().Any(static n => n.Kind == SyntaxKind.Argument);
        return empty && string.Equals(TextOf(access.Name), "unwrap", StringComparison.Ordinal) ? TreeReader.Unwrap(access.Target) : null;
    }

    private bool ReportSettingsErrorMade(SyntaxToken token, SyntaxNode[] arguments)
    {
        string name = TextOf(token);
        if (token.Kind != TokenKind.TypeName || !string.Equals(name, SettingsTypes.ErrorName, StringComparison.Ordinal) || IsOwnTypeName(name))
        {
            return false;
        }

        CheckArgumentsQuietly(arguments);
        Report(
            SettingsCodes.SettingsErrorMade,
            token.Span,
            "A SettingsError is made only by 'read_settings()'. For a failure of your own, declare a record or a choice.");
        return true;
    }

    private AgniType CheckSettingsCall(SyntaxNode call, SyntaxNode[] arguments, SyntaxToken token, AgniType? expected)
    {
        if (arguments.Length != 0)
        {
            CheckArgumentsQuietly(arguments);
            Report(
                SettingsCodes.SettingsCallWrong,
                (call.ChildNode(SyntaxKind.ArgumentList) ?? call).Span,
                $"'read_settings' takes nothing, but this call gives {arguments.Length}. The record where the result is kept says which settings are read.");
            return AgniType.Error;
        }

        if (IsOwnTypeName(SettingsTypes.ErrorName))
        {
            Report(
                SettingsCodes.SettingsErrorHidden,
                token.Span,
                "'read_settings()' gives the built-in SettingsError, but this program declares its own type named 'SettingsError', so the built-in one has no name here. Rename your type.");
            return AgniType.Error;
        }

        if (expected is { IsError: true })
        {
            return AgniType.Error;
        }

        AgniType? type = expected is { Kind: TypeKind.Result } ? expected.Element : expected;
        if (type is null || type.Kind == TypeKind.Nothing)
        {
            Report(
                SettingsCodes.SettingsRecordUnknown,
                token.Span,
                "Agni cannot tell which record these settings are read into. Write the type where the result is kept, as in 'let settings: ShopSettings = read_settings().unwrap()' or 'let found: Result<ShopSettings, SettingsError> = read_settings()'.");
            return AgniType.Error;
        }

        if (type.IsError)
        {
            return AgniType.Error;
        }

        if (!SettingsTypes.IsSettingsRecord(type))
        {
            Report(
                SettingsCodes.SettingsRecordUnknown,
                token.Span,
                $"Settings are read into a record of your own with one field for each setting, but here they would be {WithShownArticle(type)}. Declare a record, as in 'record ShopSettings {{ mail_key: Secret }}', and keep the result in it.");
            return AgniType.Error;
        }

        if (!CheckSettingsFields(type, token))
        {
            return AgniType.Error;
        }

        _settingsCalls[call] = new SettingsCall(type);
        return BuiltInTypes.ResultOf(type, BuiltInTypes.SettingsError);
    }

    private bool CheckSettingsFields(AgniType type, SyntaxToken token)
    {
        bool good = true;
        var seen = new Dictionary<string, FieldSymbol>(StringComparer.Ordinal);
        foreach (FieldSymbol field in type.Data!.Cases[0].Fields)
        {
            if (field.Type.IsError)
            {
                good = false;
                continue;
            }

            RelatedLocation[] at = [Related(field, "the field is declared here")];
            if (!SettingsTypes.CanHold(field.Type))
            {
                good = false;
                Report(
                    SettingsCodes.SettingsFieldType,
                    token.Span,
                    $"The field '{field.Name}' of '{type.Name}' is {WithShownArticle(field.Type)}, which a setting cannot hold. {SettingsAllowed}.",
                    at);
            }

            string setting = SettingsTypes.SettingName(field.Name);
            if (SettingsTypes.TakenBy(setting) is { } owner)
            {
                good = false;
                Report(
                    SettingsCodes.SettingsNameTaken,
                    token.Span,
                    $"The field '{field.Name}' of '{type.Name}' would read the setting {setting}, which belongs to {owner}. Give the field another name.",
                    at);
            }

            if (!seen.TryAdd(setting, field))
            {
                good = false;
                Report(
                    SettingsCodes.SettingsNameTwice,
                    token.Span,
                    $"The fields '{seen[setting].Name}' and '{field.Name}' of '{type.Name}' would both read the setting {setting}. Give one of them another name.",
                    [Related(seen[setting], "the first field is declared here"), at[0]]);
            }
        }

        return good;
    }

    private void CheckSettingsPlaces()
    {
        foreach (SyntaxNode place in _tests.Select(static t => t.Declaration).OfType<SyntaxNode>())
        {
            foreach (SyntaxNode call in place.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.CallExpression && SettingsFunctions.Contains(_symbols.GetValueOrDefault(n) as FunctionSymbol)))
            {
                Report(
                    SettingsCodes.SettingsInTest,
                    new CallSyntax(call).Callee.Span,
                    "A test cannot read the machine's settings, because it would pass on one machine and fail on another. Write the settings record by hand, with 'test_secret(\"...\")' for a Secret, as in 'ShopSettings(mail_key: test_secret(\"key\"), mail_sender: \"shop@example.com\")'.");
            }
        }
    }
}
