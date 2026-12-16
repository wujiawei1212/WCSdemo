using System.Text;

namespace WcsDemoWebApi.Common;

/// <summary>运行期安全配置校验（防止生产环境误用默认占位密钥）。</summary>
public static class RuntimeSecurityValidator
{
    /// <summary>appsettings 中预设的开发占位签名密钥，严禁用于生产环境。</summary>
    public const string DefaultPlaceholderSigningKey =
        "WcsDemo-Default-Signing-Key-Replace-In-Production-32B+";

    /// <summary>校验 JWT 对称签名密钥长度及环境安全性；非开发/测试环境使用占位密钥时直接拒绝启动。</summary>
    public static void ValidateJwtSigningKey(string? signingKey, string environmentName)
    {
        if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
            throw new InvalidOperationException("Jwt:SigningKey 长度不足 32 字节");

        // 仅 Development 与 Testing 环境允许使用仓储默认占位密钥，以便本地快速启动与集成测试。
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
