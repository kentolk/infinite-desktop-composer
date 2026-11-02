using InfiniteDesktopComposer.Diagnostics;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class DesktopWheelQueueTests
{
    [Fact]
    public void CounterWheelCanCancelPendingZoomBeforeTheUiOpensIt()
    {
        var queue = new DesktopWheelQueue(); var workspace = Guid.NewGuid();
        Assert.False(queue.HasScheduledDrain);
        queue.TryOffer(workspace, 1, new(0, 0), -120, out _);
        Assert.True(queue.HasScheduledDrain);
        queue.TryOffer(workspace, 1, new(0, 0), 120, out var schedule);
        Assert.False(schedule); Assert.Equal(0, queue.Take()!.Delta);
        Assert.True(queue.CompleteDrain()); Assert.False(queue.HasScheduledDrain);
    }

    [Fact]
    public void WheelBurstSchedulesOneDrainAndKeepsLatestPointer()
    {
        var queue = new DesktopWheelQueue(); var workspace = Guid.NewGuid();
        Assert.True(queue.TryOffer(workspace, 4, new(20, 30), -120, out var first)); Assert.True(first);
        Assert.True(queue.TryOffer(workspace, 4, new(-100, 60), -120, out var next)); Assert.False(next);
        var batch = Assert.IsType<DesktopWheelRequest>(queue.Take());
        Assert.Equal(-240, batch.Delta); Assert.Equal(new ScreenPoint(-100, 60), batch.Pointer);
        Assert.Equal(workspace, batch.WorkspaceId); Assert.Equal(4, batch.InputRevision); Assert.True(queue.IsCurrent(batch));
        Assert.Null(queue.Take()); Assert.True(queue.CompleteDrain());
        Assert.True(queue.TryOffer(workspace, 4, new(0, 0), -120, out var restarted)); Assert.True(restarted);
    }

    [Fact]
    public void RequestDuringAsyncDrainIsNotLostAndDoesNotScheduleAnotherWorker()
    {
        var queue = new DesktopWheelQueue(); var workspace = Guid.NewGuid();
        queue.TryOffer(workspace, 1, new(0, 0), -120, out _); Assert.NotNull(queue.Take());
        queue.TryOffer(workspace, 1, new(1, 2), 120, out var schedule); Assert.False(schedule);
        Assert.False(queue.CompleteDrain()); Assert.Equal(120, queue.Take()!.Delta); Assert.True(queue.CompleteDrain());
    }

    [Fact]
    public void NewWorkspaceOrInputRevisionReplacesEarlierWheelIntent()
    {
        var queue = new DesktopWheelQueue(); var old = Guid.NewGuid(); var current = Guid.NewGuid();
        queue.TryOffer(old, 1, new(0, 0), -120, out _);
        queue.TryOffer(current, 2, new(4, 5), -240, out _);
        var batch = queue.Take()!; Assert.Equal(current, batch.WorkspaceId); Assert.Equal(-240, batch.Delta);
        queue.TryOffer(current, 3, new(5, 6), 120, out _);
        queue.TryOffer(current, 4, new(6, 7), -120, out _);
        Assert.Equal(-120, queue.Take()!.Delta);
    }

    [Fact]
    public void CancelInvalidatesTakenAndPendingRequestsWithoutLosingScheduledDrain()
    {
        var queue = new DesktopWheelQueue(); var workspace = Guid.NewGuid();
        queue.TryOffer(workspace, 1, new(0, 0), -120, out _); var old = queue.Take()!;
        queue.TryOffer(workspace, 1, new(1, 1), -120, out _); queue.Cancel();
        Assert.False(queue.IsCurrent(old)); Assert.Null(queue.Take());
        queue.TryOffer(workspace, 2, new(2, 2), -120, out var schedule); Assert.False(schedule);
        Assert.True(queue.IsCurrent(queue.Take()!)); Assert.True(queue.CompleteDrain());
    }

    [Fact]
    public void DeltaAccumulationIsBoundedEvenForLargeBursts()
    {
        var queue = new DesktopWheelQueue(); var workspace = Guid.NewGuid();
        queue.TryOffer(workspace, 1, new(0, 0), int.MinValue, out _);
        queue.TryOffer(workspace, 1, new(0, 0), int.MinValue, out _); Assert.Equal(-14400, queue.Take()!.Delta);
        queue.TryOffer(workspace, 1, new(0, 0), int.MaxValue, out _); Assert.Equal(14400, queue.Take()!.Delta);
    }

    [Fact]
    public void ZeroDeltaDoesNotScheduleWork()
    {
        var queue = new DesktopWheelQueue();
        Assert.False(queue.TryOffer(Guid.NewGuid(), 1, new(0, 0), 0, out var schedule));
        Assert.False(schedule); Assert.Null(queue.Take()); Assert.True(queue.CompleteDrain());
    }
}
