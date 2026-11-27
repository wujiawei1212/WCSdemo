namespace WcsDemoWebApi.Auth;

/// <summary>JWT 签发与校验配置。</summary>
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = "WcsDemo";

    public string Audience { get; set; } = "WcsDemoClient";

    public string SigningKey { get; set; } = string.Empty;

    public int ExpireMinutes { get; set; } = 480;
}
