using System.Text.Json;

namespace WcsDemo.Contracts.Protocol.Messages;

/// <summary>子任务下发报文。</summary>
/// <param name="Command">设备命令名（见 <see cref="WcsDemo.Contracts.Devices.DeviceCommands"/>）。</param>
/// <param name="Args">命令参数 JSON 对象。</param>
public sealed record TaskRequestPayload(string Command, JsonElement Args)
{
    /// <summary>用强类型或匿名对象构造命令参数。</summary>
    /// <param name="command">设备命令名。</param>
    /// <param name="args">将被序列化为 CamelCase JSON 的参数对象。</param>
    /// <returns>构造完成的子任务下发载荷。</returns>
    public static TaskRequestPayload For(string command, object args) =>
        new(command, JsonSerializer.SerializeToElement(args, ProtocolJson.Options));
}

/// <summary>子任务受理报文。</summary>
/// <param name="StepId">被受理的任务步骤编号。</param>
public sealed record TaskAcceptedPayload(string StepId);

/// <summary>子任务完成报文。</summary>
/// <param name="StepId">已完成的任务步骤编号。</param>
public sealed record TaskCompletedPayload(string StepId);

/// <summary>子任务失败报文。</summary>
/// <param name="StepId">失败的任务步骤编号。</param>
/// <param name="ErrorCode">故障或拒绝错误码。</param>
/// <param name="Message">可读失败原因描述。</param>
public sealed record TaskFailedPayload(string StepId, string ErrorCode, string Message);
