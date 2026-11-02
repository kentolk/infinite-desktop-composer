using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Diagnostics;

internal sealed record DesktopWheelRequest(Guid WorkspaceId, long InputRevision, long Generation, ScreenPoint Pointer, int Delta);

/// <summary>One scheduled UI drain, one bounded latest wheel batch, with an explicit cancellation generation.</summary>
internal sealed class DesktopWheelQueue
{
    private readonly object gate = new();
    private DesktopWheelRequest? pending;
    private DesktopWheelRequest? admission;
    private DesktopWheelRequest? completedAdmission;
    private long generation;
    private bool scheduled;
    internal bool HasScheduledDrain { get { lock (gate) return scheduled; } }

    internal bool TryOffer(Guid workspaceId, long inputRevision, ScreenPoint pointer, int delta, out bool schedule)
    {
        ArgumentNullException.ThrowIfNull(pointer);
        lock (gate)
        {
            schedule = false;
            if (delta == 0) return false;
            // Only this still-current opening owns these two controller transitions:
            // CancelInput(NewOperation), then EnterOverview. The admission boundary validates
            // the exact final workspace/revision/draft before committing the batch.
            if (admission is { } opening && opening.Generation == generation && opening.WorkspaceId == workspaceId
                && (inputRevision == opening.InputRevision + 1 || inputRevision == opening.InputRevision + 2))
                inputRevision = opening.InputRevision;
            // A producer may have sampled R/R+1 before the UI committed R+2, then
            // acquired this lock afterward. Keep that validated alias until this
            // overview's generation ends, rather than losing an accepted detent.
            else if (completedAdmission is { } completed && completed.Generation == generation && completed.WorkspaceId == workspaceId
                && (inputRevision == completed.InputRevision || inputRevision == completed.InputRevision + 1))
                inputRevision = completed.InputRevision + 2;
            var combined = pending is { } previous && previous.WorkspaceId == workspaceId
                && previous.InputRevision == inputRevision && previous.Generation == generation
                ? (long)previous.Delta + delta : delta;
            pending = new(workspaceId, inputRevision, generation, pointer, (int)Math.Clamp(combined, -14400, 14400));
            schedule = !scheduled;
            scheduled = true;
            return true;
        }
    }

    internal DesktopWheelRequest? Take()
    {
        lock (gate) { var result = pending; pending = null; return result; }
    }

    internal bool CompleteDrain()
    {
        lock (gate)
        {
            if (pending is not null) return false;
            scheduled = false;
            return true;
        }
    }

    internal bool IsCurrent(DesktopWheelRequest request)
    { lock (gate) return request.Generation == generation; }

    internal bool BeginAdmission(DesktopWheelRequest request)
    {
        lock (gate)
        {
            if (request.Generation != generation || admission is not null) return false;
            completedAdmission = null;
            admission = request;
            return true;
        }
    }

    internal bool CompleteAdmission(DesktopWheelRequest request, long enteredRevision)
    {
        lock (gate)
        {
            if (admission != request || request.Generation != generation || enteredRevision != request.InputRevision + 2) return false;
            if (pending is { } batch && batch.Generation == request.Generation && batch.WorkspaceId == request.WorkspaceId
                && batch.InputRevision == request.InputRevision)
                pending = batch with { InputRevision = enteredRevision };
            admission = null;
            completedAdmission = request;
            return true;
        }
    }

    internal void AbortAdmission(DesktopWheelRequest request)
    {
        lock (gate)
        {
            if (request.Generation != generation) return;
            generation++; pending = null; admission = null; completedAdmission = null;
        }
    }

    internal void Cancel()
    { lock (gate) { generation++; pending = null; admission = null; completedAdmission = null; } }
}
