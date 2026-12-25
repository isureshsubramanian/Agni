namespace Agni.Diagnostics;

public static class PublicRouteCodes
{
    public static readonly DiagnosticCodeInfo PublicRouteNotApproved = new(
        "AGNI3895",
        "Public route not approved",
        "A route with 'access public' lets everybody call its function, also people who are not signed in. A person approves every such "
        + "route once, and again when its method, its address shape or its function changes. agni build, run and verify refuse it until "
        + "then, and agni check reports it. Ask a person to read the route and to run 'agni contracts name.agni --approve' at a terminal.");

    public static readonly DiagnosticCodeInfo PublicRouteApprovalRefused = new(
        "AGNI3896",
        "Public route approval needs a person",
        "Approving a public route needs a person at a terminal who reads the routes shown and types yes, and a named approver. "
        + "When input or error output is redirected, or the answer is not yes, nothing is approved and nothing is written.");
}
