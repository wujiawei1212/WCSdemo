using WcsDemo.Domain.Wcs;
using WcsDemo.Infrastructure.Persistence.Repositories;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

public class TaskRepositoryTests
{
    [Fact]
    public async Task ListQueuedAsync_OrdersByPriorityThenId()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new TransferTaskRepository(db);
        var low = new TransferTask("TASK-L", TransferTaskType.Inbound, 1, "A", "B");
        var high1 = new TransferTask("TASK-H1", TransferTaskType.Clearance, 100, "A", "B");
        var high2 = new TransferTask("TASK-H2", TransferTaskType.Move, 100, "A", "B");
        await repository.AddAsync(low);
        await repository.AddAsync(high1);
        await repository.AddAsync(high2);
        await db.SaveChangesAsync();

        var result = await repository.ListQueuedAsync();

        Assert.Equal(new[] { "TASK-H1", "TASK-H2", "TASK-L" }, result.Select(x => x.TaskNo));
    }

    [Fact]
    public async Task ListDispatchableQueuedAsync_ExcludesWaitingForClearance()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new TransferTaskRepository(db);
        var waitingParent = new TransferTask("TASK-P", TransferTaskType.Outbound, 10, "A", "B");
        waitingParent.MarkWaitingForClearance();
        var clearance = new TransferTask("TASK-C", TransferTaskType.Clearance, 100, "A", "BUF-1");
        var executing = new TransferTask("TASK-E", TransferTaskType.Move, 50, "A", "B");
        executing.Start();
        await repository.AddAsync(waitingParent);
        await repository.AddAsync(clearance);
        await repository.AddAsync(executing);
        await db.SaveChangesAsync();

        var result = await repository.ListDispatchableQueuedAsync();

        Assert.Single(result);
        Assert.Equal("TASK-C", result[0].TaskNo);
    }

    [Fact]
    public async Task ListChildrenAsync_ReturnsChildTasks()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new TransferTaskRepository(db);
        var parent = new TransferTask("TASK-P", TransferTaskType.Move, 10, "A", "B");
        await repository.AddAsync(parent);
        await db.SaveChangesAsync();
        var child = new TransferTask(
            "TASK-C", TransferTaskType.Clearance, 100, "A", "B", parentTaskId: parent.Id);
        await repository.AddAsync(child);
        await db.SaveChangesAsync();

        var result = await repository.ListChildrenAsync(parent.Id);

        Assert.Single(result);
        Assert.Equal("TASK-C", result[0].TaskNo);
    }

    [Fact]
    public async Task ListByOrderNoAsync_ReturnsOrderedTasksForOrder()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new TransferTaskRepository(db);
        await repository.AddAsync(new TransferTask("TASK-1", TransferTaskType.Inbound, 50, "CV", "LOC-1", "IN-001"));
        await repository.AddAsync(new TransferTask("TASK-2", TransferTaskType.Inbound, 50, "CV", "LOC-2", "IN-002"));
        await repository.AddAsync(new TransferTask("TASK-3", TransferTaskType.Inbound, 50, "CV", "LOC-3", "IN-001"));
        await db.SaveChangesAsync();

        var result = await repository.ListByOrderNoAsync("IN-001");

        Assert.Equal(new[] { "TASK-1", "TASK-3" }, result.Select(x => x.TaskNo));
    }

    [Fact]
    public async Task TaskSteps_ListByTask_OrdersBySegment()
    {
        using var db = TestDbContexts.InMemory();
        var taskRepo = new TransferTaskRepository(db);
        var parent = new TransferTask("TASK-STEPS-1", TransferTaskType.Move, 50, "R2-C01-L01", "R2-C02-L01");
        await taskRepo.AddAsync(parent);
        await db.SaveChangesAsync();

        var repository = new TaskStepRepository(db);
        await repository.AddAsync(new TaskStep(parent.Id, "SHUTTLE-01", "MoveTo", "{}", 2, null, null, null, null, null, null, null));
        await repository.AddAsync(new TaskStep(parent.Id, "SHUTTLE-01", "MoveTo", "{}", 1, null, null, null, null, null, null, null));
        await db.SaveChangesAsync();

        var result = await repository.ListByTaskAsync(parent.Id);

        Assert.Equal(new[] { 1, 2 }, result.Select(x => x.SegmentIndex));
    }

    [Fact]
    public async Task TaskSteps_GetByIdAsync_ReturnsMatchingStep()
    {
        using var db = TestDbContexts.InMemory();
        var taskRepo = new TransferTaskRepository(db);
        var parent = new TransferTask("TASK-STEP-GET", TransferTaskType.Move, 50, "R2-C01-L01", "R2-C02-L01");
        await taskRepo.AddAsync(parent);
        await db.SaveChangesAsync();

        var repository = new TaskStepRepository(db);
        var step = new TaskStep(parent.Id, "SHUTTLE-01", "MoveTo", "{}", 1, null, null, null, null, null, null, null);
        await repository.AddAsync(step);
        await db.SaveChangesAsync();

        var loaded = await repository.GetByIdAsync(step.Id);

        Assert.NotNull(loaded);
        Assert.Equal(step.Id, loaded.Id);
        Assert.Equal(parent.Id, loaded.TransferTaskId);
        Assert.Equal("SHUTTLE-01", loaded.DeviceId);
    }

    [Fact]
    public async Task TaskEvents_ListByTask_OrdersByOccurredAt()
    {
        using var db = TestDbContexts.InMemory();
        var taskRepo = new TransferTaskRepository(db);
        var parent = new TransferTask("TASK-EVENTS-1", TransferTaskType.Move, 50, "R2-C01-L01", "R2-C02-L01");
        await taskRepo.AddAsync(parent);
        await db.SaveChangesAsync();

        var repository = new TaskEventRepository(db);
        var first = new TaskEvent(parent.Id, TaskEventType.ReservationWait, "等待预约");
        await repository.AddAsync(first);
        await Task.Delay(15);
        var second = new TaskEvent(parent.Id, TaskEventType.Reroute, "改道");
        await repository.AddAsync(second);
        await Task.Delay(15);
        var third = new TaskEvent(parent.Id, TaskEventType.Fault, "故障");
        await repository.AddAsync(third);
        await db.SaveChangesAsync();

        var result = await repository.ListByTaskAsync(parent.Id);

        Assert.Equal(3, result.Count);
        Assert.Equal(new[] { first.Id, second.Id, third.Id }, result.Select(x => x.Id));
        Assert.True(result[0].OccurredAt <= result[1].OccurredAt);
        Assert.True(result[1].OccurredAt <= result[2].OccurredAt);
    }

    [Fact]
    public async Task ListWaitingPickupAsync_ReturnsOnlyWaitingPickupOrderedById()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new TransferTaskRepository(db);

        var queued = new TransferTask("TASK-Q", TransferTaskType.Outbound, 80, "R1-C01-L01", "CONVEYOR-01");
        var executing = new TransferTask("TASK-E", TransferTaskType.Outbound, 80, "R1-C02-L01", "CONVEYOR-01");
        executing.Start();

        var waiting1 = new TransferTask("TASK-W1", TransferTaskType.Outbound, 80, "R1-C03-L01", "CONVEYOR-01");
        waiting1.Start();
        waiting1.MarkWaitingPickup();

        var waiting2 = new TransferTask("TASK-W2", TransferTaskType.Outbound, 90, "R1-C04-L01", "CONVEYOR-02");
        waiting2.Start();
        waiting2.MarkWaitingPickup();

        var completed = new TransferTask("TASK-C", TransferTaskType.Outbound, 80, "R1-C05-L01", "CONVEYOR-01");
        completed.Start();
        completed.MarkWaitingPickup();
        completed.ConfirmPickup();

        await repository.AddAsync(queued);
        await repository.AddAsync(executing);
        await repository.AddAsync(waiting1);
        await repository.AddAsync(waiting2);
        await repository.AddAsync(completed);
        await db.SaveChangesAsync();

        var result = await repository.ListWaitingPickupAsync();

        Assert.Equal(new[] { "TASK-W1", "TASK-W2" }, result.Select(x => x.TaskNo).ToArray());
    }

    [Fact]
    public async Task AnyActiveAsync_ReturnsTrueWhileWaitingPickupAndFalseAfterConfirm()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new TransferTaskRepository(db);

        var task = new TransferTask("TASK-WAIT", TransferTaskType.Outbound, 80, "R1-C01-L01", "CONVEYOR-01");
        task.Start();
        task.MarkWaitingPickup();
        await repository.AddAsync(task);
        await db.SaveChangesAsync();

        Assert.True(await repository.AnyActiveAsync());

        task.ConfirmPickup();
        await db.SaveChangesAsync();

        Assert.False(await repository.AnyActiveAsync());
    }

    [Fact]
    public async Task ListByIdsAsync_And_ListByOrderNosAsync_BatchQueryDeduplicatesAndHandlesEmpty()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new TransferTaskRepository(db);
        var t1 = new TransferTask("TSK-B1", TransferTaskType.Move, 50, "R2-C01-L01", "R2-C02-L01", "MOV-001");
        var t2 = new TransferTask("TSK-B2", TransferTaskType.Clearance, 80, "R2-C03-L01", "BUF-L1-R3-C3", "CLR-001");
        var t3 = new TransferTask("TSK-B3", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R2-C04-L01", "IN-001");
        await repository.AddAsync(t1);
        await repository.AddAsync(t2);
        await repository.AddAsync(t3);
        await db.SaveChangesAsync();

        Assert.Empty(await repository.ListByIdsAsync([]));
        Assert.Empty(await repository.ListByOrderNosAsync(["", "   "]));

        var byIds = await repository.ListByIdsAsync([t2.Id, t1.Id, t1.Id, 999999]);
        Assert.Equal(new[] { "TSK-B1", "TSK-B2" }, byIds.Select(x => x.TaskNo).ToArray());

        var byOrders = await repository.ListByOrderNosAsync(["CLR-001", "MOV-001", "MOV-001", " ", "UNKNOWN"]);
        Assert.Equal(new[] { "TSK-B1", "TSK-B2" }, byOrders.Select(x => x.TaskNo).ToArray());
    }
}
