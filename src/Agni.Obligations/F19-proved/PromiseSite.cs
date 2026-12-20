using Agni.Core;
using Agni.Diagnostics;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed record PromiseSite(ObligationKind Kind, string? Helper, TextSpan Span, CoreCheck? Check);

internal sealed record PromiseLine(ObligationKind Kind, TextSpan Span, string Helper, string Text, int Group, IReadOnlyList<Formula> Assumed);
