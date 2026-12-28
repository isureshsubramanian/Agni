namespace AgniWeb.Front;

[Flags]
internal enum Checks
{
    None = 0,
    Request = 1,
    Address = 2,
    Rate = 4,
    Access = 8,
    Origin = 16,
    Data = 32,
    Place = 64,
    All = Request | Address | Rate | Access | Origin | Data | Place,
}

internal sealed class Proof
{
    private Checks passed;

    public bool Complete => passed == Checks.All;

    public void Passed(Checks check) => passed |= check;
}
