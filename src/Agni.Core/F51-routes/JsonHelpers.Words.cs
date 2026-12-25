using Agni.Semantics;

namespace Agni.Core;

internal sealed partial class JsonHelpers
{
    public string FromWords(AgniType type) => WordHelper(CoreJson.Prefix + "fromwords$" + KeyOf(type), b => b.From(type));

    private string WordReader(AgniType type) => WordHelper(CoreJson.Prefix + "readwords$" + KeyOf(type), b => b.Reader(type));

    private string WordHelper(string name, Func<Builder, CoreFunction> build)
    {
        if (_made.Add(name))
        {
            _into.Add(build(new Builder(this, name) { Words = true }));
        }

        return name;
    }

    private sealed partial class Builder
    {
        public bool Words { get; init; }
    }
}
