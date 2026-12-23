using System.ComponentModel.Composition;
using Microsoft.VisualStudio.LanguageServer.Client;
using Microsoft.VisualStudio.Utilities;

namespace Agni.VisualStudio;

internal static class AgniContent
{
    public const string Name = "agni";

    public const string Extension = ".agni";

    [Export]
    [Name(Name)]
    [BaseDefinition(CodeRemoteContentDefinition.CodeRemoteContentTypeName)]
    [BaseDefinition(CodeRemoteContentDefinition.CodeRemoteTextMateColorizationTypeName)]
    [BaseDefinition(CodeRemoteContentDefinition.CodeRemoteTextMateBraceCompletionTypeName)]
    [BaseDefinition(CodeRemoteContentDefinition.CodeRemoteTextMateIndentationTypeName)]
    [BaseDefinition(CodeRemoteContentDefinition.CodeRemoteTextMateStructureTypeName)]
    internal static readonly ContentTypeDefinition? Type = null;

    [Export]
    [FileExtension(Extension)]
    [ContentType(Name)]
    internal static readonly FileExtensionToContentTypeDefinition? Files = null;
}
