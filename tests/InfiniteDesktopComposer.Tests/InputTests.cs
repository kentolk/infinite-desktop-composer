using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Input;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class InputTests
{
    [Fact]
    public void PlainDesktopPanContinuesAcrossApplicationSurface()
    {
        var sink = new RecordingSink();
        var router = Ready(sink);
        Assert.True(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(-100, 20), 10, isDesktopSurface: true));
        Assert.False(router.HandlePointer(PointerInputKind.Move, new ScreenPoint(30, 40), 20));
        Assert.True(router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(50, 60), 30));
        var begin = Assert.IsType<BeginPan>(sink.Commands[0]);
        Assert.Equal(begin.GestureId, Assert.IsType<MovePan>(sink.Commands[1]).GestureId);
        var end = Assert.IsType<EndPan>(sink.Commands[2]);
        Assert.Equal(begin.GestureId, end.GestureId);
        Assert.Equal(new ScreenPoint(50, 60), end.Pointer);
    }

    [Fact]
    public void OrdinaryAppMiddleCannotBeClaimedByCrossingOntoDesktop()
    {
        var sink = new RecordingSink();
        var router = Ready(sink);
        Assert.False(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0)));
        Assert.False(router.HandlePointer(PointerInputKind.Move, new ScreenPoint(5, 5), isDesktopSurface: true));
        Assert.False(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(5, 5), isDesktopSurface: true));
        Assert.False(router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(5, 5), isDesktopSurface: true));
        Assert.Empty(sink.Commands);
    }

    [Theory]
    [InlineData(0xA2u)] [InlineData(0xA3u)] [InlineData(0xA0u)] [InlineData(0xA1u)]
    [InlineData(0x5Bu)] [InlineData(0x5Cu)]
    public void DesktopPanRejectsAndCancelsAdditionalModifiers(uint modifier)
    {
        var sink = new RecordingSink();
        var router = Ready(sink);
        router.HandleKey(modifier, true);
        Assert.False(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0), isDesktopSurface: true));
        Assert.False(router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(0, 0)));
        router.HandleKey(modifier, false);
        Assert.True(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0), isDesktopSurface: true));
        router.HandleKey(modifier, true);
        Assert.Equal(InputCancelReason.AdditionalModifier, Assert.Single(sink.Cancellations));
        Assert.True(router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(0, 0)));
        Assert.DoesNotContain(sink.Commands, command => command is EndPan);
    }

    [Fact]
    public void DesktopOriginDoesNotRequireAltToRemainHeld()
    {
        var sink = new RecordingSink();
        var router = Ready(sink);
        router.HandleKey(0xA4, true);
        Assert.True(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0), isDesktopSurface: true));
        router.HandleKey(0xA4, false);
        Assert.Empty(sink.Cancellations);
        Assert.True(router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(10, 0)));
        Assert.IsType<EndPan>(sink.Commands[1]);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void DesktopCancellationRecoveryEscapeAndDisableRetainClaimedUp(int action)
    {
        var sink = new RecordingSink();
        var router = Ready(sink);
        Assert.True(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0), isDesktopSurface: true));
        if (action == 0) router.Cancel(InputCancelReason.CaptureLost);
        if (action == 1) router.Recovery();
        if (action == 2) router.HandleKey(0x1B, true);
        if (action == 3) router.Disable();
        Assert.True(router.OwnsMiddleSequence);
        Assert.True(router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(0, 0)));
        Assert.DoesNotContain(sink.Commands, command => command is EndPan);
    }

    [Fact]
    public void DesktopStartupAndDisabledInputRequireFreshEnabledNeutralPress()
    {
        var sink = new RecordingSink();
        var router = new PointerGestureRouter(sink);
        router.Initialize([0xA4], true);
        Assert.False(router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(0, 0)));
        Assert.False(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0), isDesktopSurface: true));
        router.HandleKey(0xA4, false);
        router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(0, 0));
        Assert.True(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0), isDesktopSurface: true));
        router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(0, 0));
        router.Disable();
        Assert.False(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0), isDesktopSurface: true));
    }

    [Fact]
    public void DesktopWheelEligibilityRequiresEnabledNeutralInputAndNoHeldMiddle()
    {
        var router = new PointerGestureRouter(new RecordingSink());
        Assert.False(router.CanUseDesktopWheel);
        router.Initialize([], false);
        Assert.True(router.CanUseDesktopWheel);
        foreach (var key in new uint[] { 0xA4, 0xA5, 0xA2, 0xA3, 0xA0, 0xA1, 0x5B, 0x5C })
        {
            router.HandleKey(key, true);
            Assert.False(router.CanUseDesktopWheel);
            router.HandleKey(key, false);
            Assert.True(router.CanUseDesktopWheel);
        }
        router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0));
        Assert.False(router.CanUseDesktopWheel);
        router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(0, 0));
        Assert.True(router.CanUseDesktopWheel);
        router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0), isDesktopSurface: true);
        Assert.False(router.CanUseDesktopWheel);
        router.Cancel(InputCancelReason.CaptureLost);
        Assert.False(router.CanUseDesktopWheel);
        router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(0, 0));
        Assert.True(router.CanUseDesktopWheel);
        router.Disable();
        Assert.False(router.CanUseDesktopWheel);
    }

    [Fact]
    public void AltReleaseCancelsPanButStillConsumesMatchingMiddleUp()
    {
        var sink = new RecordingSink();
        var router = Ready(sink);
        router.HandleKey(0xA4, true);
        Assert.True(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(10, 20)));
        var begin = Assert.IsType<BeginPan>(Assert.Single(sink.Commands));
        Assert.False(router.HandlePointer(PointerInputKind.Move, new ScreenPoint(30, 40)));
        Assert.Equal(begin.GestureId, Assert.IsType<MovePan>(sink.Commands[1]).GestureId);
        router.HandleKey(0xA4, false);
        Assert.Equal(InputCancelReason.ModifierReleased, Assert.Single(sink.Cancellations));
        Assert.True(router.OwnsMiddleSequence);
        Assert.True(router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(50, 60)));
        Assert.False(router.OwnsMiddleSequence);
        Assert.DoesNotContain(sink.Commands, command => command is EndPan);
    }

    [Fact]
    public void EndUsesAbsoluteFinalPointerAndSameGesture()
    {
        var sink = new RecordingSink();
        var router = Ready(sink);
        router.HandleKey(0xA5, true);
        Assert.True(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(-10, 20)));
        Assert.True(router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(-40, 60)));
        var begin = Assert.IsType<BeginPan>(sink.Commands[0]);
        var end = Assert.IsType<EndPan>(sink.Commands[1]);
        Assert.Equal(begin.GestureId, end.GestureId);
        Assert.Equal(new ScreenPoint(-40, 60), end.Pointer);
    }

    [Fact]
    public void OrdinaryMiddleDownCannotBeClaimedWhenAltArrivesLater()
    {
        var sink = new RecordingSink();
        var router = Ready(sink);
        Assert.False(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0)));
        router.HandleKey(0xA4, true);
        Assert.False(router.HandlePointer(PointerInputKind.Move, new ScreenPoint(5, 5)));
        Assert.False(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(5, 5)));
        Assert.False(router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(5, 5)));
        Assert.Empty(sink.Commands);
    }

    [Theory]
    [InlineData(0xA2u)] [InlineData(0xA3u)] [InlineData(0xA0u)] [InlineData(0xA1u)]
    [InlineData(0x5Bu)] [InlineData(0x5Cu)]
    public void OtherModifierPreventsClaimAndCancelsAnExistingPan(uint modifier)
    {
        var sink = new RecordingSink();
        var router = Ready(sink);
        router.HandleKey(0xA5, true);
        router.HandleKey(modifier, true);
        Assert.False(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0)));
        Assert.False(router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(0, 0)));
        router.HandleKey(modifier, false);
        Assert.True(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0)));
        router.HandleKey(modifier, true);
        Assert.Equal(InputCancelReason.AdditionalModifier, Assert.Single(sink.Cancellations));
        Assert.True(router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(0, 0)));
    }

    [Fact]
    public void BothAltSidesMustBeReleasedBeforeLosingAlt()
    {
        var sink = new RecordingSink();
        var router = Ready(sink);
        router.HandleKey(0xA4, true);
        router.HandleKey(0xA5, true);
        Assert.True(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0)));
        router.HandleKey(0xA4, false);
        Assert.Empty(sink.Cancellations);
        router.HandleKey(0xA5, false);
        Assert.Equal(InputCancelReason.ModifierReleased, Assert.Single(sink.Cancellations));
    }

    [Fact]
    public void StartupHeldStateWaitsForAllNeutralThenFreshPress()
    {
        var sink = new RecordingSink();
        var router = new PointerGestureRouter(sink);
        router.Initialize([0xA4], true);
        Assert.False(router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(0, 0)));
        Assert.False(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0)));
        router.HandleKey(0xA4, false);
        router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(0, 0));
        router.HandleKey(0xA5, true);
        Assert.True(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0)));
    }

    [Fact]
    public void RejectedBeginPassesBothButtonEdgesAndRejectedEndSignalsPriorityCancellation()
    {
        var sink = new RecordingSink { Accept = false };
        var router = Ready(sink);
        router.HandleKey(0xA4, true);
        Assert.False(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0)));
        Assert.False(router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(0, 0)));
        sink.Accept = true;
        Assert.True(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0)));
        sink.Accept = false;
        Assert.True(router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(0, 0)));
        Assert.Contains(InputCancelReason.QueueOverflow, sink.Cancellations);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void CancellationRecoveryEscapeAndDisableRetainClaimedUp(int action)
    {
        var sink = new RecordingSink();
        var router = Ready(sink);
        router.HandleKey(0xA4, true);
        Assert.True(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0)));
        if (action == 0) router.Cancel(InputCancelReason.CaptureLost);
        if (action == 1) router.Recovery();
        if (action == 2) router.HandleKey(0x1B, true);
        if (action == 3) router.Disable();
        Assert.True(router.OwnsMiddleSequence);
        Assert.True(router.HandlePointer(PointerInputKind.MiddleUp, new ScreenPoint(0, 0)));
        Assert.DoesNotContain(sink.Commands, command => command is EndPan);
        if (action == 1) Assert.Equal(1, sink.Recoveries);
        else Assert.Single(sink.Cancellations);
    }

    [Fact]
    public void NonModifierKeysPassWithoutAffectingRecognition()
    {
        var sink = new RecordingSink();
        var router = Ready(sink);
        for (uint key = 0x30; key <= 0x5A; key++) router.HandleKey(key, true);
        router.HandleKey(0xA4, true);
        Assert.True(router.HandlePointer(PointerInputKind.MiddleDown, new ScreenPoint(0, 0)));
    }

    [Theory]
    [InlineData(InputModifiers.None, 0x52u)] [InlineData(InputModifiers.Shift, 0x52u)]
    [InlineData((InputModifiers)16, 0x52u)] [InlineData(InputModifiers.Alt, 0u)]
    [InlineData(InputModifiers.Control, 256u)] [InlineData(InputModifiers.Alt, 0x7Bu)]
    public void InvalidHotkeysAreRejected(InputModifiers modifiers, uint key) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new EmergencyHotkey(modifiers, key));

    private static PointerGestureRouter Ready(RecordingSink sink)
    {
        var router = new PointerGestureRouter(sink);
        router.Initialize([], false);
        return router;
    }

    private sealed class RecordingSink : IComposerCommandSink
    {
        public bool Accept { get; set; } = true;
        public List<ComposerCommand> Commands { get; } = [];
        public List<InputCancelReason> Cancellations { get; } = [];
        public int Recoveries { get; private set; }
        public bool TryPost(ComposerCommand command) { if (Accept) Commands.Add(command); return Accept; }
        public void RequestCancel(InputCancelReason reason) => Cancellations.Add(reason);
        public void RequestRecovery() => Recoveries++;
    }
}
