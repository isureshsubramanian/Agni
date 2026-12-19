namespace Agni.Core;

internal sealed partial class CoreMachine
{
    private object? EvaluateData(CoreExpression expression, Frame frame)
    {
        switch (expression)
        {
            case CoreConstruct made:
                return new CoreDataValue(made.Type.Name, made.Case, EvaluateAll(made.Fields, frame));
            case CoreIsCase test:
                return string.Equals(Data(Evaluate(test.Value, frame)).Case, test.Case, StringComparison.Ordinal);
            case CoreGetField read:
                CoreDataValue value = Data(Evaluate(read.Value, frame));
                return string.Equals(value.Case, read.Case, StringComparison.Ordinal)
                    ? value.Fields[read.Field]
                    : throw new InvalidOperationException($"The core form read field {read.Field} of case {read.Case} from a {value.Case}.");
            default:
                throw new NotSupportedException($"Unknown core expression {expression.GetType().Name}.");
        }
    }

    private static CoreDataValue Data(object? value) =>
        value as CoreDataValue ?? throw new InvalidOperationException("The core form expected a record or choice value.");
}
