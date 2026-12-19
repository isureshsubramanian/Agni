using System.Reflection.Metadata;
using Agni.Emit;

namespace Agni.Tests.Functions;

internal static class SamplePrograms
{
    public const string HelloSource = "fn main() {\n    let total = 40 + 2\n    print(\"hello from Agni: \" + total)\n}\n";

    public static ProgramWriter Hello(WriterKit kit, string name)
    {
        ProgramWriter program = kit.NewProgram(name);
        SourceDocument source = program.AddDocument("hello.agni", HelloSource);
        ClassWriter type = program.DefineStaticClass("Hello", "Program");
        MethodWriter main = WriterKit.DefineMain(type);
        LocalSlot total = main.DeclareLocal(ClrType.AgniInt, "total");
        main.MarkSequencePoint(source, new SourceSpan(2, 5, 2, 23));
        main.LoadInt(40);
        main.LoadInt(2);
        main.Emit(ILOpCode.Add_ovf);
        main.StoreLocal(total);
        main.MarkSequencePoint(source, new SourceSpan(3, 5, 3, 41));
        main.LoadText("hello from Agni: ");
        main.Call(kit.Method("System.Console", "Write", ClrType.AgniText));
        main.LoadLocal(total);
        main.Call(kit.WriteLine(ClrType.AgniInt));
        main.MarkSequencePoint(source, new SourceSpan(4, 1, 4, 2));
        main.Return();
        program.SetEntryPoint(main);
        return program;
    }

    public static ProgramWriter Factorial(WriterKit kit, string name, long argument)
    {
        ProgramWriter program = kit.NewProgram(name);
        SourceDocument source = program.AddDocument("factorial.agni", sourceText: null);
        ClassWriter type = program.DefineStaticClass(string.Empty, "Program");

        MethodWriter factorial = type.DefineMethod("factorial", ClrType.AgniInt, [new NamedParameter("n", ClrType.AgniInt)]);
        CodeLabel recurse = factorial.DefineLabel();
        factorial.MarkSequencePoint(source, new SourceSpan(2, 5, 2, 30));
        factorial.LoadArgument(0);
        factorial.LoadInt(1);
        factorial.Branch(ILOpCode.Bgt, recurse);
        factorial.LoadInt(1);
        factorial.Return();
        factorial.MarkLabel(recurse);
        factorial.MarkSequencePoint(source, new SourceSpan(3, 5, 3, 33));
        factorial.LoadArgument(0);
        factorial.LoadArgument(0);
        factorial.LoadInt(1);
        factorial.Emit(ILOpCode.Sub_ovf);
        factorial.Call(factorial);
        factorial.Emit(ILOpCode.Mul_ovf);
        factorial.Return();

        MethodWriter main = WriterKit.DefineMain(type);
        main.MarkSequencePoint(source, new SourceSpan(7, 5, 7, 30));
        main.LoadInt(argument);
        main.Call(factorial);
        main.Call(kit.WriteLine(ClrType.AgniInt));
        main.Return();
        program.SetEntryPoint(main);
        return program;
    }

    public static ProgramWriter SumLoop(WriterKit kit, string name, long limit)
    {
        ProgramWriter program = kit.NewProgram(name);
        SourceDocument source = program.AddDocument("sum.agni", sourceText: null);
        ClassWriter type = program.DefineStaticClass("Sums", "Program");
        MethodWriter main = WriterKit.DefineMain(type);
        LocalSlot counter = main.DeclareLocal(ClrType.AgniInt, "i");
        LocalSlot total = main.DeclareLocal(ClrType.AgniInt, "total");
        CodeLabel check = main.DefineLabel();
        CodeLabel done = main.DefineLabel();

        main.MarkSequencePoint(source, new SourceSpan(2, 5, 2, 14));
        main.LoadInt(1);
        main.StoreLocal(counter);
        main.MarkSequencePoint(source, new SourceSpan(3, 5, 3, 18));
        main.LoadInt(0);
        main.StoreLocal(total);
        main.MarkLabel(check);
        main.MarkSequencePoint(source, new SourceSpan(4, 5, 4, 23));
        main.LoadLocal(counter);
        main.LoadInt(limit);
        main.Branch(ILOpCode.Bgt, done);
        main.MarkSequencePoint(source, new SourceSpan(5, 9, 5, 28));
        main.LoadLocal(total);
        main.LoadLocal(counter);
        main.Emit(ILOpCode.Add_ovf);
        main.StoreLocal(total);
        main.MarkSequencePoint(source, new SourceSpan(6, 9, 6, 19));
        main.LoadLocal(counter);
        main.LoadInt(1);
        main.Emit(ILOpCode.Add_ovf);
        main.StoreLocal(counter);
        main.Branch(ILOpCode.Br, check);
        main.MarkLabel(done);
        main.MarkSequencePoint(source, new SourceSpan(8, 5, 8, 17));
        main.LoadLocal(total);
        main.Call(kit.WriteLine(ClrType.AgniInt));
        main.Return();
        program.SetEntryPoint(main);
        return program;
    }
}
