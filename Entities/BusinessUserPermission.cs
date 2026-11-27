namespace Clienta.Api.Entities;

public class BusinessUserPermission
{
    public Guid Id { get; set; }

    public Guid BusinessUserId { get; set; }
    public virtual BusinessUser BusinessUser { get; set; } = null!;

    public Guid PermissionId { get; set; }
    public virtual Permission Permission { get; set; } = null!;
}
