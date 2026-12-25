using System.Globalization;
using System.Text.Json;

namespace Agni.Runtime;

public sealed partial class JsonInput
{
    internal bool IsNull => _at.Type == JsonTokenType.Null;

    internal long ReadInt()
    {
        if (_at.Type != JsonTokenType.Number || !JsonText.IsPlain(Written))
        {
            Wrong(JsonMessages.WholeNumber);
            return 0;
        }

        if (JsonText.TryWhole(Written, out long value) && value is >= -JsonMessages.LargestNumber and <= JsonMessages.LargestNumber)
        {
            return value;
        }

        Report(JsonMessages.NumberRange);
        return 0;
    }

    internal long ReadIntText()
    {
        if (_at.Type == JsonTokenType.String)
        {
            string written = TextHere();
            if (long.TryParse(written, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value)
                && string.Equals(value.ToString(CultureInfo.InvariantCulture), written, StringComparison.Ordinal))
            {
                return value;
            }
        }

        Wrong(JsonMessages.NumberAsText);
        return 0;
    }

    internal double ReadFloat()
    {
        if (_at.Type != JsonTokenType.Number)
        {
            Wrong(JsonMessages.Number);
            return 0;
        }

        if (double.TryParse(Written, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value))
        {
            return value;
        }

        Report(JsonMessages.FloatRange);
        return 0;
    }

    internal bool ReadBool()
    {
        if (_at.Type is not (JsonTokenType.True or JsonTokenType.False))
        {
            Wrong(JsonMessages.Bool);
        }

        return _at.Type == JsonTokenType.True;
    }

    internal byte ReadByte()
    {
        if (_at.Type == JsonTokenType.Number && JsonText.IsPlain(Written) && JsonText.TryWhole(Written, out long value) && value is >= 0 and <= byte.MaxValue)
        {
            return (byte)value;
        }

        Wrong(JsonMessages.Byte);
        return 0;
    }

    internal string ReadText()
    {
        if (_at.Type == JsonTokenType.String)
        {
            return TextHere();
        }

        Wrong(JsonMessages.Text);
        return string.Empty;
    }

    internal bool BeginList()
    {
        if (_at.Type != JsonTokenType.StartArray)
        {
            Wrong(JsonMessages.List);
            return false;
        }

        Enter(null);
        return true;
    }

    internal bool NextItem()
    {
        if (_stopped is not null)
        {
            return false;
        }

        Next();
        if (_stopped is not null)
        {
            return false;
        }

        if (_at.Type == JsonTokenType.EndArray)
        {
            _open--;
            return false;
        }

        Frame frame = Top;
        if (frame.Count == _most)
        {
            _open--;
            TooLarge(string.Create(CultureInfo.InvariantCulture, $"has more than {_most} items"));
            return false;
        }

        frame.Count++;
        return true;
    }

    internal bool BeginMap()
    {
        if (_at.Type != JsonTokenType.StartObject)
        {
            Wrong(JsonMessages.Object);
            return false;
        }

        Enter(null).Keys = new HashSet<string>(StringComparer.Ordinal);
        return true;
    }

    internal bool NextEntry()
    {
        if (_stopped is not null)
        {
            return false;
        }

        Next();
        if (_stopped is not null)
        {
            return false;
        }

        if (_at.Type == JsonTokenType.EndObject)
        {
            _open--;
            return false;
        }

        Frame frame = Top;
        if (frame.Count == _most)
        {
            _open--;
            TooLarge(string.Create(CultureInfo.InvariantCulture, $"has more than {_most} entries"));
            return false;
        }

        frame.Count++;
        string key = TextHere();
        frame.EntryKey = key;
        frame.Key = JsonText.IsShown(key) ? "\"" + key + "\"" : string.Create(CultureInfo.InvariantCulture, $"entry {frame.Count}");
        if (!frame.Keys!.Add(key))
        {
            Report(JsonMessages.Twice);
        }

        Next();
        return _stopped is null;
    }

