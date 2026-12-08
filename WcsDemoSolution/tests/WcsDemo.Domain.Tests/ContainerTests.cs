using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class ContainerTests
{
    [Fact]
    public void Constructor_StartsInStockAtLocation()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);

        Assert.Equal(ContainerStatus.InStock, container.Status);
        Assert.Equal(5L, container.LocationId);
        Assert.Null(container.StagingBufferId);
    }

    [Fact]
    public void StageTo_SetsStagingFieldsAndClearsLocation()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);

        container.StageTo(99, 5, 42);

        Assert.Equal(ContainerStatus.Staged, container.Status);
        Assert.Null(container.LocationId);
        Assert.Equal(99L, container.StagingBufferId);
        Assert.Equal(5L, container.OriginalLocationId);
        Assert.Equal(42L, container.StagedByTaskId);
    }

    [Fact]
    public void RestoreTo_ClearsStagingFields()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);
        container.StageTo(99, 5, 42);

        container.RestoreTo(5);

        Assert.Equal(ContainerStatus.InStock, container.Status);
        Assert.Equal(5L, container.LocationId);
        Assert.Null(container.StagingBufferId);
        Assert.Null(container.OriginalLocationId);
        Assert.Null(container.StagedByTaskId);
    }

    [Fact]
    public void StageTo_WhenAlreadyStaged_Throws()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);
        container.StageTo(99, 5, 42);

        Assert.Throws<DomainException>(() => container.StageTo(98, 5, 43));
    }

    [Fact]
    public void StageTo_WithWrongOriginalLocation_Throws()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);

        Assert.Throws<DomainException>(() => container.StageTo(99, 6, 42));
        Assert.Equal(ContainerStatus.InStock, container.Status);
        Assert.Equal(5L, container.LocationId);
    }

    [Fact]
    public void RestoreTo_WrongLocation_Throws()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);
        container.StageTo(99, 5, 42);

        Assert.Throws<DomainException>(() => container.RestoreTo(6));
        Assert.Equal(ContainerStatus.Staged, container.Status);
        Assert.Equal(5L, container.OriginalLocationId);
    }

    [Fact]
    public void RestoreTo_WhenNotStaged_Throws()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);

        Assert.Throws<DomainException>(() => container.RestoreTo(5));
    }

    [Fact]
    public void MoveTo_ChangesLocation()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);

        container.MoveTo(7);

        Assert.Equal(7L, container.LocationId);
    }

    [Fact]
    public void Ship_FromStaged_Throws()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);
        container.StageTo(99, 5, 42);

        Assert.Throws<DomainException>(() => container.Ship());
    }

    [Fact]
    public void Ship_ClearsLocation()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);

        container.Ship();

        Assert.Equal(ContainerStatus.Outbound, container.Status);
        Assert.Null(container.LocationId);
    }

    [Theory]
    [InlineData("", 1, 10, 5)]
    [InlineData("TRAY-0001", 1, 0, 5)]
    [InlineData("TRAY-0001", 1, -1, 5)]
    [InlineData("TRAY-0001", 1, 10, 0)]
    public void Constructor_InvalidArguments_Throws(string barcode, long itemId, int quantity, long locationId)
    {
        Assert.Throws<DomainException>(() => new Container(barcode, itemId, quantity, locationId));
    }

    [Fact]
    public void Constructor_FormatsBatchNoUsingBeijingTimeUtcPlus8()
    {
        var utcTime = new DateTime(2026, 12, 7, 18, 30, 0, DateTimeKind.Utc);
        var expectedBeijing = new DateTime(2026, 12, 8, 2, 30, 0, DateTimeKind.Unspecified);
        var container = new Container("TRAY-BEIJING-1", 1, 10, 5, inboundAt: utcTime);

        Assert.Equal(expectedBeijing, container.InboundAt);
        Assert.Equal(DateTimeKind.Unspecified, container.InboundAt.Kind);
        Assert.Equal("20261208", container.BatchNo);

        Assert.Equal("20261207", Container.FormatBatchNo(new DateTime(2026, 12, 7, 15, 59, 59, DateTimeKind.Utc)));
        Assert.Equal("20261208", Container.FormatBatchNo(new DateTime(2026, 12, 7, 16, 0, 0, DateTimeKind.Utc)));
        Assert.Equal("20261208", Container.FormatBatchNo(new DateTime(2026, 12, 8, 2, 30, 0, DateTimeKind.Unspecified)));
    }

    [Fact]
    public void MoveStageRestore_PreservesInboundAtAndBatchNo()
    {
        var utcTime = new DateTime(2026, 12, 7, 18, 30, 0, DateTimeKind.Utc);
        var expectedBeijing = new DateTime(2026, 12, 8, 2, 30, 0, DateTimeKind.Unspecified);
        var container = new Container("TRAY-FIFO-1", 1, 10, 5, inboundAt: utcTime);

        container.MoveTo(7);
        Assert.Equal(expectedBeijing, container.InboundAt);
        Assert.Equal("20261208", container.BatchNo);

        container.StageTo(99, 7, 42);
        Assert.Equal(expectedBeijing, container.InboundAt);
        Assert.Equal("20261208", container.BatchNo);

        container.RestoreTo(7);
        Assert.Equal(expectedBeijing, container.InboundAt);
        Assert.Equal("20261208", container.BatchNo);
    }

    [Fact]
    public void UpdateInfoManually_OptionalBatchNo_NormalizesAndPreservesInboundAt()
    {
        var utcTime = new DateTime(2026, 12, 7, 18, 30, 0, DateTimeKind.Utc);
        var expectedBeijing = new DateTime(2026, 12, 8, 2, 30, 0, DateTimeKind.Unspecified);
        var container = new Container("TRAY-MAN-1", 1, 10, 5, inboundAt: utcTime);

        // 不传 batchNo 时保留原批次号与入库时间
        container.UpdateInfoManually("TRAY-MAN-2", 2, 15);
        Assert.Equal("20261208", container.BatchNo);
        Assert.Equal(expectedBeijing, container.InboundAt);

        // 传入带分隔符的批次号时规范化为 20261207
        container.UpdateInfoManually("TRAY-MAN-2", 2, 15, batchNo: "2026-12-07");
        Assert.Equal("20261207", container.BatchNo);
        Assert.Equal(expectedBeijing, container.InboundAt);

        // 支持斜杠分隔符
        container.UpdateInfoManually("TRAY-MAN-2", 2, 15, batchNo: "2026/12/06");
        Assert.Equal("20261206", container.BatchNo);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("---")]
    [InlineData("///")]
    [InlineData("123456789012345678901234567890123")]
    public void NormalizeBatchNo_InvalidInput_Throws(string invalidBatch)
    {
        Assert.Throws<DomainException>(() => Container.NormalizeBatchNo(invalidBatch));
    }
}
