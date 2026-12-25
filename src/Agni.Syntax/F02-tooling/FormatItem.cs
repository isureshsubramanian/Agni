namespace Agni.Syntax;

[Flags]
internal enum ItemFlags
{
    None = 0,
    NoSpaceBefore = 1,
    NoSpaceAfter = 2,
    StatementStart = 4,
    TopLevelStart = 8,
    UseLine = 16,
    PromiseStart = 32,
    OwnLine = 64,
    DropComma = 128,
    JoinsTwoValues = 256,
    BlankLineBefore = 512,
    WithHeaderComma = 1024,
    TableLine = 2048,
}

internal enum ItemRole
{
    None = 0,
    ExplodedOpen,
    ExplodedClose,
    InlineOpen,
    InlineClose,
    MultiOpen,
    MultiClose,
    PlainOpen,
    PlainClose,
}

internal sealed record FormatItem(TokenKind Kind, bool IsVerbatim, int Start, int End, ItemFlags Flags, ItemRole Role, int PromiseDepth)
{
    public bool Has(ItemFlags flag) => (Flags & flag) != 0;

    public bool IsCloser => Role is ItemRole.ExplodedClose or ItemRole.InlineClose or ItemRole.MultiClose or ItemRole.PlainClose;
}
