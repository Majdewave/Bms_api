using System.Globalization;
using System.Net;
using Clienta.Api.Models;

namespace Clienta.Api.Services;

public sealed record ClientaEmailContent(string Subject, string HtmlBody);

public static class ClientaCustomerEmailTemplates
{
    private static readonly CultureInfo InvariantCulture = CultureInfo.InvariantCulture;

    public static ClientaEmailContent BuildTrialReminder(
        string? language,
        string companyName,
        int daysLeft,
        string plansUrl)
    {
        var lang = ResolveLanguage(language);
        var timeRemaining = daysLeft <= 0
            ? lang switch
            {
                "he" => "פחות מיום אחד",
                "ar" => "أقل من يوم واحد",
                _ => "less than one day"
            }
            : lang switch
            {
                "he" => $"{daysLeft} ימים",
                "ar" => $"{daysLeft} يومًا",
                _ => $"{daysLeft} day(s)"
            };

        return lang switch
        {
            "he" => Create(
                lang,
                "תקופת הניסיון שלך ב-Clienta עומדת להסתיים",
                $"שלום {companyName},",
                $"תקופת הניסיון שלך תסתיים בעוד {timeRemaining}. בחר/י את החבילה המתאימה לצרכים שלך.",
                new[] { "משתמשים ללא הגבלה", "מיתוג מותאם אישית", "תמיכה 24/7" },
                "צפה בחבילות",
                plansUrl),
            "ar" => Create(
                lang,
                "الفترة التجريبية في Clienta توشك على الانتهاء",
                $"مرحبًا {companyName}،",
                $"ستنتهي فترتك التجريبية خلال {timeRemaining}. اختر الباقة التي تناسب احتياجاتك.",
                new[] { "مستخدمون بلا حدود", "علامة تجارية مخصصة", "دعم على مدار الساعة طوال أيام الأسبوع" },
                "عرض الباقات",
                plansUrl),
            _ => Create(
                lang,
                "Your Clienta trial is ending soon",
                $"Hello {companyName},",
                $"Your trial is due to end in {timeRemaining}. Choose the plan that best fits your needs.",
                new[] { "Unlimited users", "Custom branding", "24/7 support" },
                "View Plans",
                plansUrl)
        };
    }

    public static ClientaEmailContent BuildTrialExpired(string? language, string companyName, string plansUrl)
    {
        var lang = ResolveLanguage(language);

        return lang switch
        {
            "he" => Create(
                lang,
                "תקופת הניסיון שלך ב-Clienta הסתיימה",
                $"שלום {companyName},",
                "תקופת הניסיון שלך הסתיימה. כדי להמשיך להשתמש ב-Clienta, בחר/י את החבילה המתאימה לצרכים שלך.",
                new[] { "משתמשים ללא הגבלה", "מיתוג מותאם אישית", "תמיכה 24/7" },
                "צפה בחבילות",
                plansUrl),
            "ar" => Create(
                lang,
                "انتهت الفترة التجريبية في Clienta",
                $"مرحبًا {companyName}،",
                "انتهت فترتك التجريبية. لمواصلة استخدام Clienta، اختر الباقة التي تناسب احتياجاتك.",
                new[] { "مستخدمون بلا حدود", "علامة تجارية مخصصة", "دعم على مدار الساعة طوال أيام الأسبوع" },
                "عرض الباقات",
                plansUrl),
            _ => Create(
                lang,
                "Your Clienta trial has ended",
                $"Hello {companyName},",
                "Your trial has ended. To continue using Clienta, choose the plan that best fits your needs.",
                new[] { "Unlimited users", "Custom branding", "24/7 support" },
                "View Plans",
                plansUrl)
        };
    }

    public static ClientaEmailContent BuildSubscriptionActivated(string? language, PlanType plan, string billingUrl)
    {
        var lang = ResolveLanguage(language);
        var planName = Escape(GetPlanName(plan));

        return lang switch
        {
            "he" => Create(
                lang,
                $"המנוי שלך לחבילת {planName} הופעל בהצלחה.",
                "שלום,",
                $"המנוי שלך לחבילת {planName} הופעל בהצלחה.",
                Array.Empty<string>(),
                "מעבר לחיוב ולמנוי",
                billingUrl),
            "ar" => Create(
                lang,
                $"تم تفعيل اشتراكك في باقة {planName} بنجاح",
                "مرحبًا،",
                $"تم تفعيل اشتراكك في باقة {planName} بنجاح.",
                Array.Empty<string>(),
                "إدارة الاشتراك",
                billingUrl),
            _ => Create(
                lang,
                $"Your {planName} subscription is now active",
                "Hello,",
                $"Your {planName} subscription is now active.",
                Array.Empty<string>(),
                "Manage subscription",
                billingUrl)
        };
    }

