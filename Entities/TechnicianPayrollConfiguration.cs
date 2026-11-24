namespace Clienta.Api.Entities;

public class TechnicianPayrollConfiguration : ITenantEntity
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid TechnicianUserId { get; set; }
    public string PaymentMethod { get; set; } = TechnicianPaymentMethods.PerExam;
    public decimal? HourlyRate { get; set; }
    public string Currency { get; set; } = "ILS";
    public DateTime EffectiveAt { get; set; } = DateTime.UtcNow;
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public static class TechnicianPaymentMethods
{
    public const string PerExam = "PerExam";
    public const string Hourly = "Hourly";
}
