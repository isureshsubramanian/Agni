using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CoreExpression LowerLink(SyntaxNode expression, List<CoreStatement> into)
    {
        TextSpan at = expression.Span;
        FileRouteParts parts = _file.WebCalls.Files;
        if (parts.FileLinks.TryGetValue(expression, out string? address))
        {
            return new CoreConstant(CoreType.Text, address, at);
        }

        if (!parts.Links.TryGetValue(expression, out LinkUse? use))
        {
            throw Unexpected(expression, "is a link that was not checked");
        }

        Dictionary<SyntaxNode, CoreExpression> values = LowerInOrder([.. use.Values.Values], into);
        CoreExpression[] pieces = [.. use.Pieces.Select(piece => piece.IsValue
            ? AsText(values[use.Values[piece.Text]], use.Values[piece.Text].Span)
            : new CoreConstant(CoreType.Text, piece.Text, at))];
        string shape = new([.. use.Pieces.Select(static piece => piece.IsValue ? SiteLinks.ValuePiece : SiteLinks.FixedPiece)]);
        var query = new List<CoreExpression>();
        foreach (LinkQuery pair in use.Query)
        {
            query.Add(new CoreConstant(CoreType.Text, pair.Key, at));
            if (!use.Values.TryGetValue(pair.Parameter, out SyntaxNode? node))
            {
                query.Add(new CoreConstant(CoreType.Text, string.Empty, at));
                query.Add(new CoreConstant(CoreType.Text, "false", at));
                continue;
            }

            AgniType type = _file.TypeOf(node);
            if (type.Kind != TypeKind.Option || type.Element is not { } element)
            {
                query.Add(AsText(values[node], node.Span));
                query.Add(new CoreConstant(CoreType.Text, SiteLinks.Present, at));
                continue;
            }

            CoreRead held = Hold(values[node], node.Span, into);
            CoreLocal text = Temporary(CoreType.Text, node.Span);
            CoreLocal present = Temporary(CoreType.Text, node.Span);
            CoreExpression inner = new CoreGetField(held, BuiltInTypes.Some, 0, Names.TypeOf(element), node.Span);
            into.Add(new CoreIf(
                new CoreIsCase(held, BuiltInTypes.Some, node.Span),
                [Set(text, AsText(inner, node.Span), node.Span), Set(present, new CoreConstant(CoreType.Text, SiteLinks.Present, at), at)],
                [Set(text, new CoreConstant(CoreType.Text, string.Empty, at), at), Set(present, new CoreConstant(CoreType.Text, "false", at), at)],
                node.Span));
            query.Add(new CoreRead(text, at));
            query.Add(new CoreRead(present, at));
        }

        return new CorePrimitive(
            CoreOperation.SiteLink,
            [
                new CorePrimitive(CoreOperation.ListMake, pieces, CoreFileRoutes.PartsType, at),
                new CoreConstant(CoreType.Text, shape, at),
                new CorePrimitive(CoreOperation.ListMake, [.. query], CoreFileRoutes.PartsType, at),
            ],
            CoreType.Text,
            at);
    }

    private CorePrimitive? LowerFileCall(SyntaxNode call, List<CoreStatement> into)
    {
        FileRouteParts parts = _file.WebCalls.Files;
        if (parts.Downloads.Contains(call) && _file.SymbolOf(call) is CaseSymbol made)
        {
            CoreExpression download = LowerConstruction(call, made, into);
            return new CorePrimitive(CoreOperation.FilesRead, [download], download.Type, call.Span);
        }

        if (parts.Calls.TryGetValue(call, out FileCallUse? use) && ReferenceEquals(use.Function, FileFunctions.Remove))
        {
            CoreExpression path = LowerValue(use.Value, into);
            return new CorePrimitive(CoreOperation.FilesRemove, [path], CoreType.Nothing, call.Span);
        }

        return null;
    }

    private CoreRead LowerKeep(SyntaxNode expression, SyntaxNode call, FileCallUse use, List<CoreStatement> into)
    {
        TextSpan at = call.Span;
        CoreRead upload = Hold(LowerValue(use.Value, into), use.Value.Span, into);
        CoreExpression number = new CoreGetField(upload, BuiltInTypes.UploadName, 1, CoreType.IntType, at);
        CoreExpression kinds = new CorePrimitive(CoreOperation.ListMake, [.. use.Kinds.Select(kind => new CoreConstant(CoreType.Text, kind, at))], CoreFileRoutes.PartsType, at);
        CoreType result = Names.TypeOf(FileFunctions.KeepAnswer);
        CoreLocal given = Temporary(result, at);
        CoreLocal answer = Temporary(CoreType.Text, at);
        into.Add(Set(answer, new CoreAwait(new CorePrimitive(CoreOperation.FilesKeep, [number, kinds], CoreType.Text, at), expression.Span), at));
        CoreRead read = new(answer, at);
        CoreLocal kind = Temporary(CoreType.IntType, at);
        into.Add(Set(kind, new CorePrimitive(CoreOperation.WebAnswerKind, [read], CoreType.IntType, at), at));
        CoreExpression Is(long value) => new CorePrimitive(CoreOperation.Equal, [new CoreRead(kind, at), new CoreConstant(CoreType.IntType, value, at)], CoreType.Bool, at);
        CoreStatement Failed(string name) =>
            Set(given, new CoreConstruct(result, BuiltInTypes.Err, [new CoreConstruct(Names.TypeOf(BuiltInTypes.FileError), name, [], at)], at), at);
        CoreExpression path = new CorePrimitive(CoreOperation.WebAnswerBody, [read], CoreType.Text, at);
        into.Add(new CoreIf(
            Is(FileAccessChecks.Kept),
            [Set(given, new CoreConstruct(result, BuiltInTypes.Ok, [path], at), at)],
            [
                new CoreIf(Is(FileAccessChecks.TooLarge), [Failed(BuiltInTypes.TooLargeCase)],
                [
                    new CoreIf(Is(FileAccessChecks.WrongKind), [Failed(BuiltInTypes.WrongKindCase)], [Failed(BuiltInTypes.NotStoredCase)], at),
                ], at),
            ],
            at));
        return new CoreRead(given, at);
    }
}
