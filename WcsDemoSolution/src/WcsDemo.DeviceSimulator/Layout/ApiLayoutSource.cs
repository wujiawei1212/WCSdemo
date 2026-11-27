using System.Net;
using System.Text.Json;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>从 WebApi /api/v1/layouts/simulator 轮询拉取布局与仿真参数。</summary>
public sealed class ApiLayoutSource(
    HttpClient httpClient,
    string endpointUrl,
    string? apiKey = null) : ILayoutSource
{
    public async Task<SimulatorLayout?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(endpointUrl))
            throw new InvalidOperationException("Api 布局来源未配置 EndpointUrl");

        using var request = new HttpRequestMessage(HttpMethod.Get, endpointUrl);
        if (!string.IsNullOrWhiteSpace(apiKey))
            request.Headers.TryAddWithoutValidation("X-Simulator-Key", apiKey);

        using var response = await httpClient.SendAsync(request, cancellationToken);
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
