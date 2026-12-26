using System.Globalization;
using System.Text.Json;

namespace Agni.Runtime;

public sealed partial class JsonInput
{
    private const NumberStyles WrittenNumber = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;

    internal long ReadIntWord()
    {
        if (Word() is { } written && long.TryParse(written, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value)
            && string.Equals(value.ToString(CultureInfo.InvariantCulture), written, StringComparison.Ordinal))
        {
            if (value is >= -JsonMessages.LargestNumber and <= JsonMessages.LargestNumber)
            {
                return value;
            }

            Wrong(JsonMessages.NumberRange);
            return 0;
        }

        Wrong(JsonMessages.WholeNumber);
        return 0;
    }

    internal double ReadFloatWord()
    {
        if (Word() is { } written && SettingsNumbers.IsWrittenFully(written)
            && double.TryParse(written, WrittenNumber, CultureInfo.InvariantCulture, out double value))
        {
            if (double.IsFinite(value))
            {
                return value;
            }

            Wrong(JsonMessages.FloatRange);
            return 0;
        }

        Wrong(JsonMessages.Number);
        return 0;
    }

    internal bool ReadBoolWord()
    {
        string? written = Word();
        if (written is "true" or "false")
        {
            return written == "true";
        }

        Wrong(JsonMessages.Bool);
        return false;
    }

    private string? Word() => _at.Type == JsonTokenType.String ? TextHere() : null;
}
