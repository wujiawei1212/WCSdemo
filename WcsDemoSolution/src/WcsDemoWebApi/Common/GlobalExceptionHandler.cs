using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using WcsDemo.Domain.Common;

namespace WcsDemoWebApi.Common;

/// <summary>全局异常处理器，统一将领域及框架异常映射为 RFC 7807 ProblemDetails 响应。</summary>
public sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    /// <summary>捕获未处理异常，按异常类型映射 HTTP 状态码并输出含 <c>traceId</c> 的 ProblemDetails。</summary>
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        // 按异常语义区分客户端错误（4xx）与服务端未预期故障（500）。
        var (status, title) = exception switch
        {
            DomainException => (StatusCodes.Status400BadRequest, "业务规则校验失败"),
            ArgumentException => (StatusCodes.Status400BadRequest, "请求参数无效"),
            UnauthorizedAccessException => (StatusCodes.Status401Unauthorized, "未授权访问"),
            KeyNotFoundException => (StatusCodes.Status404NotFound, "目标资源不存在"),
            InvalidOperationException => (StatusCodes.Status409Conflict, "当前状态冲突"),
            _ => (StatusCodes.Status500InternalServerError, "服务器内部错误"),
        };

        if (status >= 500)
            logger.LogError(exception, "未处理异常：{Path}", httpContext.Request.Path);
        else
            logger.LogWarning("业务异常 {Status}：{Message}", status, exception.Message);

        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            // 5xx 异常对外部调用方隐藏内部异常堆栈与消息细节，避免敏感实现信息泄露。
            Detail = status >= 500 ? "服务器处理请求时发生异常，请查看日志" : exception.Message,
            Instance = httpContext.Request.Path,
        };
        problem.Extensions["traceId"] = httpContext.TraceIdentifier;

        httpContext.Response.StatusCode = status;
        await httpContext.Response.WriteAsJsonAsync(problem, cancellationToken);
        return true;
    }
}
