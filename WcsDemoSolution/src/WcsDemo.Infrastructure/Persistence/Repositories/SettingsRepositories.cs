using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

/// <summary>充电策略仓储实现。</summary>
/// <remarks>所有查询保持默认变更追踪，支持应用服务直接修改全局或单车策略后通过工作单元提交。</remarks>
public sealed class ChargingPolicyRepository(WcsDbContext db) : IChargingPolicyRepository
{
    /// <summary>获取全局默认充电策略（<c>DeviceId == null</c>）。</summary>
    public Task<ChargingPolicy?> GetGlobalAsync(CancellationToken cancellationToken = default) =>
        db.ChargingPolicies.FirstOrDefaultAsync(x => x.DeviceId == null, cancellationToken);

    /// <summary>获取指定设备的独立覆盖充电策略。</summary>
    public Task<ChargingPolicy?> GetByDeviceAsync(
        string deviceId,
        CancellationToken cancellationToken = default) =>
        db.ChargingPolicies.FirstOrDefaultAsync(x => x.DeviceId == deviceId, cancellationToken);

    /// <summary>查询全部充电策略，全局策略（<c>DeviceId == null</c>）排在最前，其余按设备编号升序。</summary>
    public async Task<IReadOnlyList<ChargingPolicy>> ListAllAsync(
        CancellationToken cancellationToken = default) =>
        await db.ChargingPolicies
            // false (DeviceId == null) 排在 true (DeviceId != null) 之前，确保全局兜底策略始终位于首位
            .OrderBy(x => x.DeviceId != null)
            .ThenBy(x => x.DeviceId)
            .ToListAsync(cancellationToken);

    /// <summary>新增一条充电策略。</summary>
    public async Task AddAsync(ChargingPolicy policy, CancellationToken cancellationToken = default) =>
        await db.ChargingPolicies.AddAsync(policy, cancellationToken);
}

/// <summary>全局仿真参数仓储实现。</summary>
public sealed class SimulationSettingRepository(WcsDbContext db) : ISimulationSettingRepository
{
    /// <summary>获取全局仿真参数单例记录；尚未初始化时返回 <c>null</c>。</summary>
    public Task<SimulationSetting?> GetAsync(CancellationToken cancellationToken = default) =>
        db.SimulationSettings.OrderBy(x => x.Id).FirstOrDefaultAsync(cancellationToken);

    /// <summary>新增全局仿真参数记录。</summary>
    public async Task AddAsync(SimulationSetting setting, CancellationToken cancellationToken = default) =>
        await db.SimulationSettings.AddAsync(setting, cancellationToken);
}
