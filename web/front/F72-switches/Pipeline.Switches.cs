using Microsoft.AspNetCore.Http;

namespace AgniWeb.Front;

internal sealed partial class Pipeline
{
    internal SwitchWatch? Switches { get; init; }

    private (SwitchState State, Refusal? Refusal, TestPerson? Person, string? Trap) JudgeSwitches(HttpContext context, Proof proof)
    {
        (TestPerson? person, string? trap) = people.Check(context.Request);
        bool health = ReferenceEquals(book.Find(context.Request), Vitals.Health);
        SwitchState switches = Switches?.Now ?? SwitchState.Clear;
        if (!health && switches.JudgeNetwork(context) is { } networkOrReadOnly)
        {
            return (switches, networkOrReadOnly, null, trap);
        }

        person = switches.KeysOff ? null : person;
        if (!health && switches.JudgePerson(people.PlaceOf(person)) is { } blocked)
        {
            return (switches, blocked, person, trap);
        }

        proof.Passed(Checks.Switches);
        return (switches, null, person, trap);
    }

    private Refusal? JudgeBeforeWork(HttpContext context, SiteAddress address, TestPerson? person, Proof proof)
    {
        if (!ReferenceEquals(address, Vitals.Health) && Switches is { } watch)
        {
            SwitchState switches = watch.Now;
            Refusal? stopped = switches.JudgeNetwork(context) ?? switches.JudgePerson(people.PlaceOf(person));
            if (stopped is null && switches.KeysOff && (person is not null || address.Access != SiteAddress.Everybody))
            {
                stopped = SwitchState.NoKeys;
            }

            if (stopped is not null)
            {
                proof.Working = Proof.Switches;
                return stopped;
            }
        }

        return JudgeLog(address, proof);
    }
}
