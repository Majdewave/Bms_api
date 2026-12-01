using AngleSharp.Html.Parser;
using Ganss.Xss;
using System.Text.RegularExpressions;

namespace Clienta.Api.Services;

public static partial class InterpretationHtmlSanitizer
{
    private static readonly HashSet<string> AllowedTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "br", "strong", "b", "em", "i", "u",
        "h1", "h2", "h3", "ul", "ol", "li",
        "table", "thead", "tbody", "tr", "th", "td",
    };

    public static string Sanitize(string html)
    {
        var parser = new HtmlParser();
        var parsedDocument = parser.ParseDocument(html);
        foreach (var element in parsedDocument.QuerySelectorAll(
                     "script, style, iframe, object, embed, svg, form, input, button, img, link, meta").ToArray())
        {
            element.Remove();
        }
        foreach (var link in parsedDocument.QuerySelectorAll("a").ToArray())
        {
            if (link.Parent == null)
                continue;

            foreach (var child in link.ChildNodes.ToArray())
                link.Parent.InsertBefore(child, link);
            link.Remove();
        }
        RemoveComments(parsedDocument.Body);

        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedTags.Clear();
        sanitizer.AllowedTags.UnionWith(AllowedTags);
        sanitizer.AllowedAttributes.Clear();
        sanitizer.AllowedAttributes.UnionWith(["dir", "colspan", "rowspan", "style"]);
        sanitizer.AllowedCssProperties.Clear();
        sanitizer.AllowedCssProperties.Add("text-align");
        sanitizer.AllowedSchemes.Clear();

        var sanitizedDocument = parser.ParseDocument(sanitizer.Sanitize(parsedDocument.Body?.InnerHtml ?? string.Empty));
        foreach (var element in sanitizedDocument.QuerySelectorAll("*"))
        {
            NormalizeDirection(element);
            if (element.LocalName is "td" or "th")
            {
                NormalizeSpan(element, "colspan", allowZero: false);
                NormalizeSpan(element, "rowspan", allowZero: true);
            }
            else
            {
                element.RemoveAttribute("colspan");
                element.RemoveAttribute("rowspan");
            }
            NormalizeTextAlignment(element);
        }

        return sanitizedDocument.Body?.InnerHtml ?? string.Empty;
    }

    public static bool HasMeaningfulText(string html)
    {
        var parser = new HtmlParser();
        var parsedDocument = parser.ParseDocument(html);
        return !string.IsNullOrWhiteSpace(parsedDocument.Body?.TextContent);
    }

    private static void RemoveComments(AngleSharp.Dom.INode? root)
    {
        if (root == null)
            return;

        var pending = new Stack<AngleSharp.Dom.INode>();
        pending.Push(root);
        while (pending.TryPop(out var parent))
        {
            foreach (var child in parent.ChildNodes.ToArray())
            {
                if (child.NodeType == AngleSharp.Dom.NodeType.Comment)
                {
                    parent.RemoveChild(child);
                    continue;
                }

                pending.Push(child);
            }
        }
    }

    private static void NormalizeDirection(AngleSharp.Dom.IElement element)
    {
        var direction = element.GetAttribute("dir");
        var normalized = direction?.Trim().ToLowerInvariant();
        if (normalized is "ltr" or "rtl" or "auto")
            element.SetAttribute("dir", normalized);
        else if (direction != null)
            element.RemoveAttribute("dir");
    }

    private static void NormalizeSpan(AngleSharp.Dom.IElement element, string attribute, bool allowZero)
    {
        var value = element.GetAttribute(attribute);
        if (value == null)
            return;

        if (!int.TryParse(value, out var span) ||
            span < (allowZero ? 0 : 1) ||
            span > 1000)
        {
            element.RemoveAttribute(attribute);
            return;
        }

        element.SetAttribute(attribute, span.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static void NormalizeTextAlignment(AngleSharp.Dom.IElement element)
    {
        var style = element.GetAttribute("style");
        if (style == null)
            return;

        var match = TextAlignmentRegex().Match(style);
        if (!match.Success)
        {
            element.RemoveAttribute("style");
            return;
        }

        element.SetAttribute("style", $"text-align: {match.Groups[1].Value.ToLowerInvariant()};");
    }

    [GeneratedRegex(@"^\s*text-align\s*:\s*(left|center|right|justify)\s*;?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TextAlignmentRegex();
}
