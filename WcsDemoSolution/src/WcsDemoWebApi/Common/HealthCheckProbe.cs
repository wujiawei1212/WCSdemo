namespace WcsDemoWebApi.Common;

/// <summary>
/// 容器内零外部依赖 HTTP 健康探针（通过 <c>dotnet WcsDemoWebApi.dll --healthcheck [url]</c> 调用），
/// 避免在精简运行时镜像中额外安装 <c>curl</c> 或 <c>wget</c>。
/// </summary>
public static class HealthCheckProbe
{
    /// <summary>默认探针请求地址。</summary>
    public const string DefaultHealthUrl = "http://127.0.0.1:8080/health";

    /// <summary>判断命令行参数是否为健康检查探针模式。</summary>
    public static bool IsProbeCommand(string[] args) =>
        args.Length > 0 && string.Equals(args[0], "--healthcheck", StringComparison.OrdinalIgnoreCase);

    /// <summary>请求目标健康检查端点并返回进程退出码（2xx 返回 0，其余或异常返回 1）。</summary>
    public static async Task<int> RunAsync(
        string[] args,
        HttpMessageHandler? handler = null,
        CancellationToken cancellationToken = default)
    {
        var url = args.Length > 1 && !string.IsNullOrWhiteSpace(args[1])
            ? args[1]
            : DefaultHealthUrl;

        using var client = handler is null
            ? new HttpClient { Timeout = TimeSpan.FromSeconds(5) }
            : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(5) };

        try
        {
            using var response = await client.GetAsync(url, cancellationToken);
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch
        {
            return 1;
        }
    }
}
