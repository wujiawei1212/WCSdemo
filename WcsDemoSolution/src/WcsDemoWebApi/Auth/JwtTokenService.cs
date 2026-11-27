using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using WcsDemo.Infrastructure.Identity;

namespace WcsDemoWebApi.Auth;

/// <summary>JWT 签发结果。</summary>
public sealed record JwtTokenResult(string Token, DateTime ExpiresAt);

/// <summary>JWT 令牌签发服务。</summary>
public sealed class JwtTokenService(IOptions<JwtOptions> optionsAccessor)
{
    private readonly JwtSecurityTokenHandler _tokenHandler = new();

    public JwtTokenResult GenerateToken(ApplicationUser user, IEnumerable<string> roles)
    {
        ArgumentNullException.ThrowIfNull(user);

        var options = optionsAccessor.Value;
        if (string.IsNullOrWhiteSpace(options.SigningKey) || Encoding.UTF8.GetByteCount(options.SigningKey) < 32)
            throw new InvalidOperationException("Jwt:SigningKey 长度不足 32 字节");

        var now = DateTime.UtcNow;
        var expiresAt = now.AddMinutes(options.ExpireMinutes > 0 ? options.ExpireMinutes : 480);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id),
            new(JwtRegisteredClaimNames.UniqueName, user.UserName ?? string.Empty),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
        };

        foreach (var role in roles.Distinct(StringComparer.Ordinal))
        {
            if (!string.IsNullOrWhiteSpace(role))
                claims.Add(new Claim(ClaimTypes.Role, role));
        }

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SigningKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: options.Issuer,
            audience: options.Audience,
            claims: claims,
            notBefore: now,
            expires: expiresAt,
            signingCredentials: credentials);

        return new JwtTokenResult(_tokenHandler.WriteToken(token), expiresAt);
    }
}
