namespace Agni.Core;

internal sealed partial class CoreMachine
{
    private static object? Load(Frame frame, CoreLocal local) =>
        local.Kind == CoreLocalKind.MutParameter ? ((Cell)frame.Locals[local.Index]!).Value : frame.Locals[local.Index];

    private static void Store(Frame frame, CoreLocal local, object? value)
    {
        if (local.Kind == CoreLocalKind.MutParameter)
        {
            ((Cell)frame.Locals[local.Index]!).Value = value;
        }
        else
        {
            frame.Locals[local.Index] = value;
        }
    }

    private static Cell Reference(Frame frame, CoreLocal local) =>
        local.Kind == CoreLocalKind.MutParameter ? (Cell)frame.Locals[local.Index]! : new Cell(frame.Locals, local.Index);

    private static void WrapReferences(CoreFunction function, object?[] locals)
    {
        foreach (CoreLocal parameter in function.Parameters)
        {
            if (parameter.Kind == CoreLocalKind.MutParameter && locals[parameter.Index] is not Cell)
            {
                locals[parameter.Index] = new Cell([locals[parameter.Index]], 0);
            }
        }
    }

    private sealed class Cell(object?[] slots, int index)
    {
        public object? Value
        {
            get => slots[index];
            set => slots[index] = value;
        }
    }
}
