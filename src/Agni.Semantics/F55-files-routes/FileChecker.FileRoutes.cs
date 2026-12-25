using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private FileRouteParts FileParts => _webParts.Files;

    private void DeclareFileRouteNames()
    {
        if (!IsWeb)
        {
            return;
        }

        foreach (AgniType answer in BuiltInTypes.FileAnswers)
        {
            if (!IsOwnTypeName(answer.Name) && !_cases.ContainsKey(answer.Name))
            {
                _cases[answer.Name] = answer.Data!.Cases[0];
            }
        }
    }

    private AgniType? FileRouteTypeNamed(string name) =>
        IsWeb && !IsOwnTypeName(name) && BuiltInTypes.FileRouteType(name) is { } type ? type : null;

    private bool ReportFrameworkValueMade(SyntaxToken token, SyntaxNode[] arguments)
    {
        string name = TextOf(token);
        if (FileRouteTypeNamed(name) is not { } type || !BuiltInTypes.IsFrameworkValue(type))
        {
            return false;
        }

        CheckArgumentsQuietly(arguments);
        Report(FileRouteCodes.FrameworkValueMade, token.Span,
            $"A value of {name} comes only from the framework: a route function asks for it as a parameter, as in '{(type == BuiltInTypes.Files ? "files: Files" : "photo: Upload")}'. The program cannot make one.");
        return true;
    }

    private AgniType CheckLink(SyntaxNode expression)
    {
        var link = new LinkSyntax(expression);
        return link.IsFile ? CheckFileLink(expression, link) : CheckRouteLink(expression, link);
    }

    private AgniType CheckFileLink(SyntaxNode expression, LinkSyntax link)
    {
        if (link.Target.Kind != SyntaxKind.LiteralExpression || link.Target.FirstToken.Token.TextValue is not { } address || !address.StartsWith('/'))
        {
            Report(FileRouteCodes.LinkFileMissing, link.Target.Span,
                "A link to a file names its address as plain text without {...}, starting with '/', as in link \"/app/thanks.html\".");
            return AgniType.Error;
        }

        FileParts.FileLinkUses[expression] = address;
        return WebValueTypes.SitePath;
    }

    private AgniType CheckRouteLink(SyntaxNode expression, LinkSyntax link)
    {
        SyntaxNode call = link.Target;
        SyntaxNode[] arguments = call.ChildNode(SyntaxKind.ArgumentList)?.ChildNodes().Where(static n => n.Kind == SyntaxKind.Argument).ToArray() ?? [];
        FunctionSymbol? function = LinkedFunction(call, out string source);
        RouteLineSyntax? line = function?.Declaration is { } declaration ? RouteLineSyntax.Of(declaration) : null;
        if (function is null || line is null)
        {
            CheckArgumentsQuietly(arguments);
            string name = call.ChildNodes().FirstOrDefault() is { } callee ? TextOf(callee) : "this";
            Report(FileRouteCodes.LinkTargetNotRoute, call.Span,
                function is null
                    ? $"'{name}' is not a function of this program, so it has no address. After 'link' stands a call of a route function, as in link get_item(id: 5)."
                    : $"'{function.Name}' has no route line above it, so it has no address to link to. Write a route line such as get \"/items/{{id}}\" access public above it, or link to a route.",
                function?.Declaration is null ? null : [Related(function, "the function is here")]);
            return AgniType.Error;
        }

        string written = WrittenAddress(line.Value.Address, source);
        RouteAddress address = RouteAddress.Read(written);
        if (address.Problem is not null)
        {
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        var query = address.Query.Select(q => new LinkQuery(q.Key, q.Parameter, function.Parameters.FirstOrDefault(p => p.Name == q.Parameter)?.Type.Kind == TypeKind.Option)).ToList();
        string[] wanted = [.. address.Names];
        var values = new Dictionary<string, SyntaxNode>(StringComparer.Ordinal);
        bool good = true;
        foreach (SyntaxNode argument in arguments)
        {
            SyntaxNode? value = TreeReader.FirstExpression(argument);
            SyntaxToken? label = LabelOf(argument);
            string? named = label is null ? null : TextOf(label);
            ParameterSymbol? parameter = named is null ? null : function.Parameters.FirstOrDefault(p => p.Name == named);
            if (value is null || named is null || parameter is null || !wanted.Contains(named, StringComparer.Ordinal) || values.ContainsKey(named))
            {
                Report(FileRouteCodes.LinkArgumentsWrong, (label is null ? argument : (SyntaxElement)label).Span,
                    named is null ? $"Name each value of the address, as in link {function.Name}({string.Join(", ", wanted.Select(static w => w + ": ..."))})."
                    : values.ContainsKey(named) ? $"'{named}' is already given; give each value once."
                    : $"'{named}' does not stand in the address of '{function.Name}' ({written}), so a link cannot give it. A link gives {(wanted.Length == 0 ? "no values" : string.Join(", ", wanted))}.");
                if (value is not null)
                {
                    CheckValue(value, AgniType.Error);
                }

                good = false;
                continue;
            }

            values[named] = value;
            AgniType expected = parameter.Type;
            AgniType actual = CheckValue(value, expected);
            if (expected.Kind == TypeKind.Option && expected.Element is { } element && actual != expected)
            {
                good &= ExpectType(element, actual, value, $"'{named}' of '{function.Name}' is {ShownType(expected)}");
            }
            else
            {
                good &= ExpectType(expected, actual, value, $"'{named}' of '{function.Name}' is {ShownType(expected)}");
            }
        }

        string[] missing = [.. address.Pieces.Where(static p => p.IsValue).Select(static p => p.Text)
            .Concat(query.Where(static q => !q.IsOptional).Select(static q => q.Parameter))
            .Where(name => !values.ContainsKey(name))];
        if (missing.Length > 0)
        {
            Report(FileRouteCodes.LinkArgumentsWrong, call.Span,
                $"The address of '{function.Name}' needs {string.Join(", ", missing.Select(static m => "'" + m + "'"))}; give {(missing.Length == 1 ? "it" : "them")} as in link {function.Name}({string.Join(", ", wanted.Select(static w => w + ": ..."))}).");
            good = false;
        }

        if (!good)
        {
            return AgniType.Error;
        }

        FileParts.LinkUses[expression] = new LinkUse(function, address.Pieces, query, values);
        return WebValueTypes.SitePath;
    }

    private static string WrittenAddress(SyntaxNode address, string source)
    {
        string text = source.Substring(address.Span.Start, address.Span.Length);
        return text.Length >= 2 && text[0] == '"' && text[^1] == '"' ? text[1..^1] : string.Empty;
    }

    private FunctionSymbol? LinkedFunction(SyntaxNode call, out string source)
    {
        source = _file.Text;
        SyntaxNode? callee = call.ChildNodes().FirstOrDefault();
        if (callee is { Kind: SyntaxKind.NameExpression })
        {
            return _fileScope.Lookup(TextOf(callee)) as FunctionSymbol is { IsBuiltIn: false } found ? found : null;
        }

        if (callee is { Kind: SyntaxKind.FieldAccessExpression } access && TreeReader.FirstExpression(access) is { } receiver
            && TryGetModule(receiver, out _, out CheckedFile? module) && module is { HasErrors: false })
        {
            string name = TextOf(new FieldAccessSyntax(access).Name);
            source = module.Tree.File.Text;
            return module.Functions.FirstOrDefault(f => f.Name == name && f.IsPublic);
        }

        return null;
    }

    private AgniType CheckFileCall(SyntaxNode call, SyntaxToken nameToken, SyntaxNode[] arguments)
    {
        string name = TextOf(nameToken);
        SyntaxNode[] plain = [.. arguments.Where(static a => LabelOf(a) is null)];
        SyntaxNode[] labelled = [.. arguments.Where(static a => LabelOf(a) is not null)];
        if (name == FileFunctions.Remove.Name)
        {
            _symbols[call] = FileFunctions.Remove;
            if (plain.Length != 1 || labelled.Length > 0 || TreeReader.FirstExpression(plain[0]) is not { } path)
            {
                CheckArgumentsQuietly(arguments);
                Report(FileRouteCodes.FileCallWrong, nameToken.Span, "'remove' takes one FilePath, as kept by 'keep': files.remove(path).");
                return AgniType.Nothing;
            }

            AgniType given = CheckValue(path, WebValueTypes.FilePath);
            if (ExpectType(WebValueTypes.FilePath, given, path, "'remove' takes a FilePath"))
            {
                FileParts.CallUses[call] = new FileCallUse(FileFunctions.Remove, path, []);
            }

            return AgniType.Nothing;
        }

        if (name != FileFunctions.Keep.Name)
        {
            CheckArgumentsQuietly(arguments);
            Report(FileRouteCodes.FileCallWrong, nameToken.Span, $"Files has no '{name}'. It has 'keep', which keeps an Upload, and 'remove', which deletes a kept file.");
            return AgniType.Error;
        }

        _symbols[call] = FileFunctions.Keep;
        CheckAwaitedCall(call, FileFunctions.Keep);
        bool good = true;
        SyntaxNode? upload = plain.Length == 1 ? TreeReader.FirstExpression(plain[0]) : null;
        if (upload is null)
        {
            Report(FileRouteCodes.FileCallWrong, nameToken.Span, "'keep' takes the Upload and the kinds it may be: await files.keep(photo, kinds: [Jpeg, Png]).");
            CheckArgumentsQuietly(plain);
            good = false;
        }
        else
        {
            AgniType given = CheckValue(upload, BuiltInTypes.Upload);
            if (!given.IsError && given != BuiltInTypes.Upload)
            {
                Report(FileRouteCodes.FileCallWrong, upload.Span, $"'keep' keeps an Upload that a route was given, but this is {WithShownArticle(given)}.");
                good = false;
            }

            good &= !given.IsError;
        }

        List<string>? kinds = null;
        foreach (SyntaxNode argument in labelled)
        {
            SyntaxToken label = LabelOf(argument)!;
            if (TextOf(label) != FileFunctions.KindsLabel || kinds is not null || TreeReader.FirstExpression(argument) is not { } list || Kinds(list) is not { } read)
            {
                Report(FileRouteCodes.FileCallWrong, label.Span,
                    $"'keep' takes 'kinds:' once, written as a list of {string.Join(" and ", FileFunctions.Kinds)}, as in kinds: [Jpeg, Png].");
                good = false;
                continue;
            }

            kinds = read;
        }

        if (kinds is null && good)
        {
            Report(FileRouteCodes.FileCallWrong, nameToken.Span, "'keep' needs the kinds a file may be, as in await files.keep(photo, kinds: [Jpeg, Png]).");
            good = false;
        }

        if (IsOwnTypeName(BuiltInTypes.FileErrorName))
        {
            Report(FileRouteCodes.FileErrorHidden, nameToken.Span,
                "'keep' gives the built-in FileError, but this program declares its own type named 'FileError', so the built-in one has no name here. Rename your type.");
            return AgniType.Error;
        }

        if (!good)
        {
            return AgniType.Error;
        }

        FileParts.CallUses[call] = new FileCallUse(FileFunctions.Keep, upload!, kinds!);
        return FileFunctions.KeepAnswer;
    }

    private List<string>? Kinds(SyntaxNode list)
    {
        if (list.Kind != SyntaxKind.ListExpression)
        {
            return null;
        }

        var kinds = new List<string>();
        foreach (SyntaxNode item in list.ChildNodes())
        {
            if (item.Kind != SyntaxKind.NameExpression || TextOf(item) is not { } word || !FileFunctions.Kinds.Contains(word, StringComparer.Ordinal) || kinds.Contains(word))
            {
                return null;
            }

            kinds.Add(word);
        }

        return kinds.Count == 0 ? null : kinds;
    }

    private RouteInput? FileRouteInput(ParameterSymbol parameter)
    {
        if (ReferenceEquals(parameter.Type, BuiltInTypes.Files))
        {
            FileParts.FilesAsked.Add(parameter.Declaration ?? _tree.Root);
            return new RouteInput(parameter, WebInputSource.Service, FileFunctions.FilesKey, parameter.Type, IsOptional: false);
        }

        if (!ReferenceEquals(parameter.Type, BuiltInTypes.Upload))
        {
            return null;
        }

        FileParts.UploadsAsked.Add(parameter.Declaration ?? _tree.Root);
        return new RouteInput(parameter, WebInputSource.Upload, parameter.Name, parameter.Type, IsOptional: false);
    }

    private void CheckUploadRoute(RouteLineSyntax line, string method, List<RouteInput> inputs)
    {
        RouteInput[] uploads = [.. inputs.Where(static i => i.Source == WebInputSource.Upload)];
        if (uploads.Length == 0)
        {
            return;
        }

        RouteInput first = uploads[0];
        bool statesBody = line.Limits?.ChildNodes().Any(limit => limit.Kind == SyntaxKind.RouteLimit && TextOf((SyntaxToken)limit.Children[0]) == "body") == true;
        string? problem = method is not ("POST" or "PUT")
                ? $"A {method.ToLowerInvariant()} request has no body, so '{first.Parameter.Name}' cannot be filled. Use post or put."
            : uploads.Length > 1 ? $"A request has one body, and '{first.Parameter.Name}' already is it. Send one file per request."
            : inputs.FirstOrDefault(static i => i.Source is WebInputSource.Json or WebInputSource.Form) is { } other
                ? $"A request has one body, and the Upload '{first.Parameter.Name}' is it, so '{other.Parameter.Name}' cannot come as a body too. Send the other values in the address or in headers."
            : !statesBody ? $"An upload can be large, so the route line says how large it may be, as in 'with body: 5_000_000' (bytes, at most 100_000_000)."
            : null;
        if (problem is not null)
        {
            Report(FileRouteCodes.UploadRouteWrong, (uploads.Length > 1 ? uploads[1] : first).Parameter.NameSpan, problem);
        }
    }

    private static RouteAnswer? FileAnswer(AgniType type) =>
        ReferenceEquals(type, BuiltInTypes.Redirect) ? new RouteAnswer(RouteAnswerKind.Redirect, type)
        : ReferenceEquals(type, BuiltInTypes.RedirectOut) ? new RouteAnswer(RouteAnswerKind.RedirectOut, type)
        : ReferenceEquals(type, BuiltInTypes.Download) ? new RouteAnswer(RouteAnswerKind.Download, type)
        : null;

    private void CheckStaticLines()
    {
        foreach (StaticLineSyntax line in StaticLineSyntax.In(_tree.Root))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (!IsWeb)
            {
                Report(FileRouteCodes.StaticOutsideWebProgram, line.Word.Span,
                    "Files are served only by a program whose agni.toml has a [web] part; this one has none, or it is a library. Add [web] to agni.toml, or remove the line.");
                continue;
            }

            if (line.IsBroken)
            {
                continue;
            }

            int before = _diagnostics.Count;
            string? folder = StaticFolder(line.Folder);
            string? address = StaticAddress(line.Address!);
            IReadOnlyList<RouteAccessTerm> access = CheckAccess(line.Access!);
            foreach (RouteAccessTerm key in access.Where(static t => t.Kind == WebAccessKind.Key))
            {
                Report(FileRouteCodes.StaticLineWrong, key.Span, "Files are read by people in a browser, so who may read them is public, signed_in or roles; a key does not fit here.");
            }

            if (folder is not null && address is not null && _diagnostics.Count == before)
            {
                FileParts.Lines.Add(new CheckedStaticLine(line.Node, folder, address, access, line.Node.Span));
            }
        }
    }

    private string? StaticFolder(SyntaxNode written)
    {
        string? text = written.Kind == SyntaxKind.LiteralExpression ? written.FirstToken.Token.TextValue : null;
        string[] pieces = text?.Split('/') ?? [];
        if (text is null || pieces.Any(static piece => piece.Length == 0 || piece.EndsWith('.') || !piece.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~')))
        {
            Report(FileRouteCodes.StaticLineWrong, written.Span,
                "The folder is written as plain text, relative to the folder of agni.toml, in pieces of ASCII letters, digits and - _ . ~ split by '/', as in \"site\" or \"web/public\"; no '..', no '.' at the end of a piece, no full path and no drive letter.");
            return null;
        }

        return text;
    }

    private string? StaticAddress(SyntaxNode written)
    {
        string? text = written.Kind == SyntaxKind.LiteralExpression ? written.FirstToken.Token.TextValue : null;
        RouteAddress address = text is null ? new RouteAddress([], [], "An address is plain text.") : RouteAddress.Read(text);
        string? problem = address.Problem
            ?? (address.Query.Count > 0 || address.Pieces.Any(static p => p.IsValue) ? "The address of files is fixed words only, without {name} and '?'." : null);
        if (problem is null && address.IsReserved)
        {
            problem = $"Addresses below /{address.Pieces[0].Text} belong to the framework. Choose another first piece.";
        }

        if (problem is not null)
        {
            Report(FileRouteCodes.StaticLineWrong, written.Span, problem + " Write it as in at \"/app\".");
            return null;
        }

        return address.Pieces.Count == 0 ? "/" : string.Concat(address.Pieces.Select(static p => "/" + p.Text));
    }

    private void CheckRedirectOutKept()
    {
        foreach (SyntaxNode node in _tree.Root.DescendantNodesAndSelf())
        {
            SyntaxNode? changed = node.Kind == SyntaxKind.AssignmentStatement ? node.ChildNodes().FirstOrDefault()
                : node.Kind == SyntaxKind.Argument && new ArgumentSyntax(node).Marker is { Kind: TokenKind.MutKeyword } ? TreeReader.FirstExpression(node)
                : null;
            if (changed is null || !_symbols.TryGetValue(TreeReader.Unwrap(changed), out Symbol? symbol)
                || symbol is not FieldSymbol field || field.Owner.Owner.Type != BuiltInTypes.RedirectOut)
            {
                continue;
            }

            Report(FileRouteCodes.RedirectTargetWrong, changed.Span,
                "The address of a RedirectOut does not change after it is made, so a visitor can never choose where the site sends people. Make a new one with its address written right there.");
        }
    }

    private void CheckFileAnswerValues()
    {
        CheckRedirectOutKept();
        foreach (SyntaxNode call in _tree.Root.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.CallExpression))
        {
            if (!_symbols.TryGetValue(call, out Symbol? symbol) || symbol is not CaseSymbol made || !BuiltInTypes.FileAnswers.Contains(made.Owner.Type))
            {
                continue;
            }

            if (made.Owner.Type == BuiltInTypes.Download)
            {
                FileParts.DownloadUses.Add(call);
                continue;
            }

            SyntaxNode? value = call.ChildNode(SyntaxKind.ArgumentList)?.ChildNodes().Where(static n => n.Kind == SyntaxKind.Argument)
                .Select(TreeReader.FirstExpression).FirstOrDefault();
            if (value is null)
            {
                continue;
            }

            SyntaxNode inner = TreeReader.Unwrap(value);
            if (made.Owner.Type == BuiltInTypes.Redirect && inner.Kind is SyntaxKind.LiteralExpression or SyntaxKind.TextExpression)
            {
                Report(FileRouteCodes.RedirectTargetWrong, value.Span,
                    "A redirect goes to an address made with 'link', so that a changed route changes the redirect too: Redirect(to: link get_item(id: 5)) or Redirect(to: link \"/app/thanks.html\"). Text is not taken.");
            }
            else if (made.Owner.Type == BuiltInTypes.RedirectOut && !WebAddressReader.IsWebAddress(inner))
            {
                Report(FileRouteCodes.RedirectTargetWrong, value.Span,
                    "RedirectOut sends the visitor to another site, so its address is written right here as web\"https:" + new string('/', 2) + "help.example.com/shop\", and the site is listed in calls under [web]. An address kept elsewhere is refused, so a visitor can never choose where the site sends people.");
            }
        }
    }
}
