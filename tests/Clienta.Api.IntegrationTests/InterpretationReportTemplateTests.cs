using Clienta.Api.Controllers;
using Clienta.Api.DTOs;
using Clienta.Api.Entities;
using Clienta.Api.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Clienta.Api.IntegrationTests;

[TestClass]
public class InterpretationReportTemplateTests
{
    [TestMethod]
    public async Task Templates_AreInterpreterAndTenantScoped_FilterByModality_AndCanBeUpdatedOrDeactivated()
    {
        await using var fixture = await MarkerFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var ownerController = fixture.CreateController(context, fixture.Interpreter.Id);

        var createdGeneral = await ownerController.CreateReportTemplate(
            new SaveInterpretationReportTemplateRequest("General", null, "General body"), CancellationToken.None);
        var createdMatching = await ownerController.CreateReportTemplate(
            new SaveInterpretationReportTemplateRequest("XR template", "xr", "XR body"), CancellationToken.None);
        var createdDx = await ownerController.CreateReportTemplate(
            new SaveInterpretationReportTemplateRequest("DX template", "DX", "DX body"), CancellationToken.None);
        var createdDr = await ownerController.CreateReportTemplate(
            new SaveInterpretationReportTemplateRequest("DR template", "DR", "DR body"), CancellationToken.None);
        var createdCr = await ownerController.CreateReportTemplate(
            new SaveInterpretationReportTemplateRequest("CR template", "CR", "CR body"), CancellationToken.None);
        var createdUs = await ownerController.CreateReportTemplate(
            new SaveInterpretationReportTemplateRequest("US template", "US", "US body"), CancellationToken.None);
        var createdOther = await ownerController.CreateReportTemplate(
            new SaveInterpretationReportTemplateRequest("CT template", "CT", "CT body"), CancellationToken.None);

        Assert.IsInstanceOfType<CreatedAtActionResult>(createdGeneral);
        Assert.IsInstanceOfType<CreatedAtActionResult>(createdMatching);
        Assert.IsInstanceOfType<CreatedAtActionResult>(createdDx);
        Assert.IsInstanceOfType<CreatedAtActionResult>(createdDr);
        Assert.IsInstanceOfType<CreatedAtActionResult>(createdCr);
        Assert.IsInstanceOfType<CreatedAtActionResult>(createdUs);
        Assert.IsInstanceOfType<CreatedAtActionResult>(createdOther);
        var matchingDto = (InterpretationReportTemplateDto)((CreatedAtActionResult)createdMatching).Value!;
        Assert.AreEqual(InterpretationContentFormat.PlainText, matchingDto.ContentFormat);
        var templateId = matchingDto.Id;
        var stored = await context.InterpretationReportTemplates.SingleAsync(item => item.Id == templateId);
        Assert.AreEqual(InterpretationContentFormat.PlainText, stored.ContentFormat);
        Assert.AreEqual(fixture.Tenant.Id, stored.TenantId);
        Assert.AreEqual(fixture.Interpreter.Id, stored.InterpreterUserId);

        var filtered = await ownerController.ListReportTemplates("XR", CancellationToken.None);
        var filteredTemplates = ((IEnumerable<InterpretationReportTemplateDto>)((OkObjectResult)filtered).Value!).ToArray();
        CollectionAssert.AreEquivalent(new[] { "General", "XR template" }, filteredTemplates.Select(item => item.Name).ToArray());
        Assert.IsInstanceOfType<OkObjectResult>(await ownerController.GetReportTemplate(templateId, CancellationToken.None));

        foreach (var xrayModality in new[] { "DX", "DR", "CR" })
        {
            var xrayResult = await ownerController.ListReportTemplates(xrayModality, CancellationToken.None);
            var xrayTemplates = ((IEnumerable<InterpretationReportTemplateDto>)((OkObjectResult)xrayResult).Value!).ToArray();
            CollectionAssert.AreEquivalent(
                new[] { "General", "DX template", "DR template", "CR template" },
                xrayTemplates.Select(item => item.Name).ToArray());
        }

        var ultrasoundResult = await ownerController.ListReportTemplates("US", CancellationToken.None);
        var ultrasoundTemplates = ((IEnumerable<InterpretationReportTemplateDto>)((OkObjectResult)ultrasoundResult).Value!).ToArray();
        CollectionAssert.AreEquivalent(
            new[] { "General", "US template" },
            ultrasoundTemplates.Select(item => item.Name).ToArray());

        Assert.AreEqual("DR", await context.InterpretationReportTemplates.Where(item => item.Name == "DR template").Select(item => item.Modality).SingleAsync());
        Assert.AreEqual("CR", await context.InterpretationReportTemplates.Where(item => item.Name == "CR template").Select(item => item.Modality).SingleAsync());

        var secondInterpreter = new User
        {
            Id = Guid.NewGuid(), TenantId = fixture.Tenant.Id, Email = "second-interpreter@test.local",
            PasswordHash = "hash", Role = "Interpreter",
        };
        context.Users.Add(secondInterpreter);
        await context.SaveChangesAsync();
        var otherInterpreterController = fixture.CreateController(context, secondInterpreter.Id);
        var otherInterpreterList = await otherInterpreterController.ListReportTemplates(null, CancellationToken.None);
        Assert.AreEqual(0, ((IEnumerable<InterpretationReportTemplateDto>)((OkObjectResult)otherInterpreterList).Value!).Count());
        Assert.IsInstanceOfType<NotFoundResult>(await otherInterpreterController.GetReportTemplate(templateId, CancellationToken.None));
        Assert.IsInstanceOfType<NotFoundResult>(await otherInterpreterController.UpdateReportTemplate(
            templateId, new SaveInterpretationReportTemplateRequest("Hijack", null, "Hijack"), CancellationToken.None));
        Assert.IsInstanceOfType<NotFoundResult>(await otherInterpreterController.DeactivateReportTemplate(templateId, CancellationToken.None));

        fixture.TenantContext.SetUserId(fixture.Interpreter.Id);
        fixture.TenantContext.SetTenant(Guid.NewGuid());
        var otherTenantList = await ownerController.ListReportTemplates(null, CancellationToken.None);
        Assert.AreEqual(0, ((IEnumerable<InterpretationReportTemplateDto>)((OkObjectResult)otherTenantList).Value!).Count());
        Assert.IsInstanceOfType<NotFoundResult>(await ownerController.GetReportTemplate(templateId, CancellationToken.None));
        fixture.TenantContext.SetTenant(fixture.Tenant.Id);

        var updated = await ownerController.UpdateReportTemplate(
            templateId,
            new SaveInterpretationReportTemplateRequest("Updated XR", "XR", "Updated body"),
            CancellationToken.None);
        Assert.IsInstanceOfType<OkObjectResult>(updated);
        Assert.AreEqual("Updated body", ((InterpretationReportTemplateDto)((OkObjectResult)updated).Value!).Content);

        Assert.IsInstanceOfType<NoContentResult>(await ownerController.DeactivateReportTemplate(templateId, CancellationToken.None));
        Assert.IsFalse(await context.InterpretationReportTemplates.Where(item => item.Id == templateId).Select(item => item.IsActive).SingleAsync());
        var afterDeactivate = await ownerController.ListReportTemplates("XR", CancellationToken.None);
        Assert.IsFalse(((IEnumerable<InterpretationReportTemplateDto>)((OkObjectResult)afterDeactivate).Value!).Any(item => item.Id == templateId));
    }

