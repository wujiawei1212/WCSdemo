using WcsDemo.Domain.Common;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;

namespace WcsDemo.Wms.Services;

/// <summary>物料主数据管理服务。</summary>
public interface IItemService
{
    Task<Item> CreateAsync(
        string sku,
        string name,
        string? specification = null,
        string? operatorName = null,
        CancellationToken ct = default);

    Task<Item> UpdateAsync(
        long id,
        string name,
        string? specification = null,
        string? operatorName = null,
        CancellationToken ct = default);

    Task<Item?> GetByIdAsync(long id, CancellationToken ct = default);

    Task<IReadOnlyList<Item>> ListAsync(CancellationToken ct = default);
}

public sealed class ItemService(
    IItemRepository items,
    IOperationLogRepository operationLogs,
    IUnitOfWork unitOfWork) : IItemService
{
    public async Task<Item> CreateAsync(
        string sku,
        string name,
        string? specification = null,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sku))
            throw new DomainException("SKU 不能为空");

        var normalizedSku = sku.Trim();
        var existing = await items.GetBySkuAsync(normalizedSku, ct);
        if (existing is not null)
            throw new InvalidOperationException($"SKU {normalizedSku} 已存在");

        var item = new Item(normalizedSku, name, specification);
        await items.AddAsync(item, ct);
        await operationLogs.AddAsync(
            new OperationLog("Item", $"创建物料 {item.Sku}（{item.Name}）", operatorName),
            ct);
        await unitOfWork.SaveChangesAsync(ct);
        return item;
    }

    public async Task<Item> UpdateAsync(
        long id,
        string name,
        string? specification = null,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        var item = await items.GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"物料 {id} 不存在");

        item.Update(name, specification);
        await operationLogs.AddAsync(
            new OperationLog("Item", $"更新物料 {item.Sku}（{item.Name}）", operatorName),
            ct);
        await unitOfWork.SaveChangesAsync(ct);
        return item;
    }

    public Task<Item?> GetByIdAsync(long id, CancellationToken ct = default) =>
        items.GetByIdAsync(id, ct);

    public Task<IReadOnlyList<Item>> ListAsync(CancellationToken ct = default) =>
        items.ListAsync(ct);
}
