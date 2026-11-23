using System.Text.Json;

namespace WcsDemo.Contracts.Protocol.Messages;

/// <summary>子任务下发报文。</summary>
public sealed record TaskRequestPayload(string Command, JsonElement Args)
{
    /// <summary>用匿名对象构造参数。</summary>
    public static TaskRequestPayload For(string command, object args) =>
        new(command, JsonSerializer.SerializeToElement(args, ProtocolJson.Options));
}

/// <summary>子任务受理报文。</summary>
public sealed record TaskAcceptedPayload(string StepId);

/// <summary>子任务完成报文。</summary>
public sealed record TaskCompletedPayload(string StepId);

/// <summary>子任务失败报文。</summary>
public sealed record TaskFailedPayload(string StepId, string ErrorCode, string Message);
