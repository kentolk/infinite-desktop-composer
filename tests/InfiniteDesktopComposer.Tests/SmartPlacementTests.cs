using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Placement;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Tests;

public sealed class SmartPlacementTests
{
    private static readonly WorkspaceIdentity Workspace = new(Guid.NewGuid(), "placement");
    private static ProjectionMonitor Monitor(string id = "primary", double left = 0, bool primary = true, double dpi = 96) =>
        new(id, new(new(left, 0), new(1000, 740)), new(new(left, 0), new(1000, 700)), primary, new(dpi, dpi));
    private static DesktopTopology Topology(params ProjectionMonitor[] monitors) => new(monitors.Length == 0 ? [Monitor()] : monitors);
    private static WorkspaceSession Session(IEnumerable<WindowPlacement>? windows = null, CameraState? camera = null) => new(Workspace, camera ?? new(new(0, 0), 1), windows ?? []);
    private static WindowPlacement Window(double x, double y, double width, double height, SavedWindowState state = SavedWindowState.Normal, PinState? pin = null) =>
        new(Guid.NewGuid(), Workspace.Id, new("fixture"), new(new(x, y), new(width, height)), state, pin);

    [Fact]
    public void EmptyWorkAreaOffersCenteredWindowWithoutChangingSize()
    {
        var first = Assert.IsType<PlacementCandidate>(new SmartPlacementService(Topology()).Evaluate(Session(), new(200, 100)).FirstOrDefault());
        Assert.Equal(PlacementSource.SmartPlacement, first.Source);
        Assert.Equal(new VirtualRect(new(400, 300), new(200, 100)), first.Bounds);
    }

    [Theory]
    [InlineData(96, 516)]
    [InlineData(144, 524)]
    [InlineData(192, 532)]
    public void FreeSpaceBesideObstacleRespectsPerMonitorDipGap(double dpi, double expectedLeft)
    {
        var result = new SmartPlacementService(Topology(Monitor(dpi: dpi))).Evaluate(Session([Window(0, 0, 500, 700)]), new(200, 100));
        var first = Assert.IsType<PlacementCandidate>(result.FirstOrDefault());
        Assert.Equal(PlacementSource.SmartPlacement, first.Source);
        Assert.Equal(expectedLeft, first.Bounds.Position.X);
        Assert.Equal(300, first.Bounds.Position.Y);
        Assert.Equal(new VirtualSize(200, 100), first.Bounds.Size);
    }

    [Fact]
    public void FreeSecondaryWinsOverOverlappingPrimaryFallback()
    {
        var result = new SmartPlacementService(Topology(Monitor(), Monitor("secondary", 1100, false)))
            .Evaluate(Session([Window(0, 0, 1000, 700)]), new(200, 100));
        Assert.NotEmpty(result);
        Assert.Equal(PlacementSource.SmartPlacement, result[0].Source);
        Assert.InRange(result[0].Bounds.Position.X, 1100, 1900);
    }

    [Fact]
    public void CandidatesStayWithinOneWorkAreaAndNeverSpanMonitorGap()
    {
        var result = new SmartPlacementService(Topology(Monitor("left", -1200), Monitor("right", 200, false))).Evaluate(Session(), new(400, 100));
        Assert.NotEmpty(result);
        Assert.All(result, candidate => Assert.True(candidate.Bounds.Position.X >= -1200 && candidate.Bounds.Position.X + 400 <= -200
            || candidate.Bounds.Position.X >= 200 && candidate.Bounds.Position.X + 400 <= 1200));
    }

    [Fact]
    public void PinnedScreenBoundsAreObstaclesEvenWhenTheirWorldBoundsAreFarAway()
    {
        var pinned = Window(100000, 50000, 500, 700, pin: new(new(0, 0)));
        var first = new SmartPlacementService(Topology()).Evaluate(Session([pinned]), new(200, 100)).FirstOrDefault();
        Assert.NotNull(first); Assert.Equal(516, first.Bounds.Position.X);
        Assert.Equal(PlacementSource.SmartPlacement, first.Source);
    }

    [Fact]
    public void MinimizedWindowDoesNotOccupyTheWorkArea()
    {
        var first = new SmartPlacementService(Topology()).Evaluate(Session([Window(0, 0, 1000, 700, SavedWindowState.Minimized)]), new(200, 100)).FirstOrDefault();
        Assert.NotNull(first); Assert.Equal(new VirtualPoint(400, 300), first.Bounds.Position);
        Assert.Equal(PlacementSource.SmartPlacement, first.Source);
    }

