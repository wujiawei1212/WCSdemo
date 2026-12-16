using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using WcsDemo.Infrastructure.Identity;

namespace WcsDemoWebApi.Auth;

/// <summary>JWT 签发结果。</summary>
/// <param name="Token">已签名的紧凑格式 JWT 字符串。</param>
/// <param name="ExpiresAt">令牌过期时间（UTC；经全局 JSON 转换器序列化后以 +08:00 输出）。</param>
public sealed record JwtTokenResult(string Token, DateTime ExpiresAt);

/// <summary>JWT 令牌签发服务。</summary>
public sealed class JwtTokenService(IOptions<JwtOptions> optionsAccessor)
{
    /// <summary>为指定用户与角色列表签发 HMAC-SHA256 JWT 访问令牌。</summary>
    /// <remarks>
    /// 按照 RFC 7519 规范，JWT 载荷中的 <c>nbf</c> 与 <c>exp</c> 必须基于 UTC 时间签发，
    /// 不可转为北京时间墙钟值，以免与标准 JWT 验证器的 UTC 校验基准产生 8 小时偏差。
    /// </remarks>
    public JwtTokenResult GenerateToken(ApplicationUser user, IEnumerable<string> roles)
    {
        ArgumentNullException.ThrowIfNull(user);

        var options = optionsAccessor.Value;
        if (string.IsNullOrWhiteSpace(options.SigningKey) || Encoding.UTF8.GetByteCount(options.SigningKey) < 32)
            throw new InvalidOperationException("Jwt:SigningKey 长度不足 32 字节");

        // 遵循 RFC 7519 使用 DateTime.UtcNow 作为 nbf/exp 基准，不转换为北京时间。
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

        var tokenHandler = new JwtSecurityTokenHandler();
        return new JwtTokenResult(tokenHandler.WriteToken(token), expiresAt);
    }
}
