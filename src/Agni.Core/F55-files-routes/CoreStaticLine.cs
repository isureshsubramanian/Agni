using Agni.Diagnostics;
using Agni.Runtime;

namespace Agni.Core;

public sealed record CoreStaticLine(WebStaticLine Shape, TextSpan Span, string SourceFolder);
