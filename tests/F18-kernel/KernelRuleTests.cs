using Agni.TestRunner;

namespace Agni.Tests.Kernel;

internal static class KernelRuleTests
{
    [Test(Smoke = true)]
    private static Task Hyp_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "hyp-accept", "hyp-refuse");

    [Test]
    private static Task Div_rule_for_division_and_remainder_by_a_fixed_number(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(
            cancellationToken,
            "div-accept",
            "div-accept-negative",
            "div-refuse-zero",
            "div-refuse-floor-rounding",
            "div-refuse-other-term",
            "div-refuse-reserved-name");

    [Test]
    private static Task Goal_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "goal-accept", "goal-refuse");

    [Test]
    private static Task True_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "true-accept", "true-refuse");

    [Test]
    private static Task Contra_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "contra-accept", "contra-refuse");

    [Test(Smoke = true)]
    private static Task Assume_and_close_rules(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "assume-close-accept", "close-refuse-not-innermost", "close-refuse-wrong-result");

    [Test]
    private static Task Notnot_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "notnot-accept", "notnot-refuse");

    [Test]
    private static Task And_intro_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "and-intro-accept", "and-intro-refuse");

    [Test]
    private static Task And_elim_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "and-elim-accept", "and-elim-refuse");

    [Test]
    private static Task Or_intro_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "or-intro-accept", "or-intro-refuse");

    [Test]
    private static Task Or_elim_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "or-elim-accept", "or-elim-refuse");

    [Test]
    private static Task Imp_elim_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "imp-elim-accept", "imp-elim-refuse");

    [Test]
    private static Task Imp_or_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "imp-or-accept", "imp-or-refuse");

    [Test]
    private static Task Not_and_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "not-and-accept", "not-and-refuse");

    [Test]
    private static Task Not_or_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "not-or-accept", "not-or-refuse");

    [Test]
    private static Task Not_imp_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "not-imp-accept", "not-imp-refuse");

    [Test]
    private static Task Not_forall_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "not-forall-accept", "not-forall-refuse");

    [Test]
    private static Task Not_exists_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "not-exists-accept", "not-exists-refuse");

    [Test(Smoke = true)]
    private static Task Inst_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "inst-accept", "inst-refuse");

    [Test]
    private static Task Witness_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "witness-accept", "witness-refuse");

    [Test]
    private static Task Alpha_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "alpha-accept", "alpha-refuse");

    [Test]
    private static Task Refl_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "refl-accept", "refl-refuse");

    [Test]
    private static Task Subst_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "subst-accept", "subst-refuse");

    [Test]
    private static Task Neq_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "neq-accept", "neq-refuse");

    [Test(Smoke = true)]
    private static Task Lin_rule(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "lin-accept", "lin-refuse-negative-factor", "lin-refuse-not-contradiction");

    [Test]
    private static Task Lin_rounds_and_allows_weaker_results(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "lin-rounding-accept", "lin-weaker-accept");

    [Test]
    private static Task Lin_refuses_products_of_unknowns_and_disequalities(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "lin-refuse-nonlinear", "lin-refuse-disequality");
}
