using Clienta.Api.Models;
using Clienta.Api.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Clienta.Api.IntegrationTests;

[TestClass]
public sealed class ClientaCustomerEmailTemplatesTests
{
    [DataTestMethod]
    [DataRow("en", "View Plans", "Unlimited users", "Custom branding", "24/7 support")]
    [DataRow("he", "צפה בחבילות", "משתמשים ללא הגבלה", "מיתוג מותאם אישית", "תמיכה 24/7")]
    [DataRow("ar", "عرض الباقات", "مستخدمون بلا حدود", "علامة تجارية مخصصة", "دعم على مدار الساعة")]
    public void TrialReminderRetainsApprovedBenefitsAndUsesPlansCta(
        string language,
        string cta,
        string benefit1,
        string benefit2,
        string benefit3)
    {
        var content = ClientaCustomerEmailTemplates.BuildTrialReminder(
            language,
            "Test tenant",
            3,
            "https://clienta.example.test/billing");

        StringAssert.Contains(content.HtmlBody, cta);
        StringAssert.Contains(content.HtmlBody, benefit1);
        StringAssert.Contains(content.HtmlBody, benefit2);
        StringAssert.Contains(content.HtmlBody, benefit3);
        StringAssert.Contains(content.HtmlBody, "/billing");
        Assert.IsFalse(content.HtmlBody.Contains("all features", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(content.HtmlBody.Contains("Upgrade to Pro", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void TrialExpiredIsNeutralAndDoesNotClaimSuspensionOrProRestoresTrialFeatures()
    {
        var content = ClientaCustomerEmailTemplates.BuildTrialExpired(
            "en",
            "Test tenant",
            "https://clienta.example.test/billing");

        StringAssert.Contains(content.Subject, "trial has ended");
        StringAssert.Contains(content.HtmlBody, "choose the plan that best fits your needs");
        StringAssert.Contains(content.HtmlBody, "Unlimited users");
        StringAssert.Contains(content.HtmlBody, "Custom branding");
        StringAssert.Contains(content.HtmlBody, "24/7 support");
        Assert.IsFalse(content.HtmlBody.Contains("suspended", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(content.HtmlBody.Contains("Pro", StringComparison.OrdinalIgnoreCase));
    }

    [DataTestMethod]
    [DataRow(PlanType.Basic, "Basic")]
    [DataRow(PlanType.Pro, "Pro")]
    [DataRow(PlanType.Enterprise, "Enterprise")]
    [DataRow(PlanType.USImaging, "US Imaging")]
    public void SubscriptionActivationUsesTheActualPlanName(PlanType plan, string expectedPlanName)
    {
        var content = ClientaCustomerEmailTemplates.BuildSubscriptionActivated(
            "en",
            plan,
            "https://clienta.example.test/billing");

        StringAssert.Contains(content.Subject, expectedPlanName);
        StringAssert.Contains(content.HtmlBody, expectedPlanName);
        Assert.IsFalse(content.Subject.Contains("upgraded", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void SubscriptionEndedIncludesUSImagingPlanName()
    {
        var content = ClientaCustomerEmailTemplates.BuildSubscriptionEnded(
            "en",
            PlanType.USImaging,
            DateTime.UtcNow,
            "https://clienta.example.test/billing");

        StringAssert.Contains(content.HtmlBody, "US Imaging");
    }

    [DataTestMethod]
    [DataRow("en", "Problem renewing your Clienta subscription")]
    [DataRow("he", "בעיה בחידוש המנוי שלך ל-Clienta")]
    [DataRow("ar", "مشكلة في تجديد اشتراكك في Clienta")]
    public void PaymentFailureAndCancellationHaveLocalizedSubjects(string language, string paymentFailureSubject)
    {
        var graceEndsAt = DateTime.UtcNow.AddDays(3);
        var failed = ClientaCustomerEmailTemplates.BuildPaymentFailed(
            language,
            graceEndsAt,
            "https://clienta.example.test/billing");
        var ended = ClientaCustomerEmailTemplates.BuildSubscriptionEnded(
            language,
            PlanType.Enterprise,
            graceEndsAt,
            "https://clienta.example.test/billing");

        Assert.AreEqual(paymentFailureSubject, failed.Subject);
        StringAssert.Contains(failed.HtmlBody, "/billing");
        StringAssert.Contains(ended.HtmlBody, "Enterprise");
        StringAssert.Contains(ended.HtmlBody, "/billing");
    }

    [DataTestMethod]
    [DataRow("en", "Your trial will begin after your account is approved.", "Your account is currently waiting for approval.")]
    [DataRow("he", "תקופת הניסיון תתחיל לאחר אישור החשבון.", "החשבון שלך ממתין כרגע לאישור.")]
    [DataRow("ar", "ستبدأ فترتك التجريبية بعد الموافقة على الحساب.", "حسابك بانتظار الموافقة حاليًا.")]
    public void OnboardingEmailsExplainApprovalAndUseTheActualTrialEndDate(
        string language,
        string pendingTrialMessage,
        string pendingStatusMessage)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["App:BaseUrl"] = "https://clienta.example.test"
        }).Build();
        var localization = new OnboardingLocalizationService(config);
        var trialEndsAt = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

        var pending = localization.BuildPendingApprovalWelcomeEmail(language, "Test User");
        var approved = localization.BuildAccountApprovedEmail(
            language,
            "Test User",
            "https://clienta.example.test/login",
            trialEndsAt);

        StringAssert.Contains(pending.HtmlBody, pendingTrialMessage);
        StringAssert.Contains(pending.HtmlBody, pendingStatusMessage);
        Assert.IsFalse(pending.HtmlBody.Contains("21-Day", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(pending.HtmlBody.Contains("21 יום", StringComparison.Ordinal));
        Assert.IsFalse(pending.HtmlBody.Contains("21 يوم", StringComparison.Ordinal));
        Assert.IsFalse(pending.HtmlBody.Contains("immediately log in", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(pending.HtmlBody.Contains("להתחבר מיד", StringComparison.Ordinal));
        Assert.IsFalse(pending.HtmlBody.Contains("فورًا", StringComparison.Ordinal));
        StringAssert.Contains(approved.HtmlBody, "2026-12-01 12:00 UTC");
        Assert.IsFalse(approved.HtmlBody.Contains("21-Day", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(approved.HtmlBody.Contains("21 יום", StringComparison.Ordinal));
        Assert.IsFalse(approved.HtmlBody.Contains("21 يوم", StringComparison.Ordinal));
        Assert.IsFalse(approved.HtmlBody.Contains("14-day", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(approved.HtmlBody.Contains("14 יום", StringComparison.Ordinal));
        Assert.IsFalse(approved.HtmlBody.Contains("14 يوم", StringComparison.Ordinal));
    }
}
