namespace WcsDemoWebApi.Common;

/// <summary>统一接口成功响应包装。</summary>
/// <typeparam name="T">响应载荷类型。</typeparam>
/// <param name="Success">请求是否成功。</param>
/// <param name="Data">业务数据载荷。</param>
/// <param name="Message">可选提示消息。</param>
public sealed record ApiResponse<T>(bool Success, T? Data, string? Message = null)
{
    /// <summary>构造成功响应。</summary>
    public static ApiResponse<T> Ok(T data, string? message = null) => new(true, data, message);
}
