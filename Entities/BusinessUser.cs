namespace Clienta.Api.Entities;

public class BusinessUser : ITenantEntity
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }
    public virtual Tenant Tenant { get; set; } = default!;

    public Guid UserId { get; set; }
    public virtual User User { get; set; } = null!;

    public string Role { get; set; } = "Staff";
    public string? RoleLabel { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }

    public ICollection<StaffDepartment> StaffDepartments { get; set; } = new List<StaffDepartment>();
    public ICollection<BusinessUserPermission> Permissions { get; set; } = new List<BusinessUserPermission>();
}
