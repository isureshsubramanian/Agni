using System.Numerics;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    private const int JsonDepth = 4;

    private Sym JsonResult(CoreCall call, List<Sym> values, PathState path, bool promise)
    {
        if (promise || binders.Count != 0)
        {
            return Limited(Limits.Json, call.Type, "json", path);
        }

        path.Note(Limits.Json);
        Sym answer = FreshReal(call.Type, null, "json", path);
        if (values is [_, IntSym { Term: var most }, _])
        {
            JsonSizes(answer, most, Formula.True, 0, path);
        }

        return answer;
    }

    private void JsonSizes(Sym value, Term most, Formula when, int depth, PathState path)
    {
        switch (value)
        {
            case ListSym list:
                path.Assume(Formula.IfThen(when, Formula.AtMost(list.Length, most)));
                names.Limited.TryAdd(list.List.Text, Limits.Json);
                break;
            case SetSym set:
                JsonSizes(set.Items, most, when, depth, path);
                break;
            case DataSym data when depth < JsonDepth && !CoreBuiltInData.IsJson(data.Type.Type):
                for (int i = 0; i < data.Fields.Count; i++)
                {
                    Formula inside = data.Type.IsChoice ? Formula.Both(when, Formula.Equal(data.Tag, Term.Number(new BigInteger(i)))) : when;
                    foreach (Sym field in data.Fields[i])
                    {
                        JsonSizes(field, most, inside, depth + 1, path);
                    }
                }

                break;
        }
    }
}
