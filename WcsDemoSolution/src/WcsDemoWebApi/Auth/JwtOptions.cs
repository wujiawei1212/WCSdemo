namespace WcsDemoWebApi.Auth;

/// <summary>JWT 签发与校验配置（绑定配置节点 <c>Jwt</c>）。</summary>
public sealed class JwtOptions
{
    /// <summary>配置节点名称。</summary>
    public const string SectionName = "Jwt";

    /// <summary>令牌签发者（iss）。</summary>
    public string Issuer { get; set; } = "WcsDemo";

    /// <summary>令牌受众（aud）。</summary>
    public string Audience { get; set; } = "WcsDemoClient";

    /// <summary>HMAC-SHA256 对称签名密钥（UTF-8 编码至少 32 字节）。</summary>
    public string SigningKey { get; set; } = string.Empty;

    /// <summary>令牌有效期（分钟）；非正数时回退默认值 480。</summary>
    public int ExpireMinutes { get; set; } = 480;
}
