using System.Buffers;
using System.Globalization;
using System.Text;

namespace Agni.Runtime;

public sealed class JsonOutput
{
    private static readonly SearchValues<char> Coded = SearchValues.Create(
        [.. Enumerable.Range(0, 32).Select(static x => (char)x), '"', '\\', '<', '>', '&', '\u007f', '\u2028', '\u2029']);

    private const int LongestNumber = 20;

    private readonly StringBuilder _text = new();
    private readonly List<Level> _levels = [];
    private int _open;

    internal JsonOutput(SourceLocation location)
    {
        JsonVersion.Check(location);
    }

    internal string? Problem { get; private set; }

    internal string Place { get; private set; } = JsonMessages.WholeValue;

    internal string Text => _text.ToString();

    internal void WriteInt(long value)
    {
        if (value is < -JsonMessages.LargestNumber or > JsonMessages.LargestNumber)
        {
            Fail(JsonMessages.WriteNumber);
            return;
        }

        AddNumber(value);
    }

    internal void WriteIntText(long value)
    {
        Add("\"");
        AddNumber(value);
        Add("\"");
    }

    internal void WriteFloat(double value)
    {
        if (!double.IsFinite(value))
        {
            Fail(JsonMessages.WriteFloat);
            return;
        }

        Add(value.ToString("R", CultureInfo.InvariantCulture));
    }

    private void AddNumber(long value)
    {
        Span<char> digits = stackalloc char[LongestNumber];
        value.TryFormat(digits, out int length, default, CultureInfo.InvariantCulture);
        Add(digits[..length]);
    }

    internal void Add(ReadOnlySpan<char> written)
    {
        if (Problem is not null)
        {
            return;
        }

        if ((long)_text.Length + written.Length > SizeLimit.LargestText)
        {
            Fail(JsonMessages.WriteLong);
            return;
        }

        _text.Append(written);
    }

    internal void WriteText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (Problem is not null)
        {
            return;
        }

        if (JsonText.Forbidden(value, coded: false) is { } forbidden)
        {
            Fail(forbidden.Problem == JsonMessages.HalfCharacter ? JsonMessages.WriteHalf : JsonMessages.WriteReserved);
            return;
        }

        if ((long)_text.Length + value.Length + 2 > SizeLimit.LargestText)
        {
            Fail(JsonMessages.WriteLong);
            return;
        }

        _text.Append('"');
        ReadOnlySpan<char> rest = value;
        while (true)
        {
            int next = rest.IndexOfAny(Coded);
            if (next < 0)
            {
                _text.Append(rest);
                break;
            }

            _text.Append(rest[..next]);
            WriteCode(rest[next]);
            rest = rest[(next + 1)..];
            if (_text.Length > SizeLimit.LargestText - rest.Length - 1)
            {
                Fail(JsonMessages.WriteLong);
                return;
            }
        }

        _text.Append('"');
    }

    private void WriteCode(char value)
    {
        switch (value)
        {
            case '"':
                _text.Append("\\\"");
                break;
            case '\\':
                _text.Append("\\\\");
                break;
            case '\n':
                _text.Append("\\n");
                break;
            case '\r':
                _text.Append("\\r");
                break;
            case '\t':
                _text.Append("\\t");
                break;
            default:
                _text.Append("\\u").Append(((int)value).ToString("X4", CultureInfo.InvariantCulture));
                break;
        }
    }

    internal bool OpenList() => Open('[', isList: true);

    internal bool OpenObject(string kind)
    {
        if (!Open('{', isList: false))
        {
            return false;
        }

        if (kind.Length > 0)
        {
            Field(JsonFieldNames.Kind);
            WriteText(kind);
        }

        return true;
    }

    private Level Top => _levels[_open - 1];

    private bool Open(char bracket, bool isList)
    {
        if (Problem is null && _open == JsonText.DeepestLevel)
        {
            Fail(JsonMessages.TooDeep);
        }

        if (Problem is not null)
        {
            return false;
        }

        _text.Append(bracket);
        if (_open == _levels.Count)
        {
            _levels.Add(new Level());
        }

        _levels[_open++].Begin(isList);
        return true;
    }

    internal bool Item()
    {
        if (Problem is not null)
        {
            return false;
        }

        Level level = Top;
        if (level.Count++ > 0)
        {
            _text.Append(',');
        }

        return true;
    }

    internal void Field(string name)
    {
        if (!Item())
        {
            return;
        }

        Level level = Top;
        level.Name = name;
        if (level.Find(name) is { } written)
        {
            Add(written);
            return;
        }

        int start = _text.Length;
        WriteText(name);
        Add(":");
        if (level.IsNew && Problem is null)
        {
            level.Keep(name, _text.ToString(start, _text.Length - start));
        }
    }

    internal bool Entry(string key)
    {
        if (Item())
        {
            Top.Key = JsonText.IsShown(key) ? "\"" + key + "\"" : string.Create(CultureInfo.InvariantCulture, $"entry {Top.Count}");
            WriteText(key);
            Add(":");
        }

        return Problem is null;
    }

    internal void Close()
    {
        if (Problem is null)
        {
            Add(Top.IsList ? "]" : "}");
            _open--;
        }
    }

    private void Fail(string message)
    {
        if (Problem is not null)
        {
            return;
        }

        var place = new StringBuilder();
        for (int i = 0; i < _open; i++)
        {
            Level level = _levels[i];
            if (level.Name is { } name)
            {
                place.Append(place.Length > 0 ? "." : string.Empty).Append(name);
            }
            else if (level.Key is { } key)
            {
                place.Append('[').Append(key).Append(']');
            }
            else if (level.IsList)
            {
                place.Append('[').Append((level.Count - 1).ToString(CultureInfo.InvariantCulture)).Append(']');
            }
        }

        Problem = message;
        Place = place.Length == 0 ? JsonMessages.WholeValue : place.ToString();
        _text.Clear();
    }

    private sealed class Level
    {
        private List<(string Name, string Written)>? _written;
        private bool _begun;
        private bool _again;

        public bool IsList { get; private set; }

        public bool IsNew => _again && Count - 1 == (_written?.Count ?? 0);

        public long Count { get; set; }

        public string? Name { get; set; }

        public string? Key { get; set; }

        public string? Find(string name)
        {
            int at = (int)Count - 1;
            return _written is not null && at < _written.Count && ReferenceEquals(_written[at].Name, name) ? _written[at].Written : null;
        }

        public void Keep(string name, string written) => (_written ??= []).Add((name, written));

        public void Begin(bool isList)
        {
            _again = _begun;
            _begun = true;
            IsList = isList;
            Count = 0;
            Name = null;
            Key = null;
        }
    }
}
