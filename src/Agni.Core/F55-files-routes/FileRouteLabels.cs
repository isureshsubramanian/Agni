using Agni.Semantics;

namespace Agni.Core;

internal static class FileRouteLabels
{
    public static (FunctionLabels Label, string Cause)? Of(CoreOperation operation) => operation switch
    {
        CoreOperation.FilesKeep => (FunctionLabels.WritesFiles, "keeps an uploaded file"),
        CoreOperation.FilesRemove => (FunctionLabels.WritesFiles, "removes a kept file"),
        CoreOperation.FilesRead => (FunctionLabels.ReadsFiles, "sends a kept file"),
        _ => null,
    };
}
