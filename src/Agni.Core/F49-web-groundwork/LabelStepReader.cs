using Agni.Semantics;

namespace Agni.Core;

internal sealed class LabelStepReader(FunctionReach reach)
{
    private readonly LabelStep _step = new();
    private readonly Stack<CoreExpression> _expressions = new();

    public static LabelStep Read(CoreFunction function, FunctionReach reach)
    {
        var reader = new LabelStepReader(reach);
        if (function.Library is { } library)
        {
            reader.Package(library, throughInterface: false);
            return reader._step.Complete();
        }

        reader.Statements(function.EntryChecks);
        reader.Statements(function.SequenceEntryChecks);
        reader.Statements(function.CallbackChecks);
        reader.Statements(function.Body);
        return reader._step.Complete();
    }

    private void Statements(IEnumerable<CoreStatement> statements)
    {
        foreach (CoreStatement statement in statements)
        {
            Statement(statement);
        }
    }

    private void Statement(CoreStatement statement)
    {
        switch (statement)
        {
            case CoreSet set:
                Expression(set.Value);
                break;
            case CoreDo effect:
                Expression(effect.Value);
                break;
            case CoreJump jump:
                if (jump.Value is { } value)
                {
                    Expression(value);
                }

                break;
            case CoreCheck check:
                Expression(check.Condition);
                break;
            case CoreYield item:
                Expression(item.Value);
                break;
            case CoreIf choice:
                Expression(choice.Condition);
                Statements(choice.Then);
                Statements(choice.Else);
                break;
            case CoreSequenceLoop loop:
                _step.ReadsSequence = true;
                Expression(loop.Source);
                Statements(loop.Before);
                Statements(loop.Body);
                break;
            case CoreLoop loop:
                Expression(loop.Condition);
                Statements(loop.Before);
                Statements(loop.Body);
                Statements(loop.Next);
                if (loop.Parallel?.Task is { } task)
                {
                    Expression(task);
                }

                if (loop.Quantifier is { } quantifier)
                {
                    Statements(quantifier.BodyPrelude);
                    Expression(quantifier.Body);
                }

                break;
            case CoreProof:
                break;
            default:
                Unknown();
                break;
        }
    }

    private void Expression(CoreExpression expression)
    {
        _expressions.Push(expression);
        while (_expressions.TryPop(out CoreExpression? next))
        {
            foreach (CoreExpression part in Parts(next))
            {
                _expressions.Push(part);
            }
        }
    }

    private IEnumerable<CoreExpression> Parts(CoreExpression expression)
    {
        switch (expression)
        {
            case CoreConstant or CoreRead or CoreRef:
                return [];
            case CoreCall call:
                Call(call);
                return call.Arguments;
            case CoreInterfaceCall call:
                InterfaceCall(call);
                return [call.Target, .. call.Arguments];
            case CoreFunctionValue value:
                _step.Next.Add(value.Function);
                _step.Values.Add(value.Function);
                return value.Captures is { } captures ? [captures] : [];
            case CorePrimitive primitive:
                _step.CallsValue |= primitive.Operation == CoreOperation.CallValue;
                _step.Prints |= primitive.Operation == CoreOperation.Print;
                _step.ReadsSequence |= primitive.Operation == CoreOperation.SequenceToList;
                if (primitive.Operation == CoreOperation.WebCall)
                {
                    _step.Touches.Add((FunctionLabels.Network, "calls another site"));
                }

                if (CoreWebTests.HasEffect(primitive.Operation))
                {
                    _step.Touches.Add((FunctionLabels.Everything, "runs the web program for a test"));
                }

                if (FileRouteLabels.Of(primitive.Operation) is { } files)
                {
                    _step.Touches.Add(files);
                }

                return primitive.Arguments;
            case CoreForeignCall foreign:
                _step.Touches.Add((FunctionLabels.Everything, "calls the .NET method " + foreign.Target.FullMemberName));
                return foreign.Arguments;
            case CoreDatabaseCall database:
                _step.Touches.Add((Labels(database.Action), string.Empty));
                return database.Parts;
            case CoreDatabaseValue database:
                return database.Arguments;
            case CoreChoose choose:
                return [choose.Condition, choose.WhenTrue, choose.WhenFalse];
            case CoreConstruct construct:
                return construct.Fields;
            case CoreIsCase test:
                return [test.Value];
            case CoreGetField field:
                return [field.Value];
            case CoreAwait awaited:
                return [awaited.Call];
            default:
                Unknown();
                return [];
        }
    }

    private void Call(CoreCall call)
    {
        _step.Next.Add(call.Function);
        if (!reach.IsPackageFunction(call.Function))
        {
            return;
        }

        if (call.Arguments.Any(argument => reach.MayProvideInterface(argument.Type)))
        {
            _step.Next.UnionWith(reach.PackageInterfaceImplementations);
        }

        if (reach.UnlabelledPackageMember is { } unlabelled && call.Arguments.Any(argument => reach.MayHoldInterface(argument.Type)))
        {
            Package(unlabelled, throughInterface: true);
        }
    }

    private void InterfaceCall(CoreInterfaceCall call)
    {
        _step.Next.UnionWith(reach.Implementations(call.Interface, call.Member));
        if (reach.PackageMember(call.Interface, call.Member) is { } library)
        {
            Package(library, throughInterface: true);
            _step.Next.UnionWith(reach.PackageInterfaceImplementations);
        }
    }

    private void Package(CoreLibraryFunction library, bool throughInterface)
    {
        string cause = (throughInterface, library.Labels) switch
        {
            (true, null) => "calls " + library.Member + " of the package " + library.Package + ", and Agni cannot see all the code behind it",
            (true, _) => "calls " + library.Member + " of the package " + library.Package,
            (false, null) => "comes from the package " + library.Package + ", and that package does not say what it touches",
            _ => string.Empty,
        };
        _step.Prints |= library.Prints;
        _step.Touches.Add((library.Labels ?? FunctionLabels.Everything, cause));
    }

    private void Unknown() => _step.Touches.Add((FunctionLabels.Everything, "holds code that Agni cannot follow"));

    private static FunctionLabels Labels(CoreDatabaseAction action) =>
        action is CoreDatabaseAction.Open or CoreDatabaseAction.Read
            ? FunctionLabels.ReadsDatabase
            : FunctionLabels.ChangesDatabase;
}
