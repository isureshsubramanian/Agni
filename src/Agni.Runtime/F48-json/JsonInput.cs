using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Agni.Runtime;

public sealed partial class JsonInput
{
    private const int MostProblems = 20;

    private const long LargestMost = 1_000_000;

    private const int ReadAhead = 32;

    private readonly byte[] _bytes = [];
    private readonly long _most;
    private readonly bool _ignoreUnknown;
    private readonly List<Frame> _frames = [];
    private readonly Token[] _ahead = new Token[ReadAhead];
    private readonly Dictionary<string, JsonFields> _fields = new(ReferenceEqualityComparer.Instance);
    private List<(string Place, string Message)> _problems = [];
    private Token _at;
    private Chunk _chunk;
    private int _used;
    private int _filled;
    private (long Line, long Column)? _broken;
    private int _open;
    private string? _stopped;
    private long _failures;

    internal JsonInput(string text, long most, bool ignoreUnknown, SourceLocation location)
    {
        ArgumentNullException.ThrowIfNull(text);
        JsonVersion.Check(location);
        _most = most;
        _ignoreUnknown = ignoreUnknown;
        _chunk.NextState = new JsonReaderState(new JsonReaderOptions { MaxDepth = JsonText.DeepestLevel + 1 });
        if (most is < 1 or > LargestMost)
        {
            Stop(JsonMessages.TooLarge, JsonMessages.WholeText, JsonMessages.WrongMost);
            return;
        }

        if (JsonText.Forbidden(text, coded: true) is { } forbidden)
        {
            Stop(JsonMessages.NotJson, JsonText.Spot(text, forbidden.At), forbidden.Problem);
            return;
        }

        _bytes = Encoding.UTF8.GetBytes(text);
        Next();
    }

    internal long Failures => _failures;

    internal bool IsGood(long before) => _stopped is null && _failures == before;

    internal string ErrorKind => _stopped ?? JsonMessages.DoesNotFit;

    internal IReadOnlyList<(string Place, string Message)> Problems => _problems;

    private ReadOnlySpan<byte> Written => _bytes.AsSpan(_at.Start, _at.Length);

    internal bool Finish()
    {
        while (_stopped is null && _at.Type != JsonTokenType.None)
        {
            Next();
        }

        return _failures == 0;
    }

    internal void Report(string message)
    {
        if (_stopped is not null)
        {
            return;
        }

        _failures++;
        if (_problems.Count < MostProblems)
        {
            _problems.Add((Where(), message));
        }
    }

    private void Stop(string kind, string place, string message)
    {
        _problems = [(place, message)];
        Halt(kind);
    }

    private void Halt(string kind)
    {
        _failures++;
        _stopped = kind;
        _at.Type = JsonTokenType.None;
    }

    private void TooLarge(string message) => Stop(JsonMessages.TooLarge, Where(), message);

    private void Wrong(string message)
    {
        Report(message);
        Skip();
    }

    private void ReportAt(string name, string message)
    {
        Enter(null).Name = name;
        Report(message);
        _open--;
    }

    private string Where()
    {
        var place = new StringBuilder();
        for (int i = 0; i < _open; i++)
        {
            Frame frame = _frames[i];
            if (frame.Name is { } name)
            {
                place.Append(place.Length > 0 ? "." : string.Empty).Append(name);
            }
            else if (frame.Key is { } key)
            {
                place.Append('[').Append(key).Append(']');
            }
            else if (frame.Count > 0)
            {
                place.Append('[').Append((frame.Count - 1).ToString(CultureInfo.InvariantCulture)).Append(']');
            }
        }

        return place.Length == 0 ? JsonMessages.WholeText : place.ToString();
    }

    private Frame Top => _frames[_open - 1];

    private Frame Enter(JsonFields? fields)
    {
        if (_open == _frames.Count)
        {
            _frames.Add(new Frame());
        }

        Frame frame = _frames[_open++];
        frame.Begin(fields);
        return frame;
    }

    private void Next()
    {
        if (_stopped is not null)
        {
            return;
        }

        if (_used == _filled)
        {
            if (_broken is { } broken)
            {
                Stop(JsonMessages.NotJson, JsonText.Spot(_bytes, broken.Line, broken.Column), JsonMessages.Broken);
                return;
            }

            _chunk = _chunk.After;
            Fill();
            if (_filled == 0)
            {
                _at.Type = JsonTokenType.None;
                if (_broken is not null)
                {
                    Next();
                }

                return;
            }
        }

        _at = _ahead[_used++];
        if (_at.Type is JsonTokenType.StartObject or JsonTokenType.StartArray && _at.Depth >= JsonText.DeepestLevel)
        {
            TooLarge(JsonMessages.TooDeep);
        }
    }

