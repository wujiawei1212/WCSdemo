using System.Globalization;
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>容器（托盘/料箱）。清障期间可暂存到缓冲位并记录原位。</summary>
public sealed class Container : Entity
{
    private static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);

    private Container()
    {
    }

    public Container(
        string barcode,
        long itemId,
        int quantity,
        long locationId,
        DateTime? inboundAt = null,
        string? batchNo = null)
    {
        if (string.IsNullOrWhiteSpace(barcode))
            throw new DomainException("容器条码不能为空");
        if (barcode.Length > 64)
            throw new DomainException("容器条码长度不能超过 64");
        if (itemId < 1)
            throw new DomainException("容器必须关联物料");
        if (quantity <= 0)
            throw new DomainException("容器数量必须大于 0");
        if (locationId < 1)
            throw new DomainException("容器必须位于库位");

        Barcode = barcode;
        ItemId = itemId;
        Quantity = quantity;
        LocationId = locationId;
        InboundAt = inboundAt.HasValue ? NormalizeToUtc(inboundAt.Value) : DateTime.UtcNow;
        BatchNo = batchNo is null ? FormatBatchNo(InboundAt) : NormalizeBatchNo(batchNo);
    }

    public string Barcode { get; private set; } = null!;

    public long ItemId { get; private set; }

    public int Quantity { get; private set; }

    /// <summary>批次号；默认按北京时间（UTC+8）入库日期生成 yyyyMMdd。</summary>
    public string BatchNo { get; private set; } = null!;

    /// <summary>入库时间（UTC）；移库、清障暂存与恢复不改变此时间。</summary>
    public DateTime InboundAt { get; private set; }

    public ContainerStatus Status { get; private set; } = ContainerStatus.InStock;

    /// <summary>当前所在库位；出库或清障暂存缓冲位期间为空。</summary>
    public long? LocationId { get; private set; }

    /// <summary>清障暂存缓冲位编号（对应 BufferPositions.Id）；恢复后清空。</summary>
    public long? StagingBufferId { get; private set; }

    /// <summary>清障前的原库位；恢复后清空。</summary>
    public long? OriginalLocationId { get; private set; }

    /// <summary>触发清障的父任务编号；恢复后清空。</summary>
    public long? StagedByTaskId { get; private set; }

    /// <summary>业务移库：更新当前库位。</summary>
    public void MoveTo(long locationId)
    {
        RequireInStock("移动");
        if (locationId < 1)
            throw new DomainException("目标库位无效");
        LocationId = locationId;
    }

    /// <summary>清障移库：货物从原位移入同层缓冲位（离开库位表作用域）。</summary>
    public void StageTo(long bufferPositionId, long originalLocationId, long parentTaskId)
    {
        RequireInStock("暂存");
        if (bufferPositionId < 1 || originalLocationId < 1 || parentTaskId < 1)
            throw new DomainException("暂存参数无效");
        if (LocationId is null || LocationId != originalLocationId)
            throw new DomainException($"容器 {Barcode} 的原库位 {originalLocationId} 与当前库位 {LocationId} 不一致");

        Status = ContainerStatus.Staged;
        LocationId = null;
        StagingBufferId = bufferPositionId;
        OriginalLocationId = originalLocationId;
        StagedByTaskId = parentTaskId;
    }

    /// <summary>恢复移库完成：货物回到原库位，关闭暂存记录。</summary>
    public void RestoreTo(long locationId)
    {
        if (Status != ContainerStatus.Staged)
            throw new DomainException($"容器 {Barcode} 未处于暂存状态，不能恢复");
        if (locationId < 1)
            throw new DomainException("恢复库位无效");
        if (OriginalLocationId is null || locationId != OriginalLocationId)
            throw new DomainException($"容器 {Barcode} 的恢复库位 {locationId} 与原库位 {OriginalLocationId} 不一致");

        Status = ContainerStatus.InStock;
        LocationId = locationId;
        StagingBufferId = null;
        OriginalLocationId = null;
        StagedByTaskId = null;
    }

    /// <summary>出库完成：容器离开仓库。</summary>
    public void Ship()
    {
        RequireInStock("出库");
        Status = ContainerStatus.Outbound;
        LocationId = null;
    }

    /// <summary>人工介入恢复：就地修正容器条码、物料、数量与可选批次号。</summary>
    public void UpdateInfoManually(string barcode, long itemId, int quantity, string? batchNo = null)
    {
        if (string.IsNullOrWhiteSpace(barcode))
            throw new DomainException("容器条码不能为空");
        var trimmed = barcode.Trim();
        if (trimmed.Length > 64)
            throw new DomainException("容器条码长度不能超过 64");
        if (itemId < 1)
            throw new DomainException("容器必须关联物料");
        if (quantity <= 0)
            throw new DomainException("容器数量必须大于 0");

        var normalizedBatchNo = batchNo is not null ? NormalizeBatchNo(batchNo) : null;

        Barcode = trimmed;
        ItemId = itemId;
        Quantity = quantity;
        if (normalizedBatchNo is not null)
            BatchNo = normalizedBatchNo;
    }

    /// <summary>按北京时间（UTC+8 固定偏移）将入库时间格式化为 yyyyMMdd 批次号。</summary>
    public static string FormatBatchNo(DateTime inboundAt)
    {
        var utc = NormalizeToUtc(inboundAt);
        return utc.Add(BeijingOffset).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
    }

    /// <summary>规范化批次号：去除首尾空白及分隔符 '-'/'/'，并校验长度在 1..32 之间。</summary>
    public static string NormalizeBatchNo(string batchNo)
    {
        if (string.IsNullOrWhiteSpace(batchNo))
            throw new DomainException("批次号不能为空");

        var normalized = batchNo.Trim().Replace("-", string.Empty).Replace("/", string.Empty);
        if (normalized.Length is < 1 or > 32)
            throw new DomainException("批次号长度必须在 1–32 之间");

        return normalized;
    }

    private static DateTime NormalizeToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    /// <summary>人工介入恢复：将容器从库位清空并标记为已出库（保留历史库存流水关联）。</summary>
    public void ClearFromLocationManually()
    {
        Status = ContainerStatus.Outbound;
        LocationId = null;
        StagingBufferId = null;
        OriginalLocationId = null;
        StagedByTaskId = null;
    }

    private void RequireInStock(string action)
    {
        if (Status != ContainerStatus.InStock)
            throw new DomainException($"容器 {Barcode} 当前状态 {Status} 不能{action}");
    }
}
