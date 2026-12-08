using WcsDemo.Domain.Common;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class BeijingTimeTests
{
    [Fact]
    public void Now_MatchesUtcPlusEightHours_WithUnspecifiedKind()
    {
        var utcBefore = DateTime.UtcNow;
        var beijingNow = BeijingTime.Now;
        var utcAfter = DateTime.UtcNow;

        Assert.Equal(DateTimeKind.Unspecified, beijingNow.Kind);
        Assert.InRange(beijingNow, utcBefore.AddHours(8), utcAfter.AddHours(8));
    }

    [Fact]
    public void Normalize_ConvertsUtcAndPreservesUnspecifiedWallClock()
    {
        var utc = new DateTime(2026, 12, 8, 15, 30, 0, DateTimeKind.Utc);
        var normalizedFromUtc = BeijingTime.Normalize(utc);
        Assert.Equal(new DateTime(2026, 12, 8, 23, 30, 0, DateTimeKind.Unspecified), normalizedFromUtc);
        Assert.Equal(DateTimeKind.Unspecified, normalizedFromUtc.Kind);

        var bare = new DateTime(2026, 12, 8, 23, 30, 0, DateTimeKind.Unspecified);
        Assert.Equal(bare, BeijingTime.Normalize(bare));
    }

    [Fact]
    public void ToOffset_ReturnsPlusEightOffsetForUtcAndUnspecified()
    {
        var bare = new DateTime(2026, 12, 8, 23, 30, 0, DateTimeKind.Unspecified);
        var offsetFromBare = BeijingTime.ToOffset(bare);
        Assert.Equal(TimeSpan.FromHours(8), offsetFromBare.Offset);
        Assert.Equal(new DateTime(2026, 12, 8, 23, 30, 0), offsetFromBare.DateTime);

        var utc = new DateTime(2026, 12, 8, 15, 30, 0, DateTimeKind.Utc);
        var offsetFromUtc = BeijingTime.ToOffset(utc);
        Assert.Equal(TimeSpan.FromHours(8), offsetFromUtc.Offset);
        Assert.Equal(new DateTime(2026, 12, 8, 23, 30, 0), offsetFromUtc.DateTime);
    }
}
