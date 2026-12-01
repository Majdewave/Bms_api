using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Clienta.Api.Services;

public enum InterpretationHtmlTextDirection
{
    LeftToRight,
    RightToLeft
}

public enum InterpretationHtmlTextAlignment
{
    Left,
    Center,
    Right,
    Justify
}

public sealed record InterpretationHtmlDocument(IReadOnlyList<InterpretationHtmlBlock> Blocks);

public abstract record InterpretationHtmlBlock;

public sealed record InterpretationHtmlParagraph(
    IReadOnlyList<InterpretationHtmlInlineRun> Runs,
    InterpretationHtmlTextDirection Direction,
    InterpretationHtmlTextAlignment Alignment,
    int HeadingLevel = 0) : InterpretationHtmlBlock;

public sealed record InterpretationHtmlList(
    bool IsOrdered,
    InterpretationHtmlTextDirection Direction,
    IReadOnlyList<InterpretationHtmlListItem> Items) : InterpretationHtmlBlock;

public sealed record InterpretationHtmlListItem(
    IReadOnlyList<InterpretationHtmlInlineRun> Runs,
    InterpretationHtmlTextDirection Direction,
    IReadOnlyList<InterpretationHtmlList> NestedLists);

public sealed record InterpretationHtmlTable(
    int ColumnCount,
    InterpretationHtmlTextDirection Direction,
    IReadOnlyList<InterpretationHtmlTableRow> Rows) : InterpretationHtmlBlock;

public sealed record InterpretationHtmlTableRow(IReadOnlyList<InterpretationHtmlTableCell> Cells);

public sealed record InterpretationHtmlTableCell(
    int Row,
    int Column,
    int RowSpan,
    int ColumnSpan,
    bool IsHeader,
    InterpretationHtmlTextDirection Direction,
    IReadOnlyList<InterpretationHtmlBlock> Blocks);

public sealed record InterpretationHtmlInlineRun(
    string Text,
    bool IsBold,
    bool IsItalic,
    bool IsUnderlined,
    InterpretationHtmlTextDirection? Direction = null);

