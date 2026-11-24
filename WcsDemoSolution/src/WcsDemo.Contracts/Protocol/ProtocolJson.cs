using System.Text.Json;
using System.Text.Json.Serialization;

namespace WcsDemo.Contracts.Protocol;

/// <summary>协议 JSON 序列化统一配置。</summary>
public static class ProtocolJson
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        // 枚举只序列化为 PascalCase 字符串（默认命名策略），反序列化拒绝整数值。
        options.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
        return options;
    }
}
