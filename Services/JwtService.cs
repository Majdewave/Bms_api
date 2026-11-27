using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Clienta.Api.Data;
using Clienta.Api.Entities;

namespace Clienta.Api.Services;

public class JwtService
{
    private readonly IConfiguration _config;
    private readonly ILogger<JwtService> _logger;
    private readonly AppDbContext _db;

    public JwtService(IConfiguration config, ILogger<JwtService> logger, AppDbContext db)
    {
        _config = config;
        _logger = logger;
        _db = db;
    }

    public string GenerateToken(User user, Guid tenantId)
    {
        var userPermissions = _db.UserPermissions
            .Include(up => up.Permission)
            .Where(up => up.UserId == user.Id)
            .Select(up => up.Permission.Key)
            .ToList();

        return GenerateToken(user, tenantId, user.Role, userPermissions);
    }

    public string GenerateToken(
        User user,
        Guid tenantId,
        string role,
        IReadOnlyCollection<string> permissions)
    {
        var jwtSettings = _config.GetSection("JwtSettings");

        _logger.LogInformation("=== JWT Generation Debug ===");
        _logger.LogInformation("User ID: {UserId}", user.Id);
        _logger.LogInformation("User Email: {Email}", user.Email);
        _logger.LogInformation("User Role for Tenant: '{Role}'", role);

        var roleValue = string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase)
            ? "Admin"
            : role.Trim();

        var claims = new List<Claim>
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Email, user.Email),
            new Claim(ClaimTypes.Role, roleValue),
            new Claim("tenant_id", tenantId.ToString())
        };

        foreach (var perm in permissions)
            claims.Add(new Claim("permission", perm));

        _logger.LogInformation("Claims added to JWT:");
        foreach (var claim in claims)
        {
            _logger.LogInformation("  - Type: '{Type}', Value: '{Value}'", claim.Type, claim.Value);
        }

        var key = new SymmetricSecurityKey(
            Encoding.UTF8.GetBytes(jwtSettings["Key"]!)
        );

        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: jwtSettings["Issuer"],
            audience: jwtSettings["Audience"],
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(
                int.Parse(jwtSettings["ExpiresInMinutes"]!)
            ),
            signingCredentials: creds
        );

        var tokenString = new JwtSecurityTokenHandler().WriteToken(token);
        _logger.LogInformation("JWT Generated Successfully");
        _logger.LogInformation("============================");
        
        return tokenString;
    }

    public (string Token, DateTime ExpiresAtUtc) GenerateMembershipSelectionToken(Guid userId)
    {
        var jwtSettings = _config.GetSection("JwtSettings");
        var expiresAtUtc = DateTime.UtcNow.AddMinutes(3);
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new Claim("token_use", "membership_selection")
        };
        var credentials = new SigningCredentials(
            GetMembershipSelectionSigningKey(),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: jwtSettings["Issuer"],
            audience: jwtSettings["Audience"],
            claims: claims,
            expires: expiresAtUtc,
            signingCredentials: credentials);

        return (new JwtSecurityTokenHandler().WriteToken(token), expiresAtUtc);
    }

    public Guid? TryValidateMembershipSelectionToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 4096)
            return null;

        var tokenHandler = new JwtSecurityTokenHandler();
        if (!tokenHandler.CanReadToken(token))
            return null;

        var jwtSettings = _config.GetSection("JwtSettings");
        try
        {
            var principal = tokenHandler.ValidateToken(token, new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = GetMembershipSelectionSigningKey(),
                ValidateIssuer = true,
                ValidIssuer = jwtSettings["Issuer"],
                ValidateAudience = true,
                ValidAudience = jwtSettings["Audience"],
                ValidateLifetime = true,
                RequireExpirationTime = true,
                RequireSignedTokens = true,
                ClockSkew = TimeSpan.FromSeconds(15),
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256]
            }, out _);

            if (principal.FindFirst("token_use")?.Value != "membership_selection")
                return null;

            var subject = principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
                ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            return Guid.TryParse(subject, out var userId) ? userId : null;
        }
        catch (SecurityTokenException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private SymmetricSecurityKey GetMembershipSelectionSigningKey()
    {
        var jwtSecret = Encoding.UTF8.GetBytes(_config["JwtSettings:Key"]!);
        using var hmac = new HMACSHA256(jwtSecret);
        var derivedKey = hmac.ComputeHash(Encoding.UTF8.GetBytes("CLIENTA:membership-selection:v1"));
        return new SymmetricSecurityKey(derivedKey);
    }
}
