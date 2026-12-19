using Agni.Diagnostics;
using Agni.TestRunner;
using static Agni.Tests.Collections.CollectionsKit;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Collections;

internal static class SetAndItemTests
{
    [Test]
    private static async Task Making_a_set_needs_one_list_of_simple_items(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("    let s = Set(1)", DiagnosticCodes.TypeMismatch);
        BodyRejectedWith("    let s = Set([1], [2])", DiagnosticCodes.WrongArgumentCount);
        BodyRejectedWith("    let s = Set([[1]])", DiagnosticCodes.NotYetSupported);
        Diagnostic other = BodyRejectedWith("    let s = Set([1])\n    let n = s.first()", DiagnosticCodes.UnknownName);
        Check.Contains(".contains", other.Message);
        BodyRejectedWith("    let s = Set([1])\n    let n = s[0]", DiagnosticCodes.OperatorNotForType);
    }

    [Test]
    private static async Task Get_and_set_check_their_arguments_and_set_needs_mut(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("    let xs = [1]\n    let v = xs.get(\"a\")", DiagnosticCodes.TypeMismatch);
        BodyRejectedWith("    var xs = [1]\n    mut xs.set(0, \"a\")", DiagnosticCodes.TypeMismatch);
        BodyRejectedWith("    var xs = [1]\n    xs.set(0, 2)", DiagnosticCodes.MutMissingAtCall);
        BodyRejectedWith("    let xs = [1]\n    mut xs.set(0, 2)", DiagnosticCodes.CannotChange);
        BodyRejectedWith("    let xs = [1]\n    let v: Int = xs.get(0)", DiagnosticCodes.AbsentValueNotHandled);
    }
}
