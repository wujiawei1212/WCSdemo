using System.Text.Json;
using System.Text.Json.Serialization;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>布局文件 JSON 配置：camelCase、PascalCase 枚举、允许注释与尾逗号。</summary>
public static class LayoutJson
{
    /// <summary>全局共享的只读 JSON 序列化选项。</summary>
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        options.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
        return options;
    }
}
