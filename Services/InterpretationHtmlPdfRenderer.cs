using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Clienta.Api.Services;

public sealed class InterpretationHtmlPdfRenderer
{
    private static readonly string[] FallbackFonts = ["Noto Sans Hebrew", "Noto Sans Arabic"];

    public void Render(IContainer container, InterpretationHtmlDocument document, string primaryFontFamily)
    {
        container.Column(column =>
        {
            column.Spacing(5);
            RenderBlocks(column, document.Blocks, primaryFontFamily);
        });
    }

    private static void RenderBlocks(
        ColumnDescriptor column,
        IReadOnlyList<InterpretationHtmlBlock> blocks,
        string primaryFontFamily,
        bool forceBold = false)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case InterpretationHtmlParagraph paragraph:
                    RenderParagraph(column, paragraph, primaryFontFamily, forceBold);
                    break;
                case InterpretationHtmlList list:
                    column.Item().Element(container =>
                        RenderList(container, list, primaryFontFamily, 0));
                    break;
                case InterpretationHtmlTable table:
                    column.Item().Element(container =>
                        RenderTable(container, table, primaryFontFamily));
                    break;
            }
        }
    }

    private static void RenderParagraph(
        ColumnDescriptor column,
        InterpretationHtmlParagraph paragraph,
        string primaryFontFamily,
        bool forceBold)
    {
        var fontSize = paragraph.HeadingLevel switch
        {
            1 => 16f,
            2 => 14f,
            3 => 12f,
            _ => 11f
        };
        var item = column.Item().MinHeight(fontSize * 1.4f);
        if (paragraph.HeadingLevel > 0)
            item = item.PaddingTop(3).PaddingBottom(2);

        item.Text(descriptor =>
        {
            AppendRuns(descriptor, paragraph.Runs, primaryFontFamily, forceBold || paragraph.HeadingLevel > 0);
            descriptor.DefaultTextStyle(style =>
            {
                var defaultStyle = style
                    .FontFamily(GetFontFamilies(primaryFontFamily))
                    .FontSize(fontSize)
                    .LineHeight(1.4f);
                if (forceBold || paragraph.HeadingLevel > 0)
                    defaultStyle = defaultStyle.Bold();
                return ApplyDirection(defaultStyle, paragraph.Direction);
            });
            ApplyAlignment(descriptor, paragraph.Alignment);
        });
    }

    private static void RenderList(
        IContainer container,
        InterpretationHtmlList list,
        string primaryFontFamily,
        int level)
    {
        container.Column(column =>
        {
            column.Spacing(3);

            for (var index = 0; index < list.Items.Count; index++)
            {
                var item = list.Items[index];
                var marker = list.IsOrdered ? $"{index + 1}." : "•";
                column.Item().Row(row =>
                {
                    row.Spacing(5);
                    var textWidth = Math.Max(0, level) * 14f;

                    if (item.Direction == InterpretationHtmlTextDirection.RightToLeft)
                    {
                        row.RelativeItem().PaddingRight(textWidth).Element(textContainer =>
                            RenderInlineText(
                                textContainer,
                                item.Runs,
                                primaryFontFamily,
                                item.Direction,
                                InterpretationHtmlTextAlignment.Right));
                        row.ConstantItem(20).AlignRight().Text(marker)
                            .FontFamily(GetFontFamilies(primaryFontFamily))
                            .FontSize(11)
                            .DirectionFromRightToLeft();
                    }
                    else
                    {
                        row.ConstantItem(20).AlignLeft().Text(marker)
                            .FontFamily(GetFontFamilies(primaryFontFamily))
                            .FontSize(11);
                        row.RelativeItem().PaddingLeft(textWidth).Element(textContainer =>
                            RenderInlineText(
                                textContainer,
                                item.Runs,
                                primaryFontFamily,
                                item.Direction,
                                InterpretationHtmlTextAlignment.Left));
                    }
                });

                foreach (var nestedList in item.NestedLists)
                    column.Item().Element(nested =>
                        RenderList(nested, nestedList, primaryFontFamily, level + 1));
            }
        });
    }

    private static void RenderTable(
        IContainer container,
        InterpretationHtmlTable documentTable,
        string primaryFontFamily)
    {
        container.Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                for (var column = 0; column < documentTable.ColumnCount; column++)
                    columns.RelativeColumn();
            });

            foreach (var row in documentTable.Rows)
            {
                foreach (var cell in row.Cells)
                {
                    var physicalColumn = documentTable.Direction == InterpretationHtmlTextDirection.RightToLeft
                        ? documentTable.ColumnCount - cell.Column - cell.ColumnSpan + 1
                        : cell.Column + 1;

                    table.Cell()
                        .Row((uint)cell.Row + 1)
                        .Column((uint)physicalColumn)
                        .RowSpan((uint)cell.RowSpan)
                        .ColumnSpan((uint)cell.ColumnSpan)
                        .Element(cellContainer =>
                        {
                            var styledCell = cellContainer
                                .Border(0.5f)
                                .BorderColor(Colors.Grey.Lighten2)
                                .Padding(5)
                                .MinHeight(22);

                            if (cell.IsHeader)
                                styledCell = styledCell.Background(Colors.Grey.Lighten4);

                            if (cell.IsHeader)
                            {
                                styledCell.Column(content =>
                                {
                                    content.Spacing(2);
                                    RenderBlocks(content, cell.Blocks, primaryFontFamily, forceBold: true);
                                    if (cell.Blocks.Count == 0)
                                        content.Item().Text(" ");
                                });
                            }
                            else
                            {
                                styledCell.Column(content =>
                                {
                                    content.Spacing(2);
                                    RenderBlocks(content, cell.Blocks, primaryFontFamily);
                                    if (cell.Blocks.Count == 0)
                                        content.Item().Text(" ");
                                });
                            }
                        });
                }
            }
        });
    }

    private static void RenderInlineText(
        IContainer container,
        IReadOnlyList<InterpretationHtmlInlineRun> runs,
        string primaryFontFamily,
        InterpretationHtmlTextDirection direction,
        InterpretationHtmlTextAlignment alignment)
    {
        container.Text(descriptor =>
        {
            AppendRuns(descriptor, runs, primaryFontFamily);
            descriptor.DefaultTextStyle(style => ApplyDirection(
                style
                    .FontFamily(GetFontFamilies(primaryFontFamily))
                    .FontSize(11)
                    .LineHeight(1.4f),
                direction));
            ApplyAlignment(descriptor, alignment);
        });
    }

    private static void AppendRuns(
        TextDescriptor text,
        IReadOnlyList<InterpretationHtmlInlineRun> runs,
        string primaryFontFamily,
        bool forceBold = false)
    {
        if (runs.Count == 0)
        {
            text.Span(" ");
            return;
        }

        foreach (var run in runs)
        {
            var span = text.Span(run.Text)
                .FontFamily(GetFontFamilies(primaryFontFamily));
            if (forceBold || run.IsBold)
                span.Bold();
            if (run.IsItalic)
                span.Italic();
            if (run.IsUnderlined)
                span.Underline();
            if (run.Direction.HasValue)
                ApplyDirection(span, run.Direction.Value);
        }
    }

    private static string[] GetFontFamilies(string primaryFontFamily) =>
        [primaryFontFamily, .. FallbackFonts.Where(font => !font.Equals(primaryFontFamily, StringComparison.OrdinalIgnoreCase))];

    private static TextStyle ApplyDirection(
        TextStyle style,
        InterpretationHtmlTextDirection direction)
    {
        if (direction == InterpretationHtmlTextDirection.RightToLeft)
            return style.DirectionFromRightToLeft();

        return style.DirectionFromLeftToRight();
    }

    private static void ApplyDirection(
        TextSpanDescriptor span,
        InterpretationHtmlTextDirection direction)
    {
        if (direction == InterpretationHtmlTextDirection.RightToLeft)
            span.DirectionFromRightToLeft();
        else
            span.DirectionFromLeftToRight();
    }

    private static void ApplyAlignment(
        TextDescriptor text,
        InterpretationHtmlTextAlignment alignment)
    {
        switch (alignment)
        {
            case InterpretationHtmlTextAlignment.Center:
                text.AlignCenter();
                break;
            case InterpretationHtmlTextAlignment.Right:
                text.AlignRight();
                break;
            case InterpretationHtmlTextAlignment.Justify:
                text.Justify();
                break;
            default:
                text.AlignLeft();
                break;
        }
    }
}