    public static ClientaEmailContent BuildPaymentFailed(string? language, DateTime gracePeriodEndsAtUtc, string billingUrl)
    {
        var lang = ResolveLanguage(language);
        var graceEnd = FormatUtc(gracePeriodEndsAtUtc);

        return lang switch
        {
            "he" => Create(
                lang,
                "בעיה בחידוש המנוי שלך ל-Clienta",
                "שלום,",
                $"לא הצלחנו לעבד את תשלום המנוי שלך. יש לבדוק או לעדכן את אמצעי התשלום. תקופת החסד שנפתחה נמשכת שלושה ימים, עד {graceEnd} (UTC).",
                Array.Empty<string>(),
                "עדכון אמצעי תשלום",
                billingUrl),
            "ar" => Create(
                lang,
                "مشكلة في تجديد اشتراكك في Clienta",
                "مرحبًا،",
                $"تعذّر علينا معالجة دفعة الاشتراك. يُرجى التحقق من وسيلة الدفع أو تحديثها. فترة السماح الحالية مدتها ثلاثة أيام وتنتهي في {graceEnd} (UTC).",
                Array.Empty<string>(),
                "تحديث وسيلة الدفع",
                billingUrl),
            _ => Create(
                lang,
                "Problem renewing your Clienta subscription",
                "Hello,",
                $"We could not process your subscription payment. Please check or update your payment method. The existing three-day grace period ends on {graceEnd} (UTC).",
                Array.Empty<string>(),
                "Update payment method",
                billingUrl)
        };
    }

    public static ClientaEmailContent BuildSubscriptionEnded(
        string? language,
        PlanType? plan,
        DateTime? endedAtUtc,
        string billingUrl)
    {
        var lang = ResolveLanguage(language);
        var planName = plan is PlanType.Basic or PlanType.Pro or PlanType.Enterprise or PlanType.USImaging
            ? GetPlanName(plan.Value)
            : null;
        var date = endedAtUtc.HasValue ? FormatUtc(endedAtUtc.Value) : null;

        return lang switch
        {
            "he" => Create(
                lang,
                "המנוי שלך ל-Clienta הסתיים",
                "שלום,",
                BuildEndedMessage(lang, planName, date),
                Array.Empty<string>(),
                "צפה בחבילות",
                billingUrl),
            "ar" => Create(
                lang,
                "انتهى اشتراكك في Clienta",
                "مرحبًا،",
                BuildEndedMessage(lang, planName, date),
                Array.Empty<string>(),
                "عرض الباقات",
                billingUrl),
            _ => Create(
                lang,
                "Your Clienta subscription has ended",
                "Hello,",
                BuildEndedMessage(lang, planName, date),
                Array.Empty<string>(),
                "View Plans",
                billingUrl)
        };
    }

    public static string ResolveLanguage(string? language)
    {
        var normalized = language?.Trim().ToLowerInvariant();
        if (normalized?.StartsWith("he", StringComparison.Ordinal) == true) return "he";
        if (normalized?.StartsWith("ar", StringComparison.Ordinal) == true) return "ar";
        return "en";
    }

    private static string BuildEndedMessage(string language, string? planName, string? endedAt)
    {
        var plan = planName is null
            ? string.Empty
            : language switch
            {
                "he" => $" לחבילת {planName}",
                "ar" => $" في باقة {planName}",
                _ => $" on the {planName} plan"
            };
        var date = endedAt is null
            ? string.Empty
            : language switch
            {
                "he" => $" בתאריך {endedAt} (UTC)",
                "ar" => $" بتاريخ {endedAt} (UTC)",
                _ => $" on {endedAt} (UTC)"
            };

        return language switch
        {
            "he" => $"המנוי שלך{plan} הסתיים{date}. הגישה לחשבון הושעתה. ניתן לבחור חבילה מתאימה בעמוד המנוי.",
            "ar" => $"انتهى اشتراكك{plan}{date}. تم تعليق الوصول إلى حسابك. يمكنك اختيار باقة مناسبة من صفحة الاشتراك.",
            _ => $"Your subscription{plan} has ended{date}. Account access is currently suspended. You can choose a suitable plan from the billing page."
        };
    }

    private static ClientaEmailContent Create(
        string language,
        string subject,
        string greeting,
        string message,
        IReadOnlyList<string> benefits,
        string ctaText,
        string ctaUrl)
    {
        var isRtl = language is "he" or "ar";
        var direction = isRtl ? "rtl" : "ltr";
        var align = isRtl ? "right" : "left";
        var benefitList = benefits.Count == 0
            ? string.Empty
            : $"<ul>{string.Join(string.Empty, benefits.Select(benefit => $"<li>{Escape(benefit)}</li>"))}</ul>";

        var html = $@"<!doctype html>
<html lang='{language}' dir='{direction}'>
<body style='font-family:Arial,Helvetica,sans-serif;direction:{direction};text-align:{align};line-height:1.6'>
  <h2>{Escape(subject)}</h2>
  <p>{Escape(greeting)}</p>
  <p>{Escape(message)}</p>
  {benefitList}
  <p><a href='{Escape(ctaUrl)}'>{Escape(ctaText)}</a></p>
  <p>Clienta</p>
</body>
</html>";

        return new ClientaEmailContent(subject, html);
    }

    private static string FormatUtc(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("yyyy-MM-dd HH:mm", InvariantCulture);

    private static string GetPlanName(PlanType plan) =>
        plan == PlanType.USImaging ? "US Imaging" : plan.ToString();

    private static string Escape(string value) => WebUtility.HtmlEncode(value);
}
