namespace Agni.Semantics;

[Flags]
public enum FunctionLabels
{
    None = 0,

    ReadsDatabase = 1,

    ChangesDatabase = 2,

    Network = 4,

    Files = 8,

    OtherDotNet = 16,

    Everything = ReadsDatabase | ChangesDatabase | Network | Files | OtherDotNet,
}
