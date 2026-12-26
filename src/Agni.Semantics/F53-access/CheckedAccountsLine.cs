using Agni.Diagnostics;

namespace Agni.Semantics;

public sealed record CheckedAccountsLine(CaseSymbol Manager, bool OpenSignUp, TextSpan Span);
