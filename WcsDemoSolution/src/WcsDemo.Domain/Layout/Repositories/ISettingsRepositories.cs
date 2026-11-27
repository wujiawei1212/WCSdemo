namespace WcsDemo.Domain.Layout.Repositories;

/// <summary>充电策略仓储（DeviceId 为空为全局策略，非空为单车覆写）。</summary>
public interface IChargingPolicyRepository
{
    Task<ChargingPolicy?> GetGlobalAsync(CancellationToken cancellationToken = default);

    Task<ChargingPolicy?> GetByDeviceAsync(string deviceId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ChargingPolicy>> ListAllAsync(CancellationToken cancellationToken = default);

    Task AddAsync(ChargingPolicy policy, CancellationToken cancellationToken = default);
}

/// <summary>全局仿真参数仓储。</summary>
public interface ISimulationSettingRepository
{
    Task<SimulationSetting?> GetAsync(CancellationToken cancellationToken = default);

    Task AddAsync(SimulationSetting setting, CancellationToken cancellationToken = default);
}