    private void Fill()
    {
        _used = 0;
        _filled = 0;
        _broken = null;
        var reader = new Utf8JsonReader(_bytes.AsSpan(_chunk.Position), isFinalBlock: true, _chunk.State);
        try
        {
            while (_filled < ReadAhead && reader.Read())
            {
                int quote = reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName ? 1 : 0;
                _ahead[_filled++] = new Token
                {
                    Type = reader.TokenType,
                    Depth = (byte)reader.CurrentDepth,
                    Escaped = reader.ValueIsEscaped,
                    Start = _chunk.Position + (int)reader.TokenStartIndex + quote,
                    Length = reader.ValueSpan.Length,
                };
            }
        }
        catch (JsonException broken)
        {
            _broken = (broken.LineNumber ?? 0, broken.BytePositionInLine ?? 0);
            return;
        }

        _chunk.Next = _chunk.Position + (int)reader.BytesConsumed;
        _chunk.NextState = reader.CurrentState;
    }

    private Mark Remember() => new() { At = _at, Chunk = _chunk, Used = _used };

    private void Return(in Mark mark)
    {
        if (_chunk.Position != mark.Chunk.Position)
        {
            _chunk = mark.Chunk;
            Fill();
        }

        _at = mark.At;
        _used = mark.Used;
    }

    private void Skip()
    {
        if (_at.Type is not (JsonTokenType.StartObject or JsonTokenType.StartArray))
        {
            return;
        }

        int level = _at.Depth;
        do
        {
            Next();
        }
        while (_stopped is null && _at.Depth > level);
    }

    private void SkipChecked()
    {
        if (_at.Type is not (JsonTokenType.StartObject or JsonTokenType.StartArray))
        {
            return;
        }

        int outside = _open;
        Enter(null).IsObject = _at.Type == JsonTokenType.StartObject;
        while (_open > outside)
        {
            int inside = _open;
            _open = outside;
            Next();
            if (_stopped is not null)
            {
                return;
            }

            _open = inside;
            if (_at.Type is JsonTokenType.EndObject or JsonTokenType.EndArray)
            {
                _open--;
                continue;
            }

            Frame frame = Top;
            if (_at.Type == JsonTokenType.PropertyName)
            {
                frame.Count++;
                CheckUnknownName(frame);
                continue;
            }

            frame.Count += frame.IsObject ? 0 : 1;
            if (_at.Type is JsonTokenType.StartObject or JsonTokenType.StartArray)
            {
                Enter(null).IsObject = _at.Type == JsonTokenType.StartObject;
            }
        }
    }

    private void CheckUnknownName(Frame frame)
    {
        string name = TextHere();
        ShowName(frame, name);
        if (!frame.Unknown.Add(name))
        {
            Report(JsonMessages.Twice);
        }
    }

    private static void ShowName(Frame frame, string name)
    {
        bool shown = JsonText.IsShown(name);
        frame.Name = shown ? name : null;
        frame.Key = shown ? null : string.Create(CultureInfo.InvariantCulture, $"field {frame.Count}");
    }

    private string TextHere()
    {
        if (!_at.Escaped)
        {
            return Encoding.UTF8.GetString(Written);
        }

        var one = new Utf8JsonReader(_bytes.AsSpan(_at.Start - 1, _at.Length + 2));
        one.Read();
        return one.GetString() ?? string.Empty;
    }

    private int FieldHere(JsonFields fields, int likely) =>
        fields.Find(_at.Escaped ? Encoding.UTF8.GetBytes(TextHere()) : Written, likely);

    private bool IsKindHere() => _at.Escaped ? TextHere() == JsonFieldNames.Kind : Written.SequenceEqual("kind"u8);

    private struct Token
    {
        public int Start;
        public int Length;
        public JsonTokenType Type;
        public byte Depth;
        public bool Escaped;
    }

    private struct Chunk
    {
        public int Position;
        public JsonReaderState State;
        public int Next;
        public JsonReaderState NextState;

        public readonly Chunk After => new() { Position = Next, State = NextState };
    }

    private struct Mark
    {
        public Token At;
        public Chunk Chunk;
        public int Used;
    }

    private sealed class Frame
    {
        private bool[] _seen = [];

        public JsonFields? Fields { get; private set; }

        public Span<bool> Seen => _seen.AsSpan(0, Fields?.Names.Count ?? 0);

        public HashSet<string>? Keys { get; set; }

        public HashSet<string> Unknown { get; private set; } = new(StringComparer.Ordinal);

        public bool IsObject { get; set; }

        public string? Name { get; set; }

        public string? Key { get; set; }

        public string EntryKey { get; set; } = string.Empty;

        public int Next { get; set; }

        public long Count { get; set; }

        public void Begin(JsonFields? fields)
        {
            Fields = fields;
            Keys = null;
            if (Unknown.Count > JsonText.MostFields)
            {
                Unknown = new HashSet<string>(StringComparer.Ordinal);
            }
            else
            {
                Unknown.Clear();
            }

            Name = null;
            Key = null;
            EntryKey = string.Empty;
            Next = 0;
            Count = 0;
            if (fields is null)
            {
                return;
            }

            if (_seen.Length < fields.Names.Count)
            {
                _seen = new bool[fields.Names.Count];
            }
            else
            {
                Seen.Clear();
            }
        }
    }
}
