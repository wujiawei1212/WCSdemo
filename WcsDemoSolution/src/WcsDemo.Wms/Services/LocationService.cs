using WcsDemo.Domain.Common;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Wms.Grid;

namespace WcsDemo.Wms.Services;

/// <summary>库位查询、启禁用与入库分配服务。</summary>
public interface ILocationService
{
    Task<IReadOnlyList<Location>> ListAsync(
        LocationStatus? status = null,
        int? layer = null,
        CancellationToken ct = default);

    Task<Location?> GetByIdAsync(long id, CancellationToken ct = default);

    Task<Location> EnableAsync(
        long id,
        string? operatorName = null,
        CancellationToken ct = default);

    Task<Location> DisableAsync(
        long id,
        string? operatorName = null,
        CancellationToken ct = default);

    Task<Location?> AllocateForInboundAsync(
        long itemId,
        IReadOnlySet<long>? excludedLocationIds = null,
        GridCoord? sourceConveyorCoord = null,
        CancellationToken ct = default);
}

public sealed class LocationService(
    ILocationRepository locations,
    ILocationAllocationStrategy allocationStrategy,
    IOperationLogRepository operationLogs,
    IUnitOfWork unitOfWork) : ILocationService
{
    public async Task<IReadOnlyList<Location>> ListAsync(
        LocationStatus? status = null,
        int? layer = null,
        CancellationToken ct = default)
    {
        var list = status.HasValue
            ? await locations.ListByStatusAsync(status.Value, ct)
            : await locations.ListAllAsync(ct);

        if (layer.HasValue)
            return list.Where(l => l.Layer == layer.Value).ToList();

        return list;
    }

    public Task<Location?> GetByIdAsync(long id, CancellationToken ct = default) =>
        locations.GetByIdAsync(id, ct);

    public async Task<Location> EnableAsync(
        long id,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        var location = await locations.GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"库位 {id} 不存在");

        location.Enable();
        await operationLogs.AddAsync(
            new OperationLog("Location", $"启用库位 {location.Code}", operatorName),
            ct);
        await unitOfWork.SaveChangesAsync(ct);
        return location;
    }

    public async Task<Location> DisableAsync(
        long id,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        var location = await locations.GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"库位 {id} 不存在");

        location.Disable();
        await operationLogs.AddAsync(
            new OperationLog("Location", $"禁用库位 {location.Code}", operatorName),
            ct);
        await unitOfWork.SaveChangesAsync(ct);
        return location;
    }

    public Task<Location?> AllocateForInboundAsync(
        long itemId,
        IReadOnlySet<long>? excludedLocationIds = null,
        GridCoord? sourceConveyorCoord = null,
        CancellationToken ct = default) =>
        allocationStrategy.AllocateAsync(itemId, excludedLocationIds, sourceConveyorCoord, ct);
}
