using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private ServeCall? _serve;

    private void DeclareWebSiteNames()
    {
        if (_fileScope.Lookup(WebSiteNames.ServeName) is null)
        {
            _fileScope.TryDeclare(WebSiteNames.Serve);
        }
    }

    private void DeclareCreated()
    {
        if (!IsWeb || IsOwnTypeName(WebSiteNames.CreatedName) || _cases.ContainsKey(WebSiteNames.CreatedName)
            || !_tree.Root.DescendantTokens().Any(token => token.Kind == TokenKind.TypeName && TextOf(token) == WebSiteNames.CreatedName))
        {
            return;
        }

        var created = new DataTypeSymbol(WebSiteNames.CreatedName, AgniType.ForData(TypeKind.Record, WebSiteNames.CreatedName), isPublic: true, declaration: null, default)
        {
            TypeParameters = [AgniType.ForTypeParameter("T", 0)],
        };
        var made = new CaseSymbol(WebSiteNames.CreatedName, created, 0, null, default);
        made.Add(new FieldSymbol(WebSiteNames.BodyField, created.TypeParameters[0], made, 0, null, default));
        made.Add(new FieldSymbol(WebSiteNames.AtField, WebValueTypes.SitePath, made, 1, null, default));
        created.Add(made);
        _dataTypes[WebSiteNames.CreatedName] = created;
        _cases[WebSiteNames.CreatedName] = made;
    }

    private AgniType CheckServeCall(SyntaxNode call, SyntaxNode[] arguments, SyntaxToken token)
    {
        AgniType[] given = [.. arguments.Select(argument => TreeReader.FirstExpression(argument) is { } value ? CheckValue(value) : AgniType.Error)];
        if (!IsWeb)
        {
            Report(WebSiteCodes.ServeNeedsWeb, token.Span,
                "'serve' starts a web server, and only a program whose agni.toml has a [web] part is one. Add [web] to agni.toml, or call a function of your own.");
            return AgniType.Nothing;
        }

        if (_body is not { IsTest: false, Owner: null, Name: MainName } || _body.Declaration.Kind != SyntaxKind.FunctionDeclaration)
        {
            Report(WebSiteCodes.ServeOutsideMain, token.Span,
                "'serve' runs until the program is asked to stop, so only 'main' calls it. Move the call to main and give it what the routes need.");
            return AgniType.Nothing;
        }

        if (_serve is not null)
        {
            Report(WebSiteCodes.ServeTwice, token.Span, "The program already starts its web server above; one call of 'serve' serves every route.",
                [Related(_serve.Span, "the first call is here")]);
            return AgniType.Nothing;
        }

        string? problem = arguments.Length > 2 ? "'serve' takes at most two values: the database and a record of settings."
            : given.Length == 1 && !given[0].IsError && given[0].Kind != TypeKind.Database && !IsSettingsRecord(given[0])
                ? $"'serve' takes the Database or a record of settings declared in the program, not {given[0]}."
            : given.Length > 1 && !given[0].IsError && given[0].Kind != TypeKind.Database ? $"The first value of 'serve' is the Database, not {given[0]}."
            : given.Length > 1 && !given[1].IsError && !IsSettingsRecord(given[1]) ? $"The second value of 'serve' is a record of settings declared in the program, not {given[1]}."
            : null;
        if (problem is not null)
        {
            Report(WebSiteCodes.ServeArgumentsWrong, call.Span, problem + " Write serve(), serve(db), serve(settings) or serve(db, settings).");
        }

        AgniType? settings = given.Length > 0 && IsSettingsRecord(given[^1]) ? given[^1] : null;
        _serve = new ServeCall(given.Length > (settings is null ? 0 : 1), settings, token.Span);
        return AgniType.Nothing;
    }

    private static bool IsSettingsRecord(AgniType type) =>
        type.Kind == TypeKind.Record && type.Data is { IsBuiltIn: false, IsKeeper: false } data && data.Arguments.Count == 0 && !WebSiteNames.IsCreated(type);
}
