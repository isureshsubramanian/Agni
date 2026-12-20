namespace Agni.Emit;

internal sealed record CatchRegion(CodeLabel TryStart, CodeLabel TryEnd, CodeLabel HandlerStart, CodeLabel HandlerEnd, ClrType CatchType);
