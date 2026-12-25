using Agni.TestRunner;

namespace Agni.Web.Tests.Server;

internal sealed class CaseList
{
    private readonly List<string> _wrong = [];

    public void Is(string id, string what, bool right, object? got = null)
    {
        if (!right)
        {
            _wrong.Add(id + " " + what + ": " + got);
        }
    }

    public void Done() => Check.True(_wrong.Count == 0, string.Join("\n", _wrong));
}
