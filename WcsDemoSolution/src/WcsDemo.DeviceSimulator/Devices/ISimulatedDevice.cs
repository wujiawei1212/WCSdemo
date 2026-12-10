using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Persistence;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>可被调度推进的模拟设备。</summary>
public interface ISimulatedDevice
{
    string DeviceId { get; }

    DeviceType DeviceType { get; }

    bool IsBusy { get; }

    /// <summary>受理一条任务命令；立即返回受理或拒绝结果。</summary>
    DeviceCommandResult HandleCommand(string stepId, string command, JsonElement args);

    /// <summary>推进仿真时钟，返回本步产生的事件。</summary>
    IReadOnlyList<DeviceEvent> Tick(TimeSpan delta);

    /// <summary>清除故障；非故障状态返回 false。</summary>
    bool ClearFault();

    /// <summary>复位设备至布局初始默认状态。</summary>
    void ResetToDefault();

    DeviceStatus Snapshot();

    /// <summary>采集用于本地持久化的设备运行态快照（Busy 统一规范化为 Idle）。</summary>
    DeviceRuntimeSnapshot CaptureRuntimeState();
}