public sealed class InterpretationHtmlDocumentParser
{
    private const int MaximumColumns = 64;
    private static readonly HashSet<string> ExcludedElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "iframe", "object", "embed", "svg", "form", "input",
        "button", "img", "link", "meta", "video", "audio", "source"
    };

    public InterpretationHtmlDocument Parse(string? html, bool defaultRightToLeft)
    {
        var parsedDocument = new HtmlParser().ParseDocument(html ?? string.Empty);
        var defaultDirection = defaultRightToLeft
            ? InterpretationHtmlTextDirection.RightToLeft
            : InterpretationHtmlTextDirection.LeftToRight;

        return new InterpretationHtmlDocument(
            ParseBlocks(
                parsedDocument.Body,
                defaultDirection,
                GetDefaultAlignment(defaultDirection)));
    }

    private static List<InterpretationHtmlBlock> ParseBlocks(
        INode? parent,
        InterpretationHtmlTextDirection inheritedDirection,
        InterpretationHtmlTextAlignment inheritedAlignment)
    {
        var blocks = new List<InterpretationHtmlBlock>();
        if (parent == null)
            return blocks;

        var pendingInlineNodes = new List<INode>();

        void FlushInlineNodes()
        {
            if (pendingInlineNodes.Count == 0)
                return;

            var runs = ParseInlineRuns(pendingInlineNodes, inheritedDirection);
            if (runs.Count > 0)
            {
                blocks.Add(new InterpretationHtmlParagraph(
                    runs,
                    inheritedDirection,
                    inheritedAlignment));
            }

            pendingInlineNodes.Clear();
        }

        foreach (var node in parent.ChildNodes)
        {
            if (node is IText textNode)
            {
                if (!string.IsNullOrWhiteSpace(textNode.Data) || pendingInlineNodes.Count > 0)
                    pendingInlineNodes.Add(node);
                continue;
            }

            if (node is not IElement element)
                continue;

            var tag = element.LocalName.ToLowerInvariant();
            if (ExcludedElements.Contains(tag))
            {
                FlushInlineNodes();
                continue;
            }

            if (tag is "p" or "h1" or "h2" or "h3")
            {
                FlushInlineNodes();
                blocks.Add(ParseParagraph(element, inheritedDirection, inheritedAlignment));
            }
            else if (tag is "ul" or "ol")
            {
                FlushInlineNodes();
                blocks.Add(ParseList(element, inheritedDirection));
            }
            else if (tag == "table")
            {
                FlushInlineNodes();
                var (table, overflowBlocks) = ParseTable(element, inheritedDirection);
                blocks.Add(table);
                blocks.AddRange(overflowBlocks);
            }
            else if (IsInlineElement(tag))
            {
                pendingInlineNodes.Add(element);
            }
            else
            {
                FlushInlineNodes();
                var childDirection = GetDirection(element, inheritedDirection);
                var childAlignment = GetAlignment(element, inheritedAlignment);
                if (childAlignment == inheritedAlignment &&
                    inheritedAlignment == GetDefaultAlignment(inheritedDirection))
                {
                    childAlignment = GetDefaultAlignment(childDirection);
                }

                blocks.AddRange(ParseBlocks(
                    element,
                    childDirection,
                    childAlignment));
            }
        }

        FlushInlineNodes();
        return blocks;
    }

    private static InterpretationHtmlParagraph ParseParagraph(
        IElement element,
        InterpretationHtmlTextDirection inheritedDirection,
        InterpretationHtmlTextAlignment inheritedAlignment)
    {
        var headingLevel = element.LocalName.ToLowerInvariant() switch
        {
            "h1" => 1,
            "h2" => 2,
            "h3" => 3,
            _ => 0
        };

        var direction = GetDirection(element, inheritedDirection);
        var defaultAlignment = inheritedAlignment == GetDefaultAlignment(inheritedDirection)
            ? GetDefaultAlignment(direction)
            : inheritedAlignment;

        return new InterpretationHtmlParagraph(
            ParseInlineRuns([element], inheritedDirection),
            direction,
            GetAlignment(element, defaultAlignment),
            headingLevel);
    }

    private static InterpretationHtmlList ParseList(
        IElement element,
        InterpretationHtmlTextDirection inheritedDirection)
    {
        var direction = GetDirection(element, inheritedDirection);
        var items = new List<InterpretationHtmlListItem>();

        foreach (var item in element.Children.Where(child => child.LocalName.Equals("li", StringComparison.OrdinalIgnoreCase)))
        {
            var itemDirection = GetDirection(item, direction);
            var inlineNodes = item.ChildNodes
                .Where(child => child is not IElement childElement ||
                                childElement.LocalName is not ("ul" or "ol"))
                .ToArray();
            var nestedLists = item.Children
                .Where(child => child.LocalName is "ul" or "ol")
                .Select(child => ParseList(child, itemDirection))
                .ToArray();

            items.Add(new InterpretationHtmlListItem(
                ParseInlineRuns(inlineNodes, itemDirection),
                itemDirection,
                nestedLists));
        }

        return new InterpretationHtmlList(
            element.LocalName.Equals("ol", StringComparison.OrdinalIgnoreCase),
            direction,
            items);
    }

    private static (InterpretationHtmlTable Table, IReadOnlyList<InterpretationHtmlBlock> OverflowBlocks) ParseTable(
        IElement tableElement,
        InterpretationHtmlTextDirection inheritedDirection)
    {
        var direction = GetDirection(tableElement, inheritedDirection);
        var sourceRows = tableElement.QuerySelectorAll("tr")
            .Where(row => FindClosestElement(row, "table") == tableElement)
            .ToArray();
        var rowCount = Math.Max(1, sourceRows.Length);
        var occupied = new bool[rowCount, MaximumColumns];
        var placedRows = Enumerable.Range(0, rowCount)
            .Select(_ => new List<InterpretationHtmlTableCell>())
            .ToArray();
        var overflowBlocks = new List<InterpretationHtmlBlock>();
        var columnCount = 1;

        for (var rowIndex = 0; rowIndex < sourceRows.Length; rowIndex++)
        {
            var cursor = 0;
            var sourceCells = sourceRows[rowIndex].QuerySelectorAll("th, td")
                .Where(cell => FindClosestElement(cell, "tr") == sourceRows[rowIndex] &&
                               FindClosestElement(cell, "table") == tableElement)
                .ToArray();

            foreach (var sourceCell in sourceCells)
            {
                var columnSpan = ParseSpan(sourceCell.GetAttribute("colspan"), 1, MaximumColumns);
                var rowSpan = ParseRowSpan(
                    sourceCell.GetAttribute("rowspan"),
                    rowIndex,
                    rowCount);
                var candidateColumn = cursor;

                while (candidateColumn + columnSpan <= MaximumColumns &&
                       OverlapsOccupied(
                           occupied,
                           rowIndex,
                           candidateColumn,
                           rowSpan,
                           columnSpan))
                {
                    candidateColumn++;
                }

                if (candidateColumn + columnSpan > MaximumColumns)
                {
                    var overflowCellDirection = GetDirection(sourceCell, direction);
                    overflowBlocks.AddRange(ParseBlocks(
                        sourceCell,
                        overflowCellDirection,
                        GetAlignment(sourceCell, GetDefaultAlignment(overflowCellDirection))));
                    continue;
                }

                for (var row = rowIndex; row < rowIndex + rowSpan; row++)
                {
                    for (var column = candidateColumn; column < candidateColumn + columnSpan; column++)
                        occupied[row, column] = true;
                }

                var cellDirection = GetDirection(sourceCell, direction);
                var blocks = ParseBlocks(
                    sourceCell,
                    cellDirection,
                    GetAlignment(sourceCell, GetDefaultAlignment(cellDirection)));

                placedRows[rowIndex].Add(new InterpretationHtmlTableCell(
                    rowIndex,
                    candidateColumn,
                    rowSpan,
                    columnSpan,
                    sourceCell.LocalName.Equals("th", StringComparison.OrdinalIgnoreCase),
                    GetDirection(sourceCell, direction),
                    blocks));

                cursor = candidateColumn + columnSpan;
                columnCount = Math.Max(columnCount, cursor);
            }
        }

        for (var row = 0; row < rowCount; row++)
        {
            for (var column = 0; column < columnCount; column++)
            {
                if (occupied[row, column])
                    continue;

                occupied[row, column] = true;
                placedRows[row].Add(new InterpretationHtmlTableCell(
                    row,
                    column,
                    1,
                    1,
                    false,
                    direction,
                    Array.Empty<InterpretationHtmlBlock>()));
            }

            placedRows[row].Sort((left, right) => left.Column.CompareTo(right.Column));
        }

        return (
            new InterpretationHtmlTable(
                columnCount,
                direction,
                placedRows.Select(row => new InterpretationHtmlTableRow(row)).ToArray()),
            overflowBlocks);
    }

    private static bool OverlapsOccupied(
        bool[,] occupied,
        int startRow,
        int startColumn,
        int rowSpan,
        int columnSpan)
    {
        for (var row = startRow; row < startRow + rowSpan; row++)
        {
            for (var column = startColumn; column < startColumn + columnSpan; column++)
            {
                if (occupied[row, column])
                    return true;
            }
        }

        return false;
    }

    private static int ParseSpan(string? value, int defaultValue, int maximum)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var span))
            return defaultValue;

        return Math.Clamp(span, 1, maximum);
    }

    private static int ParseRowSpan(string? value, int rowIndex, int rowCount)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var span))
            return 1;

        var remainingRows = rowCount - rowIndex;
        return span == 0 ? remainingRows : Math.Clamp(span, 1, remainingRows);
    }

    private static IElement? FindClosestElement(IElement element, string tagName)
    {
        for (var current = element; current != null; current = current.ParentElement)
        {
            if (current.LocalName.Equals(tagName, StringComparison.OrdinalIgnoreCase))
                return current;
        }

        return null;
    }

    private static List<InterpretationHtmlInlineRun> ParseInlineRuns(
        IEnumerable<INode> nodes,
        InterpretationHtmlTextDirection inheritedDirection)
    {
        var runs = new List<InterpretationHtmlInlineRun>();
        foreach (var node in nodes)
            AppendInlineNode(node, inheritedDirection, false, false, false, runs);

        if (runs.Count > 0)
        {
            runs[0] = runs[0] with { Text = runs[0].Text.TrimStart(' ', '\t') };
            var last = runs.Count - 1;
            runs[last] = runs[last] with { Text = runs[last].Text.TrimEnd(' ', '\t') };
            runs.RemoveAll(run => run.Text.Length == 0);
        }

        return runs;
    }

    private static void AppendInlineNode(
        INode node,
        InterpretationHtmlTextDirection inheritedDirection,
        bool isBold,
        bool isItalic,
        bool isUnderlined,
        List<InterpretationHtmlInlineRun> runs)
    {
        if (node is IText textNode)
        {
            var text = Regex.Replace(textNode.Data, @"\s+", " ");
            if (text.Length == 0 ||
                (string.IsNullOrWhiteSpace(text) && runs.Count == 0))
            {
                return;
            }

            AppendRun(runs, new InterpretationHtmlInlineRun(
                text,
                isBold,
                isItalic,
                isUnderlined));
            return;
        }

        if (node is not IElement element)
            return;

        var tag = element.LocalName.ToLowerInvariant();
        if (ExcludedElements.Contains(tag) || tag is "ul" or "ol" or "table")
            return;

        if (tag == "br")
        {
            AppendRun(runs, new InterpretationHtmlInlineRun(
                "\n",
                isBold,
                isItalic,
                isUnderlined));
            return;
        }

        var nextBold = isBold || tag is "strong" or "b";
        var nextItalic = isItalic || tag is "em" or "i";
        var nextUnderlined = isUnderlined || tag == "u";
        var directionAttribute = element.GetAttribute("dir")?.Trim().ToLowerInvariant();
        var direction = directionAttribute switch
        {
            "rtl" => InterpretationHtmlTextDirection.RightToLeft,
            "ltr" => InterpretationHtmlTextDirection.LeftToRight,
            _ => (InterpretationHtmlTextDirection?)null
        };

        foreach (var child in element.ChildNodes)
        {
            var previousCount = runs.Count;
            AppendInlineNode(
                child,
                direction ?? inheritedDirection,
                nextBold,
                nextItalic,
                nextUnderlined,
                runs);
            if (direction.HasValue && runs.Count > previousCount)
            {
                for (var index = previousCount; index < runs.Count; index++)
                    runs[index] = runs[index] with { Direction = direction };
            }
        }
    }

    private static void AppendRun(
        List<InterpretationHtmlInlineRun> runs,
        InterpretationHtmlInlineRun next)
    {
        if (next.Text.Length == 0)
            return;

        if (runs.Count > 0 &&
            runs[^1].IsBold == next.IsBold &&
            runs[^1].IsItalic == next.IsItalic &&
            runs[^1].IsUnderlined == next.IsUnderlined &&
            runs[^1].Direction == next.Direction)
        {
            runs[^1] = runs[^1] with { Text = runs[^1].Text + next.Text };
            return;
        }

        runs.Add(next);
    }

    private static InterpretationHtmlTextDirection GetDirection(
        IElement element,
        InterpretationHtmlTextDirection inheritedDirection)
    {
        return element.GetAttribute("dir")?.Trim().ToLowerInvariant() switch
        {
            "rtl" => InterpretationHtmlTextDirection.RightToLeft,
            "ltr" => InterpretationHtmlTextDirection.LeftToRight,
            _ => inheritedDirection
        };
    }

    private static InterpretationHtmlTextAlignment GetAlignment(
        IElement element,
        InterpretationHtmlTextAlignment inheritedAlignment)
    {
        var style = element.GetAttribute("style");
        if (string.IsNullOrWhiteSpace(style))
            return inheritedAlignment;

        foreach (var declaration in style.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = declaration.IndexOf(':');
            if (separator <= 0 ||
                !declaration[..separator].Trim().Equals("text-align", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return declaration[(separator + 1)..].Trim().ToLowerInvariant() switch
            {
                "center" => InterpretationHtmlTextAlignment.Center,
                "right" => InterpretationHtmlTextAlignment.Right,
                "justify" => InterpretationHtmlTextAlignment.Justify,
                "left" => InterpretationHtmlTextAlignment.Left,
                _ => inheritedAlignment
            };
        }

        return inheritedAlignment;
    }

    private static InterpretationHtmlTextAlignment GetDefaultAlignment(
        InterpretationHtmlTextDirection direction) =>
        direction == InterpretationHtmlTextDirection.RightToLeft
            ? InterpretationHtmlTextAlignment.Right
            : InterpretationHtmlTextAlignment.Left;

    private static bool IsInlineElement(string tag) =>
        tag is "strong" or "b" or "em" or "i" or "u" or "span" or "a" or "br";
}
