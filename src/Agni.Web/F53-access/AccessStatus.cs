namespace Agni.Web.Access;

public enum AccessStatus
{
    Rejected,
    Accepted,
    SlowDown,
    Busy,
    InvalidInput,
    ProofRequired,
    PuzzleRequired
}
