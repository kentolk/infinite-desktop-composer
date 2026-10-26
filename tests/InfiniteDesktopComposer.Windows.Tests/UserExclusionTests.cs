using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Infrastructure.Windows;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;

namespace InfiniteDesktopComposer.Windows.Tests;

[Collection("Global input")]
public sealed class UserExclusionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AdditionalExclusionBlocksNewCaptureButKeepsExistingObservationAndRecovery(bool byProcess)
    {
        using var fixture = new NativeWindowFixture();
        var options = new DiagnosticOptions(int.MaxValue);
        var facts = new WindowsWindowCatalog().Inspect(fixture.Normal, options)!.Facts;
        var selection = new WindowSelection(facts.Handle.ToInt64(), facts.ProcessId, facts.ExecutablePath!, facts.ClassName);
        var platform = new WindowsWindowMotionPlatform(options);
        var captured = platform.Capture(selection); Assert.Equal(MotionOutcome.Applied, captured.Outcome);
        var original = captured.Window!;
        try
        {
            platform.UpdateUserExclusions(byProcess ? [facts.ProcessName] : [], byProcess ? [] : [facts.ClassName]);
            Assert.Equal(MotionOutcome.Ineligible, platform.Capture(selection).Outcome);
            Assert.Equal(MotionOutcome.Applied, platform.Observe(original.Identity).Outcome);
            var recovery = new RecoveryEntry(Guid.NewGuid(), original.Identity, original.ScreenBounds, original.Placement, original.State);
            Assert.Equal(MotionOutcome.Applied, platform.Restore(recovery, platform.ReadTopology(), false).Outcome);
            platform.UpdateUserExclusions([], []);
            Assert.Equal(MotionOutcome.Applied, platform.Observe(original.Identity).Outcome);
        }
        finally { platform.ReleaseIdentity(original.Identity); }
    }

    [Fact]
    public void RemovingUserExclusionsCannotRelaxBaseEligibility()
    {
        using var fixture = new NativeWindowFixture(); var options = new DiagnosticOptions(int.MaxValue, excludedClassNames: [fixture.ClassName]);
        var facts = new WindowsWindowCatalog().Inspect(fixture.Normal, options)!.Facts;
        var platform = new WindowsWindowMotionPlatform(options);
        platform.UpdateUserExclusions([], []);
        Assert.Equal(MotionOutcome.Ineligible, platform.Capture(new(facts.Handle.ToInt64(), facts.ProcessId, facts.ExecutablePath!, facts.ClassName)).Outcome);
    }
}
