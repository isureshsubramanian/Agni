using System.Reflection.Metadata;

namespace Agni.Emit;

internal sealed class CodeGenSupport
{
    public const string StopPrefix = "Agni stopped the program: ";

    public const int StopExitCode = 70;

    private const int AwayFromZero = 1;

    private readonly CodeGenLibrary _library;

    public CodeGenSupport(ProgramWriter program, CodeGenLibrary library)
    {
        ArgumentNullException.ThrowIfNull(program);
        _library = library;
        ClassWriter type = program.DefineStaticClass("Agni.Generated", "Support");
        Stop = type.DefineMethod("Stop", ClrType.Void, [new NamedParameter("message", ClrType.AgniText)]);
        BoolText = type.DefineMethod("BoolText", ClrType.AgniText, [new NamedParameter("value", ClrType.AgniBool)]);
        IntText = type.DefineMethod("IntText", ClrType.AgniText, [new NamedParameter("value", ClrType.AgniInt)]);
        WithPoint = type.DefineMethod("WithPoint", ClrType.AgniText, [new NamedParameter("digits", ClrType.AgniText)]);
        FloatText = type.DefineMethod("FloatText", ClrType.AgniText, [new NamedParameter("value", ClrType.AgniFloat)]);
        RoundFloat = type.DefineMethod(
            "RoundFloat",
            ClrType.AgniInt,
            [new NamedParameter("value", ClrType.AgniFloat), new NamedParameter("location", ClrType.AgniText)]);
        WriteStop();
        WriteBoolText();
        WriteIntText();
        WriteWithPoint();
        WriteFloatText();
        WriteRoundFloat();
    }

    public MethodWriter Stop { get; }

    public MethodWriter BoolText { get; }

    public MethodWriter IntText { get; }

    public MethodWriter WithPoint { get; }

    public MethodWriter FloatText { get; }

    public MethodWriter RoundFloat { get; }

    private void WriteStop()
    {
        MethodWriter m = Stop;
        m.Call(_library.StandardError);
        m.LoadArgument(0);
        m.Call(_library.WriterWrite);
        m.Call(_library.StandardError);
        m.Call(_library.WriterFlush);
        m.LoadInt32(StopExitCode);
        m.Call(_library.Exit);
        m.Emit(ILOpCode.Ldnull);
        m.Emit(ILOpCode.Throw);
    }

    private void WriteBoolText()
    {
        MethodWriter m = BoolText;
        CodeLabel isFalse = m.DefineLabel();
        m.LoadArgument(0);
        m.Branch(ILOpCode.Brfalse, isFalse);
        m.LoadText("true");
        m.Return();
        m.MarkLabel(isFalse);
        m.LoadText("false");
        m.Return();
    }

    private void WriteIntText()
    {
        MethodWriter m = IntText;
        LocalSlot value = m.DeclareLocal(ClrType.AgniInt, null);
        m.LoadArgument(0);
        m.StoreLocal(value);
        m.LoadLocalAddress(value);
        m.Call(_library.InvariantCulture);
        m.Call(_library.IntToText);
        m.Return();
    }

    private void WriteWithPoint()
    {
        MethodWriter m = WithPoint;
        CodeLabel hasPoint = m.DefineLabel();
        m.LoadArgument(0);
        m.LoadInt32('.');
        m.Call(_library.IndexOf);
        m.LoadInt32(0);
        m.Branch(ILOpCode.Bge, hasPoint);
        m.LoadArgument(0);
        m.LoadText(".0");
        m.Call(_library.Concat);
        m.Return();
        m.MarkLabel(hasPoint);
        m.LoadArgument(0);
        m.Return();
    }