    [TestMethod]
    public async Task TemplateOperationsRequireInterpreterRole_AndTemplateEditsDoNotChangeSavedReportWorkflow()
    {
        await using var fixture = await MarkerFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var ownerController = fixture.CreateController(context, fixture.Interpreter.Id);
        var deniedController = fixture.CreateController(context, fixture.Interpreter.Id, "Owner");
        var request = new SaveInterpretationReportTemplateRequest("Template", null, "Template body");

        Assert.IsInstanceOfType<ForbidResult>(await deniedController.CreateReportTemplate(request, CancellationToken.None));
        Assert.AreEqual(0, await context.InterpretationReportTemplates.CountAsync());

        var created = (CreatedAtActionResult)await ownerController.CreateReportTemplate(request, CancellationToken.None);
        var template = (InterpretationReportTemplateDto)created.Value!;
        var reportResult = await ownerController.SaveReport(
            fixture.Request.Id,
            new SaveInterpreterReportRequest("Independent report text"),
            CancellationToken.None);
        Assert.IsInstanceOfType<OkObjectResult>(reportResult);
        Assert.AreEqual(
            InterpretationContentFormat.PlainText,
            ((InterpreterReportDto)((OkObjectResult)reportResult).Value!).ContentFormat);
        Assert.AreEqual(InterpretationRequestStatuses.InProgress, (await context.InterpretationRequests.SingleAsync()).Status);

        var updateResult = await ownerController.UpdateReportTemplate(
            template.Id,
            new SaveInterpretationReportTemplateRequest("Template", null, "Changed template body"),
            CancellationToken.None);
        Assert.IsInstanceOfType<OkObjectResult>(updateResult);
        Assert.AreEqual("Independent report text", (await context.InterpretationReports.SingleAsync()).Content);

        var secondSave = await ownerController.SaveReport(
            fixture.Request.Id,
            new SaveInterpreterReportRequest("Edited report text"),
            CancellationToken.None);
        Assert.IsInstanceOfType<OkObjectResult>(secondSave);
        Assert.AreEqual("Edited report text", (await context.InterpretationReports.SingleAsync()).Content);
        Assert.AreEqual(
            InterpretationContentFormat.PlainText,
            (await context.InterpretationReports.SingleAsync()).ContentFormat);
        Assert.AreEqual(InterpretationRequestStatuses.InProgress, (await context.InterpretationRequests.SingleAsync()).Status);
    }

