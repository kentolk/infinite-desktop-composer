using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Hud;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Tests;

public sealed class HudPlacementTests
{
    [Fact]
    public void ChosenPersistentMonitorUsesItsNegativeOriginWorkAreaAndDpi()
    {
        var topology = new DesktopTopology([Monitor("primary", "main", 0, 0, 1920, 1040, 96, true),
            Monitor("secondary", "chosen", -2560, -200, 2560, 1400, 144)]);

        Assert.True(HudPlacement.TryCreate(topology, "chosen", out var plan));
        Assert.Equal("secondary", plan!.Monitor.RuntimeId);
        Assert.Equal(new PixelRect(-1505, 1128, -1055, 1188), plan.Bounds);
    }

    [Fact]
    public void DisconnectedOrUnknownChoiceFallsBackWithoutChangingTheChoice()
    {
        var topology = new DesktopTopology([Monitor("unknown", null, -1920, 0, 1920, 1080, 96),
            Monitor("primary", "main", 0, 0, 1920, 1040, 96, true)]);
        const string savedChoice = "disconnected-device";

        Assert.True(HudPlacement.TryCreate(topology, savedChoice, out var plan));
        Assert.Equal("primary", plan!.Monitor.RuntimeId);
        Assert.Equal("disconnected-device", savedChoice);
        Assert.True(HudPlacement.TryCreate(topology, null, out var primary));
        Assert.Equal(plan, primary);
    }

    [Fact]
    public void NoPrimaryUsesFirstMonitorAndNeverAnchorsInTheGap()
    {
        var topology = new DesktopTopology([Monitor("left", "left-id", -2000, 0, 1000, 800, 96),
            Monitor("right", "right-id", 1000, 0, 1000, 800, 96)]);

        Assert.True(HudPlacement.TryCreate(topology, null, out var plan));
        Assert.Equal(new PixelRect(-1650, 752, -1350, 792), plan!.Bounds);
    }

    [Fact]
    public void TinyWorkAreaClampsTheEntireHudInsideIt()
    {
        var topology = new DesktopTopology([Monitor("small", "small-id", -80, -40, 90, 30, 192, true)]);

        Assert.True(HudPlacement.TryCreate(topology, null, out var plan));
        Assert.Equal(new PixelRect(-80, -40, 10, -10), plan!.Bounds);
    }

    [Fact]
    public void TaskbarWorkAreaRatherThanMonitorBoundsDeterminesAnchor()
    {
        var monitor = new ProjectionMonitor("taskbars", new(new(0, 0), new(2000, 1200)),
            new(new(100, 40), new(1800, 960)), true, new(120, 120), "taskbars-id");

        Assert.True(HudPlacement.TryCreate(new([monitor]), null, out var plan));
        Assert.Equal(new PixelRect(812, 940, 1187, 990), plan!.Bounds);
    }

    [Fact]
    public void NoMonitorOrUnknownDpiCannotGuessPlacement()
    {
        Assert.False(HudPlacement.TryCreate(new([]), null, out _));
        var rectangle = new ScreenRect(new(0, 0), new(1920, 1080));
        Assert.False(HudPlacement.TryCreate(new([new("unknown-dpi", rectangle, rectangle, true)]), null, out _));
    }

    [Fact]
    public void FallbackSkipsUnknownDpiButChosenUnknownDpiCannotGuess()
    {
        var rectangle = new ScreenRect(new(0, 0), new(1920, 1080));
        var topology = new DesktopTopology([new("unknown", rectangle, rectangle, true, persistentId: "unknown-id"),
            Monitor("known", "known-id", -1000, 0, 1000, 800, 96)]);

        Assert.True(HudPlacement.TryCreate(topology, "missing", out var fallback));
        Assert.Equal("known", fallback!.Monitor.RuntimeId);
        Assert.False(HudPlacement.TryCreate(topology, "unknown-id", out _));
    }

    private static ProjectionMonitor Monitor(string runtime, string? persistent, double x, double y, double width,
        double height, double dpi, bool primary = false)
    {
        var area = new ScreenRect(new(x, y), new(width, height));
        return new(runtime, area, area, primary, new(dpi, dpi), persistent);
    }
}
