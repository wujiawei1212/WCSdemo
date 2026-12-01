using System.Text;

namespace WcsDemoWebApi.Common;

/// <summary>运行期安全配置校验（防止生产环境误用默认占位密钥）。</summary>
public static class RuntimeSecurityValidator
{
    public const string DefaultPlaceholderSigningKey =
        "WcsDemo-Default-Signing-Key-Replace-In-Production-32B+";

    public static void ValidateJwtSigningKey(string? signingKey, string environmentName)
    {
        if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
            throw new InvalidOperationException("Jwt:SigningKey 长度不足 32 字节");

        var isDevelopmentLike = string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase)
            || string.Equals(environmentName, "Testing", StringComparison.OrdinalIgnoreCase);

        if (!isDevelopmentLike
            && string.Equals(signingKey, DefaultPlaceholderSigningKey, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "生产环境禁止使用默认占位 Jwt:SigningKey，请通过环境变量 Jwt__SigningKey 注入至少 32 字节强密钥");
        }
    }
}
