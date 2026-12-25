using System.Globalization;
using System.Reflection.Metadata;
using Agni.Core;
using Agni.Semantics;

namespace Agni.Emit;

internal static partial class WebEntry
{
    public const string ReadName = "Read";

    public const string WriteName = "Write";

    private const long Most = JsonTypes.UsualMost;

    private static void WriteParts(CodeGenContext context, ClassWriter type, ClrType call)
    {
        CoreProgram program = context.Program;
        var reads = new List<MethodWriter>();
        var writes = new List<MethodWriter>();
        for (int number = 0; number < program.Routes.Count; number++)
        {
            CoreRoute route = program.Routes[number];
            CoreFunction handler = program.Functions.First(f => string.Equals(f.Name, route.Function, StringComparison.Ordinal));
            reads.Add(WriteRead(context, type, route, number, call));
            writes.Add(WriteWrite(context, type, route, handler, number, call));
        }

        ReferenceCatalog catalog = context.Catalog!;
        MethodWriter read = type.DefineMethod(ReadName, ClrType.Void, [new NamedParameter("route", ClrType.AgniInt), new NamedParameter("call", call)]);
        WriteDispatch(read, catalog, call, reads, [1]);
        MethodWriter write = type.DefineMethod(WriteName, ClrType.Void,
            [new NamedParameter("route", ClrType.AgniInt), new NamedParameter("answer", ClrType.AnyObject), new NamedParameter("call", call)]);
        WriteDispatch(write, catalog, call, writes, [1, 2]);
    }

    private static void WriteDispatch(MethodWriter method, ReferenceCatalog catalog, ClrType call, List<MethodWriter> routes, int[] passed)
    {
        for (int i = 0; i < routes.Count; i++)
        {
            CodeLabel next = method.DefineLabel();
            method.LoadArgument(0);
            method.LoadInt(i);
            method.Branch(ILOpCode.Bne_un, next);
            foreach (int argument in passed)
            {
                method.LoadArgument(argument);
            }

            method.Call(routes[i]);
            method.Return();
            method.MarkLabel(next);
        }

        method.LoadArgument(0);
        method.Call(Found(catalog.FindMethod(call, "NoRoute", [ClrType.AgniInt])));
        method.Return();
    }

    private static MethodWriter WriteRead(CodeGenContext context, ClassWriter type, CoreRoute route, int number, ClrType call)
    {
        ReferenceCatalog catalog = context.Catalog!;
        ClrType index = ClrType.Runtime("System", "Int32");
        MethodWriter read = type.DefineMethod("$read$" + number.ToString(CultureInfo.InvariantCulture), ClrType.Void, [new NamedParameter("call", call)]);
        read.IsAssemblyOnly = true;
        for (int i = 0; i < route.Readers.Count; i++)
        {
            if (route.Readers[i] is not { } reader)
            {
                continue;
            }

            read.LoadArgument(0);
            read.LoadInt32(i);
            read.LoadArgument(0);
            read.LoadInt32(i);
            read.Call(Found(catalog.FindMethod(call, "Text", [index])));
            read.LoadInt(Most);
            read.LoadBool(false);
            read.Call(context.Methods[reader]);
            read.Call(Found(catalog.FindMethod(call, "Check", [index, ClrType.AnyObject])));
        }

        read.Return();
        return read;
    }

    private static MethodWriter WriteWrite(CodeGenContext context, ClassWriter type, CoreRoute route, CoreFunction handler, int number, ClrType call)
    {
        MethodWriter write = type.DefineMethod("$write$" + number.ToString(CultureInfo.InvariantCulture), ClrType.Void,
            [new NamedParameter("answer", ClrType.AnyObject), new NamedParameter("call", call)]);
        write.IsAssemblyOnly = true;
        CoreRouteAnswer answer = route.Answer ?? new CoreRouteAnswer(RouteAnswerKind.Nothing, CoreType.Nothing);
        ClrType result = CodeGenerator.ClrTypeOf(handler.ReturnType);
        LocalSlot? value = null;
        if (!result.IsVoid)
        {
            value = write.DeclareLocal(result, null);
            write.LoadArgument(0);
            write.UnboxAny(result);
            write.StoreLocal(value);
        }

        new AnswerWriter(context, write, call).Write(answer, value);
        write.Return();
        return write;
    }

