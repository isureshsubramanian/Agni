using System.Runtime.CompilerServices;
using Agni.Core;

namespace Agni.Obligations;

internal static class ProofCalls
{
    private static readonly ConditionalWeakTable<CoreProgram, HashSet<string>> Known = [];

    public static HashSet<string> Of(CoreProgram program) => Known.GetValue(program, Compute);

    private static HashSet<string> Compute(CoreProgram program)
    {
        var called = new HashSet<string>(StringComparer.Ordinal);
        foreach (CoreFunction function in program.Functions.Concat(program.Lemmas).Concat(program.Tests))
        {
            IEnumerable<CoreExpression> proof = function.IsLemma
                ? CoreWalk.Expressions(function.Body)
                : CoreWalk.Statements(function.Body).OfType<CoreProof>()
                    .SelectMany(static p => CoreWalk.Expressions(p.Steps).Concat(ProofSteps.Parts(p).SelectMany(CoreWalk.Within)));
            foreach (CoreCall call in proof.OfType<CoreCall>())
            {
                called.Add(call.Function);
            }
        }

        var work = new Stack<string>(called);
        while (work.Count > 0)
        {
            string name = work.Pop();
            if ((CoreWalk.IsPromiseHelper(name) || CoreDataNames.IsHelper(name)) && program.FindFunction(name) is { } helper)
            {
                foreach (CoreCall call in CoreWalk.Expressions(helper.Body).OfType<CoreCall>())
                {
                    if (called.Add(call.Function))
                    {
                        work.Push(call.Function);
                    }
                }
            }
        }

        return called;
    }
}
