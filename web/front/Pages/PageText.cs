using System.Text;
using System.Text.Encodings.Web;

namespace AgniWeb.Front;

internal enum PageTextElement
{
    Paragraph,
    Span,
    Strong,
    Emphasis,
    Heading1,
    Heading2,
    Heading3,
}

internal sealed class PageText
{
    private readonly StringBuilder _html = new();

    public PageText Append(PageTextElement element, string text, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        var name = GetName(element);
        var encodedText = HtmlEncoder.Default.Encode(text);
        var encodedTitle = title is null ? null : HtmlEncoder.Default.Encode(title);

        _html.Append('<').Append(name);

        if (encodedTitle is not null)
        {
            _html.Append(" title=\"").Append(encodedTitle).Append('"');
        }

        _html.Append('>').Append(encodedText).Append("</").Append(name).Append('>');

        return this;
    }

    public override string ToString() => _html.ToString();

    private static string GetName(PageTextElement element) => element switch
    {
        PageTextElement.Paragraph => "p",
        PageTextElement.Span => "span",
        PageTextElement.Strong => "strong",
        PageTextElement.Emphasis => "em",
        PageTextElement.Heading1 => "h1",
        PageTextElement.Heading2 => "h2",
        PageTextElement.Heading3 => "h3",
        _ => throw new ArgumentOutOfRangeException(nameof(element), element, "Unsupported element."),
    };
}
