using System.Text.Json;
using Clienta.Api.DTOs;
using Clienta.Api.Migrations;
using Clienta.Api.Models;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Clienta.Api.IntegrationTests;

[TestClass]
public class InterpretationContentFormatContractTests
{
    [TestMethod]
    public void LegacySaveRequestsWithoutContentFormatDefaultToPlainText()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var templateRequest = JsonSerializer.Deserialize<SaveInterpretationReportTemplateRequest>(
            """{"name":"Legacy","modality":null,"content":"Plain report"}""",
            options);
        var reportRequest = JsonSerializer.Deserialize<SaveInterpreterReportRequest>(
            """{"content":"Plain report"}""",
            options);

        Assert.IsNotNull(templateRequest);
        Assert.IsNotNull(reportRequest);
        Assert.AreEqual(InterpretationContentFormat.PlainText, templateRequest.ContentFormat);
        Assert.AreEqual(InterpretationContentFormat.PlainText, reportRequest.ContentFormat);
    }

    [TestMethod]
    public void ContentFormatSerializesAsItsSupportedStringValue()
    {
        var json = JsonSerializer.Serialize(
            new { ContentFormat = InterpretationContentFormat.Html },
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        StringAssert.Contains(json, "\"contentFormat\":\"Html\"");
    }

    [TestMethod]
    public void MigrationAddsOnlyNonNullablePlainTextFormatColumns()
    {
        var migrationBuilder = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
        new MigrationInvoker().Apply(migrationBuilder);

        var columns = migrationBuilder.Operations.OfType<AddColumnOperation>().ToArray();
        Assert.AreEqual(2, columns.Length);
        CollectionAssert.AreEquivalent(
            new[] { "InterpretationReportTemplates", "InterpretationReports" },
            columns.Select(column => column.Table).ToArray());

        foreach (var column in columns)
        {
            Assert.AreEqual("ContentFormat", column.Name);
            Assert.IsFalse(column.IsNullable);
            Assert.AreEqual("PlainText", column.DefaultValue);
            Assert.AreEqual(16, column.MaxLength);
        }
    }

    private sealed class MigrationInvoker : AddInterpretationContentFormats
    {
        public void Apply(MigrationBuilder migrationBuilder) => base.Up(migrationBuilder);
    }
}
