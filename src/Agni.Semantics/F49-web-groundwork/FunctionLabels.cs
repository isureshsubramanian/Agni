namespace Agni.Semantics;

[Flags]
public enum FunctionLabels
{
    None = 0,

    ReadsDatabase = 1,

    ChangesDatabase = 2,

    Network = 4,

    ReadsFiles = 8,

    OtherDotNet = 16,

    WritesFiles = 32,

    Everything = ReadsDatabase | ChangesDatabase | Network | ReadsFiles | WritesFiles | OtherDotNet,
}