    [Fact]
    public void MaximizedWindowStillOccupiesItsSavedPhysicalArea()
    {
        var result = new SmartPlacementService(Topology()).Evaluate(Session([Window(0, 0, 1000, 700, SavedWindowState.Maximized)]), new(200, 100));
        Assert.NotEmpty(result); Assert.All(result, candidate => Assert.Equal(PlacementSource.SafeFallback, candidate.Source));
    }

    [Fact]
    public void NativeEnvelopeIsCheckedBeforeReturningAnyProposal()
    {
        var result = new SmartPlacementService(Topology(Monitor(left: 29000))).Evaluate(Session(), new(200, 100));
        Assert.NotEmpty(result);
        Assert.All(result, candidate => Assert.True(candidate.Bounds.Position.X >= -30000 && candidate.Bounds.Position.Y >= -30000 &&
            candidate.Bounds.Position.X + candidate.Bounds.Size.Width <= 30000 && candidate.Bounds.Position.Y + candidate.Bounds.Size.Height <= 30000));
        Assert.Empty(new SmartPlacementService(Topology(Monitor(left: 31000))).Evaluate(Session(), new(200, 100)));
    }

    [Fact]
    public void SavedOverviewZoomDoesNotScaleNativePlacement()
    {
        var windows = new[] { Window(100, 200, 500, 700) };
        var service = new SmartPlacementService(Topology());
        var first = service.Evaluate(Session(windows, new(new(100, 200), .2)), new(200, 100));
        var second = service.Evaluate(Session(windows, new(new(100, 200), 4)), new(200, 100));
        Assert.NotEmpty(first); Assert.Equal(first, second);
        Assert.Equal(new VirtualPoint(616, 500), first[0].Bounds.Position);
    }

    [Theory]
    [InlineData(96, 64, 48)]
    [InlineData(144, 96, 72)]
    [InlineData(192, 128, 96)]
    public void MinimumDipSizeIsConvertedOnceForTheTargetMonitor(double dpi, double width, double height)
    {
        var first = new SmartPlacementService(Topology(Monitor(dpi: dpi))).Evaluate(Session(), new(20, 10)).FirstOrDefault();
        Assert.NotNull(first); Assert.Equal(new VirtualSize(width, height), first.Bounds.Size);
    }

    [Fact]
    public void FullyOccupiedAreaReturnsExplicitSafeFallback()
    {
        var result = new SmartPlacementService(Topology()).Evaluate(Session([Window(0, 0, 1000, 700)]), new(200, 100));
        Assert.NotEmpty(result);
        Assert.All(result, candidate => Assert.Equal(PlacementSource.SafeFallback, candidate.Source));
        Assert.Equal(new VirtualPoint(400, 300), result[0].Bounds.Position);
        Assert.All(result, candidate => Assert.True(double.IsFinite(candidate.Score)));
    }

    [Fact]
    public void OversizedWindowKeepsItsSizeAndOffersVisibleTitleFallback()
    {
        var first = new SmartPlacementService(Topology()).Evaluate(Session(), new(1100, 800)).FirstOrDefault();
        Assert.NotNull(first); Assert.Equal(PlacementSource.SafeFallback, first.Source);
        Assert.Equal(new VirtualSize(1100, 800), first.Bounds.Size);
        Assert.InRange(first.Bounds.Position.X, 0, 1000 - 64);
        Assert.InRange(first.Bounds.Position.Y, 0, 700 - 48);
    }

    [Fact]
    public void AlmostFullWindowUsesAvailableAreaInsteadOfFailingForPadding()
    {
        var first = new SmartPlacementService(Topology()).Evaluate(Session(), new(998, 698)).FirstOrDefault();
        Assert.NotNull(first); Assert.Equal(PlacementSource.SmartPlacement, first.Source);
        Assert.Equal(new VirtualPoint(1, 1), first.Bounds.Position);
    }

