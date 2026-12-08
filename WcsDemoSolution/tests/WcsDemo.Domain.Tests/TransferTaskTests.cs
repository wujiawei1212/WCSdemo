using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wcs;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class TransferTaskTests
{
    private static TransferTask NewTask() =>
        new("TASK-0001", TransferTaskType.Move, 10, "LOC-5", "LOC-7");

    [Fact]
    public void NewTask_IsQueued()
    {
        var task = NewTask();

        Assert.Equal(TransferTaskStatus.Queued, task.Status);
        Assert.False(task.WaitingForClearance);
        Assert.Equal(0, task.RerouteCount);
    }

    [Fact]
    public void Start_ThenComplete_Succeeds()
    {
        var task = NewTask();

        task.Start();
        task.Complete();

        Assert.Equal(TransferTaskStatus.Completed, task.Status);
        Assert.NotNull(task.StartedAt);
        Assert.NotNull(task.FinishedAt);
    }

    [Fact]
    public void Complete_FromQueued_Throws()
    {
        var task = NewTask();

        Assert.Throws<DomainException>(() => task.Complete());
    }

    [Fact]
    public void Start_WhileWaitingForClearance_Throws()
    {
        var task = NewTask();
        task.MarkWaitingForClearance();

        Assert.Throws<DomainException>(() => task.Start());
    }

    [Fact]
    public void ClearanceFinished_AllowsStart()
    {
        var task = NewTask();
        task.MarkWaitingForClearance();

        task.ClearanceFinished();
        task.Start();

        Assert.False(task.WaitingForClearance);
        Assert.Equal(TransferTaskStatus.Executing, task.Status);
    }

    [Fact]
    public void MarkWaitingForClearance_FromExecuting_Throws()
    {
        var task = NewTask();
        task.Start();

        Assert.Throws<DomainException>(() => task.MarkWaitingForClearance());
    }

    [Fact]
    public void Fail_ThenRequeue_ResetsExecutionFields()
    {
        var task = NewTask();
        task.Start();
        task.Fail("DEVICE_FAULT");

        Assert.Equal(TransferTaskStatus.Failed, task.Status);
        Assert.Equal("DEVICE_FAULT", task.ErrorCode);

        task.Requeue();

        Assert.Equal(TransferTaskStatus.Queued, task.Status);
        Assert.Null(task.ErrorCode);
        Assert.Null(task.StartedAt);
        Assert.Null(task.FinishedAt);
    }

    [Fact]
    public void Requeue_ClearsWaitingForClearance_AllowsStart()
    {
        var task = NewTask();
        task.MarkWaitingForClearance();
        task.Fail("CLEARANCE_FAILED");

        task.Requeue();
        task.Start();

        Assert.False(task.WaitingForClearance);
        Assert.Equal(TransferTaskStatus.Executing, task.Status);
    }

    [Fact]
    public void Requeue_FromQueued_Throws()
    {
        var task = NewTask();

        Assert.Throws<DomainException>(() => task.Requeue());
    }

    [Fact]
    public void RecordReroute_Increments()
    {
        var task = NewTask();

        task.RecordReroute();
        task.RecordReroute();

        Assert.Equal(2, task.RerouteCount);
    }

    [Fact]
    public void ClearanceTask_KeepsParent()
    {
        var task = new TransferTask(
            "TASK-0002", TransferTaskType.Clearance, 100, "LOC-5", "BUF-1", parentTaskId: 42);

        Assert.Equal(42L, task.ParentTaskId);
        Assert.Equal(TransferTaskType.Clearance, task.Type);
    }

    [Theory]
    [InlineData("", 10, "A", "B")]
    [InlineData("TASK-1", -1, "A", "B")]
    [InlineData("TASK-1", 10, "", "B")]
    [InlineData("TASK-1", 10, "A", " ")]
    public void Constructor_InvalidArguments_Throw(string taskNo, int priority, string source, string target)
    {
        Assert.Throws<DomainException>(() =>
            new TransferTask(taskNo, TransferTaskType.Move, priority, source, target));
    }

    [Fact]
    public void Constructor_InvalidParent_Throws()
    {
        Assert.Throws<DomainException>(() =>
            new TransferTask("TASK-1", TransferTaskType.Clearance, 1, "A", "B", parentTaskId: 0));
    }

    [Fact]
    public void Requeue_WithWaitingForClearance_PreservesFlag()
    {
        var task = NewTask();
        task.MarkWaitingForClearance();
        task.Fail("CLEARANCE_FAILED");

        task.Requeue(waitingForClearance: true);

        Assert.Equal(TransferTaskStatus.Queued, task.Status);
        Assert.True(task.WaitingForClearance);
        Assert.Throws<DomainException>(() => task.Start());
    }

    [Theory]
    [InlineData(TransferTaskType.Charge)]
    [InlineData(TransferTaskType.LeaveCharger)]
    [InlineData(TransferTaskType.IdleCharge)]
    public void Constructor_SupportsChargingTaskTypes(TransferTaskType type)
    {
        var task = new TransferTask("TASK-CHG-1", type, 90, "L1-R1-C1", "L1-R1-C3");

        Assert.Equal(type, task.Type);
    }

    [Fact]
    public void Cancel_FromQueuedOrExecuting_TransitionsToCancelled()
    {
        var queued = new TransferTask("TASK-IDLE-1", TransferTaskType.IdleCharge, 10, "L1-R1-C1", "CHG-1");
        queued.Cancel("PREEMPTED_BY_BUSINESS");

        Assert.Equal(TransferTaskStatus.Cancelled, queued.Status);
        Assert.Equal("PREEMPTED_BY_BUSINESS", queued.ErrorCode);
        Assert.NotNull(queued.FinishedAt);

        var executing = new TransferTask("TASK-IDLE-2", TransferTaskType.IdleCharge, 10, "L1-R1-C1", "CHG-1");
        executing.Start();
        executing.Cancel();

        Assert.Equal(TransferTaskStatus.Cancelled, executing.Status);
        Assert.Null(executing.ErrorCode);
        Assert.NotNull(executing.FinishedAt);
    }

    [Fact]
    public void Cancel_FromTerminalOrWaitingPickupStates_Throws()
    {
        var cancelled = new TransferTask("TASK-IDLE-3", TransferTaskType.IdleCharge, 10, "L1-R1-C1", "CHG-1");
        cancelled.Cancel();
        Assert.Throws<DomainException>(() => cancelled.Cancel());

        var completed = NewTask();
        completed.Start();
        completed.Complete();
        Assert.Throws<DomainException>(() => completed.Cancel());

        var failed = NewTask();
        failed.Start();
        failed.Fail("DEVICE_FAULT");
        Assert.Throws<DomainException>(() => failed.Cancel());

        var waitingPickup = new TransferTask("TASK-OUT-9", TransferTaskType.Outbound, 80, "R1-C01-L01", "CONVEYOR-01");
        waitingPickup.Start();
        waitingPickup.MarkWaitingPickup();
        Assert.Throws<DomainException>(() => waitingPickup.Cancel());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void TaskEvent_BlankDetail_Throws(string detail)
    {
        Assert.Throws<DomainException>(() => new TaskEvent(1, TaskEventType.Fault, detail));
    }

    [Fact]
    public void OutboundTask_MarkWaitingPickup_ThenConfirmPickup_Completes()
    {
        var task = new TransferTask("TASK-OUT-1", TransferTaskType.Outbound, 80, "R1-C01-L01", "CONVEYOR-01");
        task.Start();

        task.MarkWaitingPickup();

        Assert.Equal(TransferTaskStatus.WaitingPickup, task.Status);
        Assert.Null(task.FinishedAt);

        task.ConfirmPickup();

        Assert.Equal(TransferTaskStatus.Completed, task.Status);
        Assert.NotNull(task.FinishedAt);
    }

    [Fact]
    public void MarkWaitingPickup_NonOutboundOrNotExecuting_Throws()
    {
        var inbound = new TransferTask("TASK-IN-1", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R1-C01-L01");
        inbound.Start();
        Assert.Throws<DomainException>(() => inbound.MarkWaitingPickup());

        var queuedOutbound = new TransferTask("TASK-OUT-2", TransferTaskType.Outbound, 80, "R1-C01-L01", "CONVEYOR-01");
        Assert.Throws<DomainException>(() => queuedOutbound.MarkWaitingPickup());
    }

    [Fact]
    public void ConfirmPickup_WhenNotWaitingPickup_Throws()
    {
        var task = new TransferTask("TASK-OUT-3", TransferTaskType.Outbound, 80, "R1-C01-L01", "CONVEYOR-01");
        Assert.Throws<DomainException>(() => task.ConfirmPickup());

        task.Start();
        Assert.Throws<DomainException>(() => task.ConfirmPickup());
    }

    [Fact]
    public void TaskEvent_SupportsWaitingPickupEventType()
    {
        var evt = new TaskEvent(1, TaskEventType.WaitingPickup, """{"conveyor":"CONVEYOR-01"}""");

        Assert.Equal(TaskEventType.WaitingPickup, evt.Type);
    }
}
