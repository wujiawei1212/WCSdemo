namespace WcsDemoWebApi.Auth;

/// <summary>模拟器回调接口 API Key 鉴权配置。</summary>
public sealed class SimulatorApiKeyOptions
{
    public const string SectionName = "SimulatorAuth";

    public string ApiKey { get; set; } = string.Empty;
}
