namespace WcsDemoWebApi.Common;

/// <summary>容器内零外部依赖 HTTP 健康探针（通过 `dotnet WcsDemoWebApi.dll --healthcheck [url]` 调用）。</summary>
public static class HealthCheckProbe
{
    public const string DefaultHealthUrl = "http://127.0.0.1:8080/health";

    public static bool IsProbeCommand(string[] args) =>
        args.Length > 0 && string.Equals(args[0], "--healthcheck", StringComparison.OrdinalIgnoreCase);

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
