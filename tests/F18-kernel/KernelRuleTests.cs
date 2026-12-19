using Agni.TestRunner;

namespace Agni.Tests.Kernel;

internal static class KernelRuleTests
{
    [Test(Smoke = true)]
    private static Task Basic_rules_check_their_premises(CancellationToken cancellationToken) =>
        CertificateCases.ExpectRowsAsync(
            [
                ("hypothesis", ["hyp-accept", "hyp-refuse"]),
                ("goal", ["goal-accept", "goal-refuse"]),
                ("truth", ["true-accept", "true-refuse"]),
                ("contradiction", ["contra-accept", "contra-refuse"]),
            ],
            cancellationToken);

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

    [Test(Smoke = true)]
    private static Task Assume_and_close_rules(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "assume-close-accept", "close-refuse-not-innermost", "close-refuse-wrong-result");

    [Test]
    private static Task Propositional_rewrites_preserve_meaning(CancellationToken cancellationToken) =>
        CertificateCases.ExpectRowsAsync(
            [
                ("double negation", ["notnot-accept", "notnot-refuse"]),
                ("implication as disjunction", ["imp-or-accept", "imp-or-refuse"]),
                ("negated conjunction", ["not-and-accept", "not-and-refuse"]),
                ("negated disjunction", ["not-or-accept", "not-or-refuse"]),
                ("negated implication", ["not-imp-accept", "not-imp-refuse"]),
            ],
            cancellationToken);

    [Test]
    private static Task Propositional_introduction_rules_check_the_conclusion(CancellationToken cancellationToken) =>
        CertificateCases.ExpectRowsAsync(
            [
                ("conjunction introduction", ["and-intro-accept", "and-intro-refuse"]),
                ("disjunction introduction", ["or-intro-accept", "or-intro-refuse"]),
            ],
            cancellationToken);

    [Test]
    private static Task Propositional_elimination_rules_check_the_premises(CancellationToken cancellationToken) =>
        CertificateCases.ExpectRowsAsync(
            [
                ("conjunction elimination", ["and-elim-accept", "and-elim-refuse"]),
                ("disjunction elimination", ["or-elim-accept", "or-elim-refuse"]),
                ("implication elimination", ["imp-elim-accept", "imp-elim-refuse"]),
            ],
            cancellationToken);

    [Test(Smoke = true)]
    private static Task Quantifier_rules_check_binding_and_instantiation(CancellationToken cancellationToken) =>
        CertificateCases.ExpectRowsAsync(
            [
                ("universal instantiation", ["inst-accept", "inst-refuse"]),
                ("existential witness", ["witness-accept", "witness-refuse"]),
                ("bound variable renaming", ["alpha-accept", "alpha-refuse"]),
                ("negated universal", ["not-forall-accept", "not-forall-refuse"]),
                ("negated existential", ["not-exists-accept", "not-exists-refuse"]),
            ],
            cancellationToken);

    [Test]
    private static Task Equality_rules_check_terms(CancellationToken cancellationToken) =>
        CertificateCases.ExpectRowsAsync(
            [
                ("reflexivity", ["refl-accept", "refl-refuse"]),
                ("substitution", ["subst-accept", "subst-refuse"]),
                ("disequality", ["neq-accept", "neq-refuse"]),
            ],
            cancellationToken);

    [Test(Smoke = true)]
    private static Task Linear_rules_check_arithmetic_and_limits(CancellationToken cancellationToken) =>
        CertificateCases.ExpectRowsAsync(
            [
                ("linear contradiction", ["lin-accept", "lin-refuse-negative-factor", "lin-refuse-not-contradiction"]),
                ("rounding and weaker bounds", ["lin-rounding-accept", "lin-weaker-accept"]),
                ("nonlinear products and disequalities", ["lin-refuse-nonlinear", "lin-refuse-disequality"]),
            ],
            cancellationToken);
}
