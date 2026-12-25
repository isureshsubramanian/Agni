using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly WebCallParts _webParts = new();

    private AgniType CheckWebAddress(SyntaxNode literal)
    {
        _webParts.Written.Add(literal);
        SyntaxNode[] values = [.. WebAddressReader.Values(literal)];
        bool good = true;
        foreach (SyntaxNode value in values)
        {
            good &= CheckWebAddressValue(value);
        }

        (WebAddressShape? shape, WebAddressProblem? problem) = WebAddressReader.Read(literal);
        if (problem is not null)
        {
            Report(
                problem.Value is null ? WebCallCodes.WebAddressWrong : WebCallCodes.WebAddressValuePlace,
                problem.Value?.Span ?? literal.Span,
                $"This address of another site is written wrong: {problem.Message}. Write it as web\"https://rates.example.com/latest?to={{currency}}\".");
            return AgniType.Error;
        }

        if (!good)
        {
            return AgniType.Error;
        }

        _webParts.AddressShapes[literal] = shape!;
        return WebValueTypes.WebAddress;
    }

    private bool CheckWebAddressValue(SyntaxNode value)
    {
        AgniType type = CheckValue(value);
        if (type.IsError)
        {
            return false;
        }

        if (WebValueTypes.HoldsSecret(type))
        {
            Report(
                WebCallCodes.WebAddressValueType,
                value.Span,
                "A Secret is never inserted into an address, where logs and other sites would see it. Give it to the call as 'bearer: key', or put it in the body of web_post or web_put.");
            return false;
        }

        if (!CanStandInAddress(type))
        {
            Report(
                WebCallCodes.WebAddressValueType,
                value.Span,
                $"This is {WithShownArticle(type)}, which cannot be inserted into an address. Insert an Int, Float, Bool, Byte, Text, a checked value, a type with a rule over one of them, or a choice whose cases have no fields.");
            return false;
        }

        return true;
    }

    private static bool CanStandInAddress(AgniType type) => type.Kind switch
    {
        TypeKind.IntType or TypeKind.FloatType or TypeKind.Bool or TypeKind.Byte or TypeKind.Text or TypeKind.CheckedText => true,
        TypeKind.Range => type.Base is { } plain && CanStandInAddress(plain),
        TypeKind.Choice => type.Data is { IsBuiltIn: false, IsKeeper: false } data && data.Arguments.Count == 0 && JsonTypes.IsPlainChoice(data),
        _ => false,
    };
}
