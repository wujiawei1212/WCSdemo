namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>布局来源抽象；阶段 4 接入 API 时新增 ApiLayoutSource 实现。</summary>
public interface ILayoutSource
{
    /// <summary>读取当前布局（含仿真参数）；来源不存在时返回 null。</summary>
    Task<SimulatorLayout?> LoadAsync(CancellationToken cancellationToken = default);
}
