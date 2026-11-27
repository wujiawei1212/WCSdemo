using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

/// <summary>充电策略仓储实现。</summary>
public sealed class ChargingPolicyRepository(WcsDbContext db) : IChargingPolicyRepository
{
    public Task<ChargingPolicy?> GetGlobalAsync(CancellationToken cancellationToken = default) =>
        db.ChargingPolicies.FirstOrDefaultAsync(x => x.DeviceId == null, cancellationToken);

    public Task<ChargingPolicy?> GetByDeviceAsync(
        string deviceId,
        CancellationToken cancellationToken = default) =>
        db.ChargingPolicies.FirstOrDefaultAsync(x => x.DeviceId == deviceId, cancellationToken);

    public async Task<IReadOnlyList<ChargingPolicy>> ListAllAsync(
        CancellationToken cancellationToken = default) =>
        await db.ChargingPolicies
            .OrderBy(x => x.DeviceId != null)
            .ThenBy(x => x.DeviceId)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(ChargingPolicy policy, CancellationToken cancellationToken = default) =>
        await db.ChargingPolicies.AddAsync(policy, cancellationToken);
}

/// <summary>全局仿真参数仓储实现。</summary>
public sealed class SimulationSettingRepository(WcsDbContext db) : ISimulationSettingRepository
{
    public Task<SimulationSetting?> GetAsync(CancellationToken cancellationToken = default) =>
        db.SimulationSettings.OrderBy(x => x.Id).FirstOrDefaultAsync(cancellationToken);

    public async Task AddAsync(SimulationSetting setting, CancellationToken cancellationToken = default) =>
        await db.SimulationSettings.AddAsync(setting, cancellationToken);
}
