using WcsDemo.Domain.Common;
using WcsDemo.Domain.System;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class OperationLogTests
{
    [Fact]
    public void Constructor_KeepsFields()
    {
        var before = BeijingTime.Now;
        var log = new OperationLog("Clearance", "清障完成", "admin");

        Assert.Equal("Clearance", log.Category);
        Assert.Equal("清障完成", log.Message);
        Assert.Equal("admin", log.UserName);
        Assert.Equal(DateTimeKind.Unspecified, log.OccurredAt.Kind);
        Assert.InRange(log.OccurredAt, before, BeijingTime.Now);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Constructor_InvalidCategory_Throws(string category)
    {
        Assert.Throws<DomainException>(() => new OperationLog(category, "消息"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Constructor_InvalidMessage_Throws(string message)
    {
        Assert.Throws<DomainException>(() => new OperationLog("Clearance", message));
    }
}