    private sealed class AnswerWriter(CodeGenContext context, MethodWriter method, ClrType call)
    {
        private const int CallArgument = 1;

        private ReferenceCatalog Catalog => context.Catalog!;

        public void Write(CoreRouteAnswer answer, LocalSlot? value)
        {
            switch (answer.Kind)
            {
                case RouteAnswerKind.Value:
                    method.LoadArgument(CallArgument);
                    Apply(answer.Writer!, value!);
                    method.Call(Reply("ReplyJson", ClrType.AnyObject));
                    break;
                case RouteAnswerKind.Text:
                    method.LoadArgument(CallArgument);
                    method.LoadLocal(value!);
                    method.Call(Reply("ReplyText", ClrType.AgniText));
                    break;
                case RouteAnswerKind.Created:
                    method.LoadArgument(CallArgument);
                    Apply(answer.Writer!, value!);
                    Apply(answer.At!, value!);
                    method.Call(Reply("ReplyCreated", ClrType.AnyObject, ClrType.AgniText));
                    break;
                case RouteAnswerKind.Result:
                    WriteResult(answer, value!);
                    break;
                case RouteAnswerKind.Redirect or RouteAnswerKind.RedirectOut or RouteAnswerKind.Download:
                    WriteFileAnswer(answer, value!);
                    break;
                default:
                    method.LoadArgument(CallArgument);
                    method.Call(Reply("ReplyNothing"));
                    break;
            }
        }

        private void WriteResult(CoreRouteAnswer answer, LocalSlot value)
        {
            LocalSlot status = method.DeclareLocal(ClrType.AgniInt, null);
            CodeLabel failed = method.DefineLabel();
            CodeLabel done = method.DefineLabel();
            Apply(answer.Status!, value);
            method.StoreLocal(status);
            method.LoadLocal(status);
            method.LoadInt(0);
            method.Branch(ILOpCode.Bne_un, failed);
            CoreRouteAnswer ok = answer.Ok!;
            LocalSlot? inner = null;
            if (answer.Unwrap is { } unwrap)
            {
                inner = method.DeclareLocal(CodeGenerator.ClrTypeOf(ok.Type), null);
                Apply(unwrap, value);
                method.StoreLocal(inner);
            }

            Write(ok, inner);
            method.Branch(ILOpCode.Br, done);
            method.MarkLabel(failed);
            method.LoadArgument(CallArgument);
            method.LoadLocal(status);
            Apply(answer.Title!, value);
            Apply(answer.Case!, value);
            Apply(answer.Detail!, value);
            method.Call(Reply("ReplyFailure", ClrType.AgniInt, ClrType.AgniText, ClrType.AgniText, ClrType.AgniText));
            method.MarkLabel(done);
        }

        private void WriteFileAnswer(CoreRouteAnswer answer, LocalSlot value)
        {
            method.LoadArgument(CallArgument);
            Apply(answer.At!, value);
            if (answer.Kind == RouteAnswerKind.Download)
            {
                Apply(answer.Detail!, value);
                method.Call(Reply("ReplyDownload", ClrType.AgniText, ClrType.AgniText));
                return;
            }

            method.Call(Reply(answer.Kind == RouteAnswerKind.Redirect ? "ReplyRedirect" : "ReplyRedirectOut", ClrType.AgniText));
        }

        private void Apply(string helper, LocalSlot value)
        {
            method.LoadLocal(value);
            method.Call(context.Methods[helper]);
        }

        private MethodTarget Reply(string name, params ClrType[] parameters) => Found(Catalog.FindMethod(call, name, parameters));
    }
}
