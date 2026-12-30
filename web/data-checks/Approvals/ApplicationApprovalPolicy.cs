using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text.Json;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed record ApprovalRule(string Change, int PeopleRequired, IReadOnlyList<long> Reviewers);

public sealed class ApplicationApprovalPolicy
{
    public const string ProgramKey = "program-key";
    public const string Actions = "action-permissions";
    public const string PublicAddresses = "public-addresses";
    private readonly FrozenDictionary<string, ApprovalRule> rules;
    private volatile bool retired;

    private ApplicationApprovalPolicy(Guid application, string reference, FrozenDictionary<string, ApprovalRule> rules)
    {
        Application = application;
        Reference = reference;
        this.rules = rules;
    }

    public Guid Application { get; }
    public string Reference { get; }

    public static string? ProposedReference(Guid application, IReadOnlyList<ApprovalRule> rules) =>
        Prepare(application, rules)?.Reference;

    public static ApplicationApprovalPolicy? Open(Guid application, IReadOnlyList<ApprovalRule> rules, ProgramApproval review)
    {
        ArgumentNullException.ThrowIfNull(review);
        ApplicationApprovalPolicy? policy = Prepare(application, rules);
        return policy is not null && new HumanReview(review.Reviewer, review.At, review.For)
            .Matches(policy.Reference, DateTimeOffset.UtcNow) ? policy : null;
    }

    public void Retire() => retired = true;

    internal ApprovalRule? RuleFor(Guid application, string change) =>
        !retired && Application == application && rules.TryGetValue(change, out var rule) ? rule : null;

    private static ApplicationApprovalPolicy? Prepare(Guid application, IReadOnlyList<ApprovalRule> rules)
    {
        if (application == Guid.Empty || rules is null || rules.Count is < 1 or > Frame.Most / 16)
        {
            return null;
        }

        Dictionary<string, ApprovalRule> selected = new(StringComparer.Ordinal);
        int remaining = Frame.Most;
        foreach (ApprovalRule rule in rules)
        {
            if (rule is null || !SiteCheck.IsFieldName(rule.Change) || rule.PeopleRequired is not (1 or 2)
                || rule.Reviewers is null || rule.Reviewers.Count < rule.PeopleRequired || rule.Reviewers.Count > remaining / 20)
            {
                return null;
            }

            long[] people = [.. rule.Reviewers.Order()];
            remaining -= people.Length * 20 + rule.Change.Length + 16;
            if (remaining < 0 || people.Length != rule.Reviewers.Count || people[0] <= 0 || people.Distinct().Count() != people.Length
                || !selected.TryAdd(rule.Change, rule with { Reviewers = Array.AsReadOnly(people) }))
            {
                return null;
            }
        }

        using MemoryStream bytes = new();
        using (Utf8JsonWriter writer = new(bytes))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(application);
            foreach (var rule in selected.Values.OrderBy(static rule => rule.Change, StringComparer.Ordinal))
            {
                writer.WriteStartArray();
                writer.WriteStringValue(rule.Change);
                writer.WriteNumberValue(rule.PeopleRequired);
                foreach (long number in rule.Reviewers)
                {
                    writer.WriteNumberValue(number);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndArray();
        }

        string reference = "v1-policy-" + Convert.ToHexStringLower(SHA256.HashData(bytes.GetBuffer().AsSpan(0, (int)bytes.Length)));
        return new(application, reference, selected.ToFrozenDictionary(StringComparer.Ordinal));
    }
}
