using Agni.Core;
using Agni.Diagnostics;

namespace Agni.Obligations;

internal sealed record PromiseSite(ObligationKind Kind, string? Helper, TextSpan Span, CoreCheck? Check);