    [Fact]
    public void NoMonitorsAndUnrepresentableNativeSizeHaveNoSafeProposal()
    {
        Assert.Empty(new SmartPlacementService(new([])).Evaluate(Session(), new(200, 100)));
        Assert.Empty(new SmartPlacementService(Topology()).Evaluate(Session(), new(60001, 100)));
        Assert.Empty(new SmartPlacementService(Topology()).Evaluate(Session(), new(double.MaxValue, 100)));
        Assert.Empty(new SmartPlacementService(Topology()).Evaluate(Session(camera: new(new(double.MaxValue, 0), 1)), new(200, 100)));
    }

    [Fact]
    public void ResultsAreDeterministicReadOnlyAndDoNotMutateTheSession()
    {
        var first = Window(0, 0, 500, 700); var second = Window(700, 0, 300, 250);
        var source = Session([first, second]); var camera = source.Camera;
        var service = new SmartPlacementService(Topology());
        var result = service.Evaluate(source, new(200.3, 100.7));
        Assert.NotEmpty(result);
        Assert.Equal(result, service.Evaluate(Session([second, first]), new(200.3, 100.7)));
        Assert.Same(first, source.Windows[0]); Assert.Same(second, source.Windows[1]); Assert.Same(camera, source.Camera);
        Assert.Equal(new VirtualSize(200.3, 100.7), result[0].Bounds.Size);
        Assert.Throws<NotSupportedException>(() => ((IList<PlacementCandidate>)result).Clear());
    }

    [Fact]
    public void CandidateBudgetIsGlobalAndResultsAreBounded()
    {
        var monitors = Enumerable.Range(0, 20).Select(index => Monitor("monitor-" + index, 0, index == 0));
        var windows = Enumerable.Range(0, 100).Select(index => Window((index % 10) * 90, (index / 10) * 65, 60, 45)).ToArray();
        var result = new SmartPlacementService(new(monitors)).EvaluateDetailed(Session(windows), new(100, 80));
        Assert.InRange(result.TestedCandidateCount, 1, 1024);
        Assert.InRange(result.Candidates.Count, 1, 16);
        Assert.Equal(result.Candidates, new SmartPlacementService(new(monitors.Reverse())).Evaluate(Session(windows), new(100, 80)));
    }

    [Theory]
    [InlineData(-1, 64, 48)]
    [InlineData(double.NaN, 64, 48)]
    [InlineData(double.PositiveInfinity, 64, 48)]
    [InlineData(16, 0, 48)]
    [InlineData(16, 64, -1)]
    [InlineData(16, double.PositiveInfinity, 48)]
    public void InvalidGeometryPolicyIsRejected(double gap, double width, double height) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new SmartPlacementService(Topology(), gap, width, height));

    [Fact]
    public void ResolverPreservesTrustedFarRestoredPositionBeforeRulesAndSmartPlacement()
    {
        var restored = new VirtualRect(new(100000, -50000), new(300, 200));
        var rule = new VirtualRect(new(10, 20), new(500, 400));
        var result = PlacementResolver.Resolve(Session(), new(200, 100), new([]), restored, rule);
        Assert.NotNull(result); Assert.Equal(PlacementSource.Restored, result.Source); Assert.Same(restored, result.Bounds);
    }

    [Fact]
    public void ResolverUsesUserRuleBeforeSmartEvenWhenItOverlaps()
    {
        var rule = new VirtualRect(new(-3000, 150), new(300, 200));
        var result = PlacementResolver.Resolve(Session([Window(0, 0, 1000, 700)]), new(200, 100), Topology(), userRule: rule);
        Assert.NotNull(result); Assert.Equal(PlacementSource.UserRule, result.Source); Assert.Same(rule, result.Bounds);
    }

    [Fact]
    public void ResolverRejectsBrokenPreferredGeometryThenFallsThroughInOrder()
    {
        var invalid = new VirtualRect(new(double.MaxValue, 0), new(double.MaxValue, 100));
        var rule = new VirtualRect(new(20, 30), new(300, 200));
        Assert.Equal(PlacementSource.UserRule, PlacementResolver.Resolve(Session(), new(200, 100), Topology(), invalid, rule)!.Source);
        Assert.Equal(PlacementSource.SmartPlacement, PlacementResolver.Resolve(Session(), new(200, 100), Topology(), invalid, invalid)!.Source);
        Assert.Equal(PlacementSource.SafeFallback, PlacementResolver.Resolve(Session([Window(0, 0, 1000, 700)]), new(200, 100), Topology())!.Source);
        Assert.Null(PlacementResolver.Resolve(Session(), new(200, 100), new([])));
    }
}
