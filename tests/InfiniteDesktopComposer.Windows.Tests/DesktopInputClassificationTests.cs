using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Input;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Infrastructure.Windows.Input;

namespace InfiniteDesktopComposer.Windows.Tests;

public sealed class DesktopInputClassificationTests
{
    [Theory]
    [InlineData("Progman", 10u, 10u, true)]
    [InlineData("WorkerW", 10u, 10u, true)]
    [InlineData("Progman", 11u, 10u, false)]
    [InlineData("WorkerW", 11u, 10u, false)]
    [InlineData("CabinetWClass", 10u, 10u, false)]
    [InlineData("Shell_TrayWnd", 10u, 10u, false)]
    [InlineData("Shell_SecondaryTrayWnd", 10u, 10u, false)]
    [InlineData("SysListView32", 10u, 10u, false)]
    [InlineData("ProgmanExtra", 10u, 10u, false)]
    [InlineData("Progman", 0u, 0u, false)]
    [InlineData("WorkerW", 10u, 0u, false)]
    [InlineData("", 10u, 10u, false)]
    public void OnlyExactDesktopRootsInCurrentShellProcessAreAdmitted(string rootClass, uint rootPid, uint shellPid, bool expected)
        => Assert.Equal(expected, WindowsDesktopSurfaceHitTest.IsShellDesktopRoot(rootClass, rootPid, shellPid));

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void DesktopWheelIsSwallowedOnlyWhenDesktopAndConsumerAccepts(bool desktop, bool accepts, bool expected)
    {
        var router = Ready();
        DesktopWheelInput? received = null;
        Assert.Equal(expected, WindowsGlobalInputSource.TryRouteDesktopWheel(router, new ScreenPoint(-400, 70), -240,
            _ => desktop, input => { received = input; return accepts; }));
        if (desktop) Assert.Equal(new DesktopWheelInput(new ScreenPoint(-400, 70), -240), received);
        else Assert.Null(received);
    }

    [Fact]
    public void MissingConsumerModifiedHeldAndDisabledWheelPassWithoutHitTesting()
    {
        var router = Ready();
        bool UnexpectedHitTest(ScreenPoint _) => throw new InvalidOperationException("Ineligible wheel must pass before native hit testing.");
        bool UnexpectedConsumer(DesktopWheelInput _) => throw new InvalidOperationException("Ineligible wheel must pass to applications.");
        Assert.False(WindowsGlobalInputSource.TryRouteDesktopWheel(router, new ScreenPoint(0, 0), 120, UnexpectedHitTest, null));
        foreach (var key in new uint[] { 0xA4, 0xA5, 0xA2, 0xA3, 0xA0, 0xA1, 0x5B, 0x5C })
        {
            router.HandleKey(key, true);
            Assert.False(WindowsGlobalInputSource.TryRouteDesktopWheel(router, new ScreenPoint(0, 0), 120, UnexpectedHitTest, UnexpectedConsumer));
            router.HandleKey(key, false);
        }
        router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0));
        Assert.False(WindowsGlobalInputSource.TryRouteDesktopWheel(router, new ScreenPoint(0, 0), 120, UnexpectedHitTest, UnexpectedConsumer));
        router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(0, 0));
        router.Disable();
        Assert.False(WindowsGlobalInputSource.TryRouteDesktopWheel(router, new ScreenPoint(0, 0), 120, UnexpectedHitTest, UnexpectedConsumer));
    }

    [Fact]
    public void ZeroDeltaDoesNotClaimDesktopWheel()
    {
        Assert.False(WindowsGlobalInputSource.TryRouteDesktopWheel(Ready(), new ScreenPoint(0, 0), 0,
            _ => throw new InvalidOperationException("Zero delta is not a gesture."),
            _ => throw new InvalidOperationException("Zero delta is not a gesture.")));
    }

    private static PointerGestureRouter Ready()
    {
        var router = new PointerGestureRouter(new Sink());
        router.Initialize([], false);
        return router;
    }

    private sealed class Sink : IComposerCommandSink
    {
        public bool TryPost(ComposerCommand command) => true;
        public void RequestCancel(InputCancelReason reason) { }
        public void RequestRecovery() { }
    }
}
