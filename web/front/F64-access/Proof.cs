namespace AgniWeb.Front;

internal enum Checks
{
    Request,
    Rate,
    Key,
    Address,
    Access,
    Origin,
    Place,
    Data,
}

internal sealed class Proof
{
    private static readonly Checks[] Needed = Enum.GetValues<Checks>();

    private readonly HashSet<Checks> passed = [];

    public bool Complete => Needed.All(passed.Contains);

    public void Passed(Checks check) => passed.Add(check);
}
