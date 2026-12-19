using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private void WriteData(CoreExpression expression)
    {
        switch (expression)
        {
            case CoreConstruct made:
                foreach (CoreExpression field in made.Fields)
                {
                    WriteExpression(field);
                }

                _method.NewData(CaseOf(made.Type, made.Case));
                break;
            case CoreIsCase test:
                WriteExpression(test.Value);
                _method.IsCase(CaseOf(test.Value.Type, test.Case));
                break;
            case CoreGetField read:
                WriteExpression(read.Value);
                _method.LoadField(CaseOf(read.Value.Type, read.Case), read.Field);
                break;
            default:
                throw new InvalidOperationException("The code generator does not know the core expression " + expression.GetType().Name + ".");
        }
    }

    private DataCaseWriter CaseOf(CoreType type, string caseName) =>
        _context.Data.TryGetValue(type.Name, out DataTypeWriter? data)
            ? data.Case(caseName)
            : throw new InvalidOperationException("The code generator does not know the type " + type.Name + ".");
}
