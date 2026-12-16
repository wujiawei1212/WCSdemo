namespace WcsDemoWebApi.Auth;

/// <summary>模拟器布局拉取接口 API Key 鉴权配置（绑定配置节点 <c>SimulatorAuth</c>）。</summary>
public sealed class SimulatorApiKeyOptions
{
    /// <summary>配置节点名称。</summary>
    public const string SectionName = "SimulatorAuth";

    /// <summary>模拟器调用布局导出接口时需在请求头 <c>X-Simulator-Key</c> 中携带的共享密钥；为空时不校验。</summary>
    public string ApiKey { get; set; } = string.Empty;
}
