namespace Clienta.Api.Entities;

public class StaffPayrollConfiguration : ITenantEntity
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid StaffUserId { get; set; }
    public decimal? HourlyRate { get; set; }
    public string Currency { get; set; } = "ILS";
    public DateTime EffectiveAt { get; set; } = DateTime.UtcNow;
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
