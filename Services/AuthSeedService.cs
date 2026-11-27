using Clienta.Api.Data;
using Clienta.Api.Entities;
using Microsoft.EntityFrameworkCore;

namespace Clienta.Api.Services;

public class AuthSeedService
{
    private readonly AppDbContext _db;
    private readonly IHostEnvironment _environment;

    public AuthSeedService(AppDbContext db, IHostEnvironment environment)
    {
        _db = db;
        _environment = environment;
    }

    public async Task SeedAsync()
    {
#if DEBUG
        if (_environment.IsDevelopment())
        {
            await SeedDevelopmentDemoAccountsAsync();
        }
#endif

        // ===============================
        // CREATE PERMISSIONS IF MISSING
        // ===============================

        var permissions = new[]
        {
            "manage_clients",
            "manage_appointments",
            "manage_notes",
            "manage_files",
            "manage_staff",
            "manage_invoices",
            "manage_quotes",
            "manage_whatsapp",
            "manage_projects"
        };

        // Remove legacy manage_admins permission if it exists
        var legacyAdminPermission = await _db.Permissions.FirstOrDefaultAsync(p => p.Key == "manage_admins");
        if (legacyAdminPermission != null)
        {
            var legacyUserPerms = _db.UserPermissions.Where(up => up.PermissionId == legacyAdminPermission.Id);
            _db.UserPermissions.RemoveRange(legacyUserPerms);
            _db.Permissions.Remove(legacyAdminPermission);
        }

        foreach (var key in permissions)
        {
            var exists = await _db.Permissions.AnyAsync(p => p.Key == key);

            if (!exists)
            {
                _db.Permissions.Add(new Permission
                {
                    Id = Guid.NewGuid(),
                    Key = key
                });
            }
        }

        await _db.SaveChangesAsync();

        var allPermissions = await _db.Permissions.ToListAsync();

        // Admin users have full access via Role = "Admin" — no DB permissions needed.

        // ===============================
        // ASSIGN STAFF PERMISSIONS
        // ===============================

        var staffPermissions = allPermissions
            .Where(p =>
                p.Key == "manage_clients" ||
                p.Key == "manage_appointments" ||
                p.Key == "manage_notes")
            .ToList();

        var staffUsers = await _db.Users
            .Where(u => u.Role == "Staff")
            .ToListAsync();

        foreach (var staffUser in staffUsers)
        {
            foreach (var permission in staffPermissions)
            {
                var exists = await _db.UserPermissions.AnyAsync(up =>
                    up.UserId == staffUser.Id &&
                    up.PermissionId == permission.Id);

                if (!exists)
                {
                    _db.UserPermissions.Add(new UserPermission
                    {
                        Id = Guid.NewGuid(),
                        UserId = staffUser.Id,
                        PermissionId = permission.Id
                    });
                }
            }
        }

        await _db.SaveChangesAsync();
    }

#if DEBUG
    private async Task SeedDevelopmentDemoAccountsAsync()
    {
        var defaultTenants = await _db.Tenants.Where(t => t.Subdomain == "default").ToListAsync();
        if (defaultTenants.Count > 1)
        {
            _db.Tenants.RemoveRange(defaultTenants.Skip(1));
            await _db.SaveChangesAsync();
        }

        var tenant = await _db.Tenants.FirstOrDefaultAsync(t => t.Subdomain == "default");
        if (tenant == null)
        {
            tenant = new Tenant
            {
                Id = Guid.NewGuid(),
                Name = "Default Tenant",
                Subdomain = "default",
                CreatedAt = DateTime.UtcNow
            };

            _db.Tenants.Add(tenant);
            await _db.SaveChangesAsync();
        }

        var admin = await _db.Users.FirstOrDefaultAsync(u => u.Email == "admin@clienta.local");
        if (admin == null)
        {
            admin = new User
            {
                Id = Guid.NewGuid(),
                Email = "admin@clienta.local",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin123!"),
                Role = "Admin",
                FullName = "System Admin",
                IsActive = true,
                TenantId = tenant.Id,
                CreatedAt = DateTime.UtcNow
            };

            _db.Users.Add(admin);
            _db.BusinessUsers.Add(new BusinessUser
            {
                TenantId = tenant.Id,
                UserId = admin.Id,
                Role = admin.Role,
                RoleLabel = admin.Role
            });
            await _db.SaveChangesAsync();
        }

        var staff = await _db.Users.FirstOrDefaultAsync(u => u.Email == "staff@clienta.local");
        if (staff == null)
        {
            staff = new User
            {
                Id = Guid.NewGuid(),
                Email = "staff@clienta.local",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("Staff123!"),
                Role = "Staff",
                FullName = "Staff User",
                IsActive = true,
                TenantId = tenant.Id,
                CreatedAt = DateTime.UtcNow
            };

            _db.Users.Add(staff);
            _db.BusinessUsers.Add(new BusinessUser
            {
                TenantId = tenant.Id,
                UserId = staff.Id,
                Role = staff.Role,
                RoleLabel = staff.Role
            });
            await _db.SaveChangesAsync();
        }
    }
#endif
}