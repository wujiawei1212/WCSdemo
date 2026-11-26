using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wcs;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class TaskStepTests
{
    private static TaskStep NewStep() =>
        new(1, "SHUTTLE-01", "MoveTo", """{"row":2,"column":3}""", 0, "L1-R2-C3",
            fromRow: 1, fromColumn: 1, fromLayer: 1,
            toRow: 2, toColumn: 3, toLayer: 1);

    [Fact]
    public void HappyPath_ReachesCompleted()
    {
        var step = NewStep();

        step.Dispatch();
        step.Accept();
        step.Start();
        step.Complete();

        Assert.Equal(TaskStepStatus.Completed, step.Status);
        Assert.NotNull(step.StartedAt);
        Assert.NotNull(step.FinishedAt);
    }

    [Fact]
    public void Start_FromPending_Throws()
    {
        var step = NewStep();

        Assert.Throws<DomainException>(() => step.Start());
    }

    [Fact]
    public void Fail_FromRunning_RecordsCode()
    {
        var step = NewStep();
        step.Dispatch();
        step.Accept();
        step.Start();

        step.Fail("RANDOM_FAULT");

        Assert.Equal(TaskStepStatus.Failed, step.Status);
        Assert.Equal("RANDOM_FAULT", step.ErrorCode);
    }

    [Fact]
    public void Fail_FromCompleted_Throws()
    {
        var step = NewStep();
        step.Dispatch();
        step.Accept();
        step.Start();
        step.Complete();

        Assert.Throws<DomainException>(() => step.Fail("X"));
    }

    [Fact]
    public void Timeout_FromAccepted_TimesOut()
    {
        var step = NewStep();
        step.Dispatch();
        step.Accept();

        step.Timeout();

        Assert.Equal(TaskStepStatus.TimedOut, step.Status);
    }

    [Fact]
    public void Timeout_FromDispatching_TimesOut()
    {
        var step = NewStep();
        step.Dispatch();

        step.Timeout();

        Assert.Equal(TaskStepStatus.TimedOut, step.Status);
        Assert.NotNull(step.FinishedAt);
    }

    [Fact]
    public void Timeout_FromPendingOrCompleted_Throws()
    {
        var pending = NewStep();
        Assert.Throws<DomainException>(() => pending.Timeout());

        var completed = NewStep();
        completed.Dispatch();
        completed.Accept();
        completed.Start();
        completed.Complete();
        Assert.Throws<DomainException>(() => completed.Timeout());
    }

    [Theory]
    [InlineData("", "MoveTo", "{}", 0)]
    [InlineData("SHUTTLE-01", "", "{}", 0)]
    [InlineData("SHUTTLE-01", "MoveTo", "", 0)]
    [InlineData("SHUTTLE-01", "MoveTo", "{}", -1)]
    public void Constructor_InvalidArguments_Throw(string deviceId, string command, string args, int segment)
    {
        Assert.Throws<DomainException>(() =>
            new TaskStep(1, deviceId, command, args, segment, null, null, null, null, null, null, null));
    }

    [Fact]
    public void Constructor_InvalidCoordinate_Throws()
    {
        Assert.Throws<DomainException>(() =>
            new TaskStep(1, "SHUTTLE-01", "MoveTo", "{}", 0, null,
                fromRow: 0, fromColumn: 1, fromLayer: 1, toRow: 1, toColumn: 1, toLayer: 1));
    }
}
