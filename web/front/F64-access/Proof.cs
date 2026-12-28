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

internal sealed class Proof(Checks? never = null)
{
    private static readonly Checks[] Needed = Enum.GetValues<Checks>();

    private readonly HashSet<Checks> passed = [];

    public bool Complete => Needed.All(passed.Contains);

    public bool WasAsked { get; set; }

    public void Passed(Checks check)
    {
        if (check != never)
        {
            passed.Add(check);
        }
    }
}
