namespace InfiniteDesktopComposer.Application.Management;

public sealed record OverviewWindowSource(Guid WindowId, NativeWindowIdentity Identity, MotionOutcome Outcome);
public sealed record OverviewOpenResult(bool Applied, Guid? DraftId, IReadOnlyList<OverviewWindowSource> Sources, string? Message = null);
