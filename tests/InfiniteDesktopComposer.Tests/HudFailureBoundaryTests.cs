using System.ComponentModel;
using InfiniteDesktopComposer.Diagnostics;

namespace InfiniteDesktopComposer.Tests;

public sealed class HudFailureBoundaryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TransientTopologyOrNativeFailureHidesAndAllowsLaterPublication(bool nativeFailure)
    {
        bool visible = true, failing = true;
        double opacity = 1;
        var diagnostics = new List<Exception>();
        void Publish()
        {
            if (failing) throw nativeFailure ? new Win32Exception(5) : new InvalidOperationException("topology unavailable");
            visible = true; opacity = 1;
        }
        void Hide() { visible = false; opacity = 0; }
        Assert.False(HudFailureBoundary.TryRun(Publish, Hide, diagnostics.Add));
        Assert.False(visible);
        Assert.Equal(0, opacity);
        Assert.Single(diagnostics);
        failing = false;
        Assert.True(HudFailureBoundary.TryRun(Publish, Hide, diagnostics.Add));
        Assert.True(visible);
        Assert.Equal(1, opacity);
    }

    [Fact]
    public void OptionalDiagnosticCannotEscalateTheOriginalHudFailure()
    {
        var hidden = false;
        Assert.False(HudFailureBoundary.TryRun(() => throw new Win32Exception(5), () => hidden = true,
            _ => throw new InvalidOperationException("diagnostic unavailable")));
        Assert.True(hidden);
    }

    [Fact]
    public void InvalidProgrammerArgumentRemainsVisibleToCaller()
    {
        Assert.Throws<ArgumentException>(() => HudFailureBoundary.TryRun(
            () => throw new ArgumentException("invalid programmer argument"), () => { }));
    }
}
