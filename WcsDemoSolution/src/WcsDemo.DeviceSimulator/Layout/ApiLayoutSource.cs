using System.Net;
using System.Text.Json;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>从 WebApi /api/v1/layouts/simulator 轮询拉取布局与仿真参数。</summary>
public sealed class ApiLayoutSource(
    HttpClient httpClient,
    string endpointUrl,
    string? apiKey = null) : ILayoutSource
{
    /// <inheritdoc />
    public async Task<SimulatorLayout?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(endpointUrl))
            throw new InvalidOperationException("Api 布局来源未配置 EndpointUrl");

        using var request = new HttpRequestMessage(HttpMethod.Get, endpointUrl);
        // 与 WebApi 约定通过 X-Simulator-Key 请求头鉴权（未配置时不附加）
        if (!string.IsNullOrWhiteSpace(apiKey))
            request.Headers.TryAddWithoutValidation("X-Simulator-Key", apiKey);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        // WebApi 尚未发布任何布局时返回 404，按 null 语义交由宿主轮询等待
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var layout = await JsonSerializer.DeserializeAsync<SimulatorLayout>(
            stream, LayoutJson.Options, cancellationToken);
        if (layout is null)
            throw new InvalidDataException("API 返回的布局内容为空");

        return LayoutValidator.NormalizeAndValidate(layout);
    }
}
