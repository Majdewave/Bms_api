using Clienta.Api.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Clienta.Api.IntegrationTests;

[TestClass]
public sealed class InterpretationHtmlPdfRendererTests
{
    [TestMethod]
    public void ParserPreservesInlineStylesDirectionAndAlignment()
    {
        var sanitized = InterpretationHtmlSanitizer.Sanitize(
            "<p dir=\"rtl\" style=\"text-align: right;\">ממצא <strong>חשוב <em>מאוד</em></strong> <u>מסומן</u><br>Next</p>");

        var document = new InterpretationHtmlDocumentParser().Parse(sanitized, defaultRightToLeft: false);
        var paragraph = (InterpretationHtmlParagraph)document.Blocks.Single();

        Assert.AreEqual(InterpretationHtmlTextDirection.RightToLeft, paragraph.Direction);
        Assert.AreEqual(InterpretationHtmlTextAlignment.Right, paragraph.Alignment);
        Assert.IsTrue(paragraph.Runs.Any(run => run.IsBold && run.Text.Contains("חשוב", StringComparison.Ordinal)));
        Assert.IsTrue(paragraph.Runs.Any(run => run.IsItalic && run.Text.Contains("מאוד", StringComparison.Ordinal)));
        Assert.IsTrue(paragraph.Runs.Any(run => run.IsUnderlined && run.Text.Contains("מסומן", StringComparison.Ordinal)));
        Assert.IsTrue(paragraph.Runs.Any(run => run.Text.Contains('\n')));
    }

    [TestMethod]
    public void ParserNormalizesListsAndTableSpansIntoNonOverlappingGrid()
    {
        var sanitized = InterpretationHtmlSanitizer.Sanitize(
            """
            <ol dir="rtl"><li>Outer<ul><li>Nested</li></ul></li></ol>
            <table dir="rtl">
              <tbody>
                <tr><th rowspan="2">כותרת</th><th colspan="2">מדדים</th></tr>
                <tr><td dir="ltr">HR 72</td><td>O2 98%</td></tr>
                <tr><td>שורה קצרה</td></tr>
              </tbody>
            </table>
            """);

        var document = new InterpretationHtmlDocumentParser().Parse(sanitized, defaultRightToLeft: true);
        var list = document.Blocks.OfType<InterpretationHtmlList>().Single();
        var table = document.Blocks.OfType<InterpretationHtmlTable>().Single();

        Assert.IsTrue(list.IsOrdered);
        Assert.AreEqual(1, list.Items[0].NestedLists.Count);
        Assert.AreEqual(3, table.ColumnCount);
        Assert.AreEqual(3, table.Rows.Count);
        Assert.AreEqual(2, table.Rows[0].Cells.Single(cell => cell.IsHeader && cell.RowSpan == 2).RowSpan);
        Assert.AreEqual(2, table.Rows[0].Cells.Single(cell => cell.ColumnSpan == 2).ColumnSpan);

        var occupied = new HashSet<(int Row, int Column)>();
        foreach (var cell in table.Rows.SelectMany(row => row.Cells))
        {
            for (var row = cell.Row; row < cell.Row + cell.RowSpan; row++)
            {
                for (var column = cell.Column; column < cell.Column + cell.ColumnSpan; column++)
                    Assert.IsTrue(occupied.Add((row, column)), $"Overlapping table cell at row {row}, column {column}.");
            }
        }

        Assert.AreEqual(table.Rows.Count * table.ColumnCount, occupied.Count);
    }

    [TestMethod]
    public void ParserBoundsTableSpansAndDropsUntrustedResources()
    {
        var sanitized = InterpretationHtmlSanitizer.Sanitize(
            "<table><tr><td colspan=\"1000\"><img src=\"https://invalid.example/image.png\">Safe content</td></tr></table>");

        Assert.IsFalse(sanitized.Contains("<img", StringComparison.OrdinalIgnoreCase));
        var document = new InterpretationHtmlDocumentParser().Parse(sanitized, defaultRightToLeft: false);
        var table = document.Blocks.OfType<InterpretationHtmlTable>().Single();

        Assert.AreEqual(64, table.ColumnCount);
        Assert.IsTrue(table.Rows.SelectMany(row => row.Cells)
            .SelectMany(cell => cell.Blocks.OfType<InterpretationHtmlParagraph>())
            .SelectMany(paragraph => paragraph.Runs)
            .Any(run => run.Text.Contains("Safe content", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void RendererGeneratesPdfForHtmlTablesAndMultiplePages()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var paragraphs = string.Concat(Enumerable.Range(0, 100)
            .Select(index => $"<p dir=\"rtl\">פסקה {index}: English finding with <strong>emphasis</strong>.</p>"));
        var html = InterpretationHtmlSanitizer.Sanitize(
            $"""
             <h2 dir="rtl">ממצאים / Findings</h2>
             <ul><li>First point</li><li>Second point<ul><li>Nested point</li></ul></li></ul>
             <table dir="rtl"><tbody>
               <tr><th rowspan="2">מדד</th><th colspan="2">ערך</th></tr>
               <tr><td dir="ltr">HR 72</td><td>O2 98%</td></tr>
             </tbody></table>
             {paragraphs}
             """);
        var parsed = new InterpretationHtmlDocumentParser().Parse(html, defaultRightToLeft: true);
        var renderer = new InterpretationHtmlPdfRenderer();

        var pdf = Document.Create(document =>
        {
            document.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(24);
                page.DefaultTextStyle(style => style.FontFamily("Noto Sans Hebrew").FontSize(11));
                page.Content().Element(container => renderer.Render(container, parsed, "Noto Sans Hebrew"));
            });
        }).GeneratePdf();

        Assert.IsTrue(pdf.Length > 2_000);
        Assert.IsTrue(pdf.AsSpan().StartsWith("%PDF-"u8));
    }
}
