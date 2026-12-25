using Agni.Runtime;

namespace Agni.Semantics;

public sealed record RouteInput(ParameterSymbol Parameter, WebInputSource Source, string Key, AgniType ValueType, bool IsOptional);