    [TestMethod]
    public async Task HtmlContentFormat_RoundTripsThroughTemplateAndReportContractsAndStorage()
    {
        await using var fixture = await MarkerFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var controller = fixture.CreateController(context, fixture.Interpreter.Id);

        var templateResult = await controller.CreateReportTemplate(
            new SaveInterpretationReportTemplateRequest(
                "Rich template",
                "DX",
                "<p>Findings</p>",
                InterpretationContentFormat.Html),
            CancellationToken.None);

        var templateDto = (InterpretationReportTemplateDto)((CreatedAtActionResult)templateResult).Value!;
        Assert.AreEqual(InterpretationContentFormat.Html, templateDto.ContentFormat);
        Assert.AreEqual(
            InterpretationContentFormat.Html,
            (await context.InterpretationReportTemplates.SingleAsync()).ContentFormat);
        var fetchedTemplate = (InterpretationReportTemplateDto)((OkObjectResult)await controller.GetReportTemplate(
            templateDto.Id,
            CancellationToken.None)).Value!;
        Assert.AreEqual(InterpretationContentFormat.Html, fetchedTemplate.ContentFormat);

        const string reportHtml = """
            <p dir="rtl">Edited findings</p>
            <table><tbody><tr><td colspan="2" dir="ltr" style="text-align: center;">HR 72</td></tr></tbody></table>
            """;
        var reportResult = await controller.SaveReport(
            fixture.Request.Id,
            new SaveInterpreterReportRequest(
                reportHtml,
                InterpretationContentFormat.Html),
            CancellationToken.None);

        var reportDto = (InterpreterReportDto)((OkObjectResult)reportResult).Value!;
        Assert.AreEqual(InterpretationContentFormat.Html, reportDto.ContentFormat);
        StringAssert.Contains(reportDto.Content, "<table>");
        StringAssert.Contains(reportDto.Content, "dir=\"rtl\"");
        StringAssert.Contains(reportDto.Content, "colspan=\"2\"");
        StringAssert.Contains(reportDto.Content, "text-align: center;");
        Assert.AreEqual(
            InterpretationContentFormat.Html,
            (await context.InterpretationReports.SingleAsync()).ContentFormat);

        var caseDto = (InterpreterCaseDto)((OkObjectResult)await controller.GetCase(
            fixture.Request.Id,
            CancellationToken.None)).Value!;
        Assert.AreEqual(InterpretationContentFormat.Html, caseDto.Report!.ContentFormat);
        Assert.AreEqual(reportDto.Content, caseDto.Report.Content);
    }