    internal string EntryKey => _stopped is null ? Top.EntryKey : string.Empty;

    internal bool BeginRecord(string described)
    {
        if (_at.Type != JsonTokenType.StartObject)
        {
            Wrong(JsonMessages.Object);
            return false;
        }

        Enter(FieldsOf(described));
        return true;
    }

    private JsonFields FieldsOf(string described)
    {
        if (!_fields.TryGetValue(described, out JsonFields? fields))
        {
            fields = new JsonFields(described);
            _fields.Add(described, fields);
        }

        return fields;
    }

    internal long NextField()
    {
        while (_stopped is null)
        {
            Frame frame = Top;
            JsonFields fields = frame.Fields!;
            frame.Name = null;
            Next();
            if (_stopped is not null)
            {
                return -1;
            }

            if (_at.Type == JsonTokenType.EndObject)
            {
                EndRecord(frame, fields);
                return -1;
            }

            if (frame.Count++ == JsonText.MostFields)
            {
                frame.Count = 0;
                TooLarge(JsonMessages.TooManyFields);
                return -1;
            }

            if (fields.HasKind && IsKindHere())
            {
                Next();
                continue;
            }

            int found = FieldHere(fields, frame.Next);
            if (found < 0)
            {
                SkipUnknown(frame);
                continue;
            }

            frame.Name = fields.Names[found];
            Next();
            if (!frame.Seen[found])
            {
                frame.Seen[found] = true;
                frame.Next = found + 1;
                return _stopped is null ? found : -1;
            }

            Wrong(JsonMessages.Twice);
        }

        return -1;
    }

    private void SkipUnknown(Frame frame)
    {
        string name = TextHere();
        if (JsonText.IsShown(name))
        {
            frame.Name = name;
        }
        else
        {
            frame.Key = string.Create(CultureInfo.InvariantCulture, $"field {frame.Count}");
        }

        if (!_ignoreUnknown)
        {
            Report(JsonMessages.Unknown);
        }

        Next();
        Skip();
        frame.Name = null;
        frame.Key = null;
    }

    private void EndRecord(Frame frame, JsonFields fields)
    {
        for (int i = 0; i < fields.Names.Count; i++)
        {
            if (!frame.Seen[i] && !fields.IsOptional(i))
            {
                frame.Name = fields.Names[i];
                Report(JsonMessages.Missing);
            }
        }

        if (_stopped is null)
        {
            _open--;
        }
    }

    internal long ReadName(string described)
    {
        JsonFields names = FieldsOf(described);
        if (_at.Type == JsonTokenType.String && FieldHere(names, 0) is >= 0 and var found)
        {
            return found;
        }

        Wrong(JsonMessages.OneOf(names.Names));
        return -1;
    }

    internal long FindKind(string described)
    {
        JsonFields names = FieldsOf(described);
        if (_at.Type != JsonTokenType.StartObject)
        {
            Wrong(JsonMessages.ObjectWithKind);
            return -1;
        }

        Mark start = Remember();
        int found = -1;
        int kinds = 0;
        int fields = 0;
        while (true)
        {
            Next();
            if (_stopped is not null)
            {
                return -1;
            }

            if (_at.Type == JsonTokenType.EndObject)
            {
                break;
            }

            if (fields++ == JsonText.MostFields)
            {
                TooLarge(JsonMessages.TooManyFields);
                return -1;
            }

            bool isKind = IsKindHere();
            Next();
            if (isKind)
            {
                kinds++;
                found = _at.Type == JsonTokenType.String ? FieldHere(names, 0) : -1;
            }

            Skip();
        }

        if (kinds == 1 && found >= 0)
        {
            Return(start);
            return found;
        }

        ReportAt(JsonFieldNames.Kind, kinds switch
        {
            0 => JsonMessages.Missing,
            1 => JsonMessages.OneOf(names.Names),
            _ => JsonMessages.Twice,
        });
        return -1;
    }
}
