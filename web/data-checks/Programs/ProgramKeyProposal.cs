using System.Globalization;
using System.Text;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed class ProgramKeyProposal
{
    private ProgramKeyProposal(string reference, string description)
    {
        Reference = reference;
        Description = description;
    }

    public string Reference { get; }
    public string Description { get; }

    internal static ProgramKeyProposal? Prepare(ProgramRegistration registration, ApprovedActions approved,
        CommandCatalog catalog, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ProgramPermissions grant = registration.Permissions;
        if (approved.RulesId != grant.RulesId || !grant.Matches(catalog))
        {
            return null;
        }

        StringBuilder text = new();
        text.AppendLine($"Proposed signing key for program {grant.Program.Value:N}.");
        text.AppendLine("Public key fingerprint (SHA-256) " + grant.PublicKeyId);
        text.AppendLine("Expires at " + grant.Expires.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        if (grant.ActionCount == 0)
        {
            text.AppendLine("This key grants no actions.");
        }
        else
        {
            text.AppendLine(FormattableString.Invariant($"Only the actions below are allowed. The row limit per request is {approved.MostRows}."));
            int count = 0;
            foreach (ActionRoute route in approved.Routes.OrderBy(static route => route.Address.Name, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string address = route.Address.Name;
                RowAction[] selected = [.. route.Actions.Where(action => action.Allow is ProgramAccess
                    && grant.Covers(new(address, action.Name), catalog)).OrderBy(static action => action.Name, StringComparer.Ordinal)];
                if (selected.Length != 0)
                {
                    count += selected.Length;
                    text.AppendLine(address);
                    ReviewOutput.DescribeRoute(text, new(route.Address, selected));
                }
            }

            if (count != grant.ActionCount)
            {
                return null;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        string description = text.ToString();
        return Encoding.UTF8.GetByteCount(description) <= Frame.Most ? new(registration.ReviewId, description) : null;
    }
}