    [TestMethod]
    public async Task HtmlReports_AreSanitizedBeforePersistence_WhilePlainTextIsPreserved()
    {
        await using var fixture = await MarkerFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var controller = fixture.CreateController(context, fixture.Interpreter.Id);
        const string unsafeHtml = """
            <p dir="rtl" style="text-align: right; color: red" onclick="alert(1)">Findings</p>
            <script>alert("script")</script><iframe src="https://invalid.example">frame</iframe>
            <object>object</object><embed src="https://invalid.example"><svg><text>vector</text></svg>
            <table><tr><td colspan="2" rowspan="1" dir="ltr" style="text-align: center; position: fixed">HR</td></tr></table>
            """;

        var htmlResult = await controller.SaveReport(
            fixture.Request.Id,
            new SaveInterpreterReportRequest(unsafeHtml, InterpretationContentFormat.Html),
            CancellationToken.None);

        Assert.IsInstanceOfType<OkObjectResult>(htmlResult);
        var storedHtml = await context.InterpretationReports.SingleAsync();
        Assert.AreEqual(InterpretationContentFormat.Html, storedHtml.ContentFormat);
        StringAssert.Contains(storedHtml.Content, "<table>");
        StringAssert.Contains(storedHtml.Content, "colspan=\"2\"");
        StringAssert.Contains(storedHtml.Content, "rowspan=\"1\"");
        StringAssert.Contains(storedHtml.Content, "dir=\"ltr\"");
        StringAssert.Contains(storedHtml.Content, "text-align: center;");
        Assert.IsFalse(storedHtml.Content.Contains("onclick", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(storedHtml.Content.Contains("<script", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(storedHtml.Content.Contains("<iframe", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(storedHtml.Content.Contains("<object", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(storedHtml.Content.Contains("<embed", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(storedHtml.Content.Contains("<svg", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(storedHtml.Content.Contains("position:", StringComparison.OrdinalIgnoreCase));
        Assert.IsInstanceOfType(
            await controller.GetReportPdf(fixture.Request.Id, false, CancellationToken.None),
            typeof(NotFoundResult));

        var plainText = "<script>literal text</script>";
        var plainResult = await controller.SaveReport(
            fixture.Request.Id,
            new SaveInterpreterReportRequest(plainText),
            CancellationToken.None);
        Assert.IsInstanceOfType<OkObjectResult>(plainResult);
        var storedPlain = await context.InterpretationReports.SingleAsync();
        Assert.AreEqual(plainText, storedPlain.Content);
        Assert.AreEqual(InterpretationContentFormat.PlainText, storedPlain.ContentFormat);
    }

    [TestMethod]
    public async Task HtmlTemplates_AreSanitizedBeforePersistence_WhilePlainTextRemainsUnchanged()
    {
        await using var fixture = await MarkerFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var controller = fixture.CreateController(context, fixture.Interpreter.Id);
        const string unsafeHtml = """
            <p dir="rtl" style="text-align: right; color: red" onclick="alert(1)">שלום <strong>Findings</strong></p>
            <script>alert("script")</script>
            <iframe src="https://invalid.example">frame</iframe>
            <object>object</object><embed src="https://invalid.example">
            <svg><text>vector</text></svg><form><input value="unsafe"><button>Submit</button></form>
            <img src="https://invalid.example/image.png">
            <table><tr><th colspan="2" rowspan="1">Measurement</th><td colspan="1001" rowspan="invalid" style="width: 50px">HR</td></tr></table>
            <a href="javascript:alert(2)">link text</a>
            """;

        var htmlResult = await controller.CreateReportTemplate(
            new SaveInterpretationReportTemplateRequest(
                "Sanitized",
                "DX",
                unsafeHtml,
                InterpretationContentFormat.Html),
            CancellationToken.None);
        Assert.IsInstanceOfType<CreatedAtActionResult>(htmlResult);
        var htmlDto = (InterpretationReportTemplateDto)((CreatedAtActionResult)htmlResult).Value!;
        StringAssert.Contains(htmlDto.Content, "<table>");
        var htmlTemplate = await context.InterpretationReportTemplates.SingleAsync();
        var sanitized = htmlTemplate.Content;

        StringAssert.Contains(sanitized, "<p dir=\"rtl\" style=\"text-align: right;\">");
        StringAssert.Contains(sanitized, "<strong>Findings</strong>");
        StringAssert.Contains(sanitized, "colspan=\"2\"");
        StringAssert.Contains(sanitized, "rowspan=\"1\"");
        StringAssert.Contains(sanitized, "Measurement");
        StringAssert.Contains(sanitized, "link text");
        Assert.IsFalse(sanitized.Contains("onclick", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(sanitized.Contains("javascript:", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(sanitized.Contains("script", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(sanitized.Contains("iframe", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(sanitized.Contains("object", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(sanitized.Contains("embed", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(sanitized.Contains("<svg", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(sanitized.Contains("<form", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(sanitized.Contains("<input", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(sanitized.Contains("<button", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(sanitized.Contains("<img", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(sanitized.Contains("color:", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(sanitized.Contains("width:", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(sanitized.Contains("colspan=\"1001\"", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(sanitized.Contains("rowspan=\"invalid\"", StringComparison.OrdinalIgnoreCase));
        var listedHtml = ((IEnumerable<InterpretationReportTemplateDto>)((OkObjectResult)
            await controller.ListReportTemplates("DX", CancellationToken.None)).Value!).Single();
        Assert.AreEqual(sanitized, listedHtml.Content);

        var plainText = "<script>alert(3)</script>";
        var plainTextResult = await controller.CreateReportTemplate(
            new SaveInterpretationReportTemplateRequest("Plain", null, plainText),
            CancellationToken.None);
        Assert.IsInstanceOfType<CreatedAtActionResult>(plainTextResult);
        Assert.AreEqual(plainText, await context.InterpretationReportTemplates
            .Where(item => item.Name == "Plain")
            .Select(item => item.Content)
            .SingleAsync());

        var onlyUnsafeHtmlResult = await controller.CreateReportTemplate(
            new SaveInterpretationReportTemplateRequest(
                "Only unsafe",
                null,
                "<script>alert(4)</script>",
                InterpretationContentFormat.Html),
            CancellationToken.None);
        Assert.IsInstanceOfType<BadRequestObjectResult>(onlyUnsafeHtmlResult);
        Assert.AreEqual(2, await context.InterpretationReportTemplates.CountAsync());
    }
}