    private void WriteFloatText()
    {
        MethodWriter m = FloatText;
        LocalSlot value = m.DeclareLocal(ClrType.AgniFloat, null);
        LocalSlot digits = m.DeclareLocal(ClrType.AgniText, null);
        LocalSlot exponentAt = m.DeclareLocal(ClrType.ExitCode, null);
        LocalSlot exponent = m.DeclareLocal(ClrType.ExitCode, null);
        CodeLabel notNaN = m.DefineLabel();
        CodeLabel notPositive = m.DefineLabel();
        CodeLabel finite = m.DefineLabel();
        CodeLabel scientific = m.DefineLabel();

        m.LoadArgument(0);
        m.Call(_library.IsNaN);
        m.Branch(ILOpCode.Brfalse, notNaN);
        m.LoadText("NaN");
        m.Return();
        m.MarkLabel(notNaN);
        m.LoadArgument(0);
        m.Call(_library.IsPositiveInfinity);
        m.Branch(ILOpCode.Brfalse, notPositive);
        m.LoadText("Infinity");
        m.Return();
        m.MarkLabel(notPositive);
        m.LoadArgument(0);
        m.Call(_library.IsNegativeInfinity);
        m.Branch(ILOpCode.Brfalse, finite);
        m.LoadText("-Infinity");
        m.Return();

        m.MarkLabel(finite);
        m.LoadArgument(0);
        m.StoreLocal(value);
        m.LoadLocalAddress(value);
        m.LoadText("R");
        m.Call(_library.InvariantCulture);
        m.Call(_library.FloatToText);
        m.StoreLocal(digits);
        m.LoadLocal(digits);
        m.LoadInt32('E');
        m.Call(_library.IndexOf);
        m.StoreLocal(exponentAt);
        m.LoadLocal(exponentAt);
        m.LoadInt32(0);
        m.Branch(ILOpCode.Bge, scientific);
        m.LoadLocal(digits);
        m.Call(WithPoint);
        m.Return();

        m.MarkLabel(scientific);
        m.LoadLocal(digits);
        m.LoadInt32(0);
        m.LoadLocal(exponentAt);
        m.Call(_library.SubstringRange);
        m.Call(WithPoint);
        m.LoadText("e");
        m.Call(_library.Concat);
        m.LoadLocal(digits);
        m.LoadLocal(exponentAt);
        m.LoadInt32(1);
        m.Emit(ILOpCode.Add);
        m.Call(_library.SubstringFrom);
        m.Call(_library.InvariantCulture);
        m.Call(_library.Int32Parse);
        m.StoreLocal(exponent);
        m.LoadLocalAddress(exponent);
        m.Call(_library.InvariantCulture);
        m.Call(_library.Int32ToText);
        m.Call(_library.Concat);
        m.Return();
    }

    private void WriteRoundFloat()
    {
        MethodWriter m = RoundFloat;
        LocalSlot rounded = m.DeclareLocal(ClrType.AgniFloat, null);
        CodeLabel isNumber = m.DefineLabel();
        CodeLabel fail = m.DefineLabel();

        m.LoadArgument(0);
        m.LoadInt32(AwayFromZero);
        m.Call(_library.RoundAwayFromZero);
        m.StoreLocal(rounded);
        m.LoadLocal(rounded);
        m.LoadLocal(rounded);
        m.Branch(ILOpCode.Beq, isNumber);
        m.Branch(ILOpCode.Br, fail);
        m.MarkLabel(isNumber);
        m.LoadLocal(rounded);
        m.LoadFloat(-9223372036854775808.0);
        m.Branch(ILOpCode.Blt, fail);
        m.LoadLocal(rounded);
        m.LoadFloat(9223372036854775808.0);
        m.Branch(ILOpCode.Bge, fail);
        m.LoadLocal(rounded);
        m.Emit(ILOpCode.Conv_i8);
        m.Return();

        m.MarkLabel(fail);
        m.LoadText(StopPrefix + "decimal does not fit in a whole number in (");
        m.LoadArgument(0);
        m.Call(FloatText);
        m.Call(_library.Concat);
        m.LoadText(").round() at ");
        m.Call(_library.Concat);
        m.LoadArgument(1);
        m.Call(_library.Concat);
        m.LoadText("\n");
        m.Call(_library.Concat);
        m.Call(Stop);
        m.Emit(ILOpCode.Ldnull);
        m.Emit(ILOpCode.Throw);
    }
}
