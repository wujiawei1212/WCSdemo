namespace WcsDemo.Domain.Layout.Repositories;

/// <summary>充电策略仓储（DeviceId 为空为全局策略，非空为单车覆写）。</summary>
public interface IChargingPolicyRepository
{
    /// <summary>获取全局默认充电策略。</summary>
    Task<ChargingPolicy?> GetGlobalAsync(CancellationToken cancellationToken = default);

    /// <summary>获取指定设备的独立覆写策略。</summary>
    Task<ChargingPolicy?> GetByDeviceAsync(string deviceId, CancellationToken cancellationToken = default);

    /// <summary>列出全局及所有单车覆写充电策略。</summary>
    Task<IReadOnlyList<ChargingPolicy>> ListAllAsync(CancellationToken cancellationToken = default);

    /// <summary>新增充电策略。</summary>
    Task AddAsync(ChargingPolicy policy, CancellationToken cancellationToken = default);
}

/// <summary>全局仿真参数仓储。</summary>
public interface ISimulationSettingRepository
{
    /// <summary>获取全局仿真参数（单行配置）。</summary>
    Task<SimulationSetting?> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>初始化保存仿真参数记录。</summary>
    Task AddAsync(SimulationSetting setting, CancellationToken cancellationToken = default);
}
