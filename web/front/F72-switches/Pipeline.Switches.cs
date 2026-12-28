using Microsoft.AspNetCore.Http;

namespace AgniWeb.Front;

internal sealed partial class Pipeline
{
    internal SwitchWatch? Switches { get; init; }

    private Refusal? JudgeSwitches(HttpContext context, SwitchState switches, TestPerson? person) =>
        ReferenceEquals(book.Find(context.Request), Vitals.Health) ? null
            : switches.JudgeNetwork(context) ?? switches.JudgePerson(people.PlaceOf(person));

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
