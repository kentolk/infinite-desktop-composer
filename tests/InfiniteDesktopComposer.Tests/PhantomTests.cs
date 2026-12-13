using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

/// <summary>Phantom windows are live canvas placeholders for tracked windows that were minimized or closed.</summary>
public sealed class PhantomTests
{
    private static ComposerStateStore Store() => new(new(new(Guid.NewGuid(), "test"), new CameraState(new(0, 0), 1), []));

    private sealed class Platform : IWindowMotionPlatform, IWindowLifetimeVerifier
    {
        public SavedWindowState State = SavedWindowState.Normal;
        public MotionOutcome ObservationOutcome = MotionOutcome.Applied;
        public bool LifetimeClosed;
        public PixelRect Bounds = new(100, 100, 400, 300);
        public NativeWindowIdentity Identity = new(Guid.NewGuid(), 4242, 10, 1000, 1, "fixture.exe", "fixture");
        public CaptureResult Capture(WindowSelection selection) => new(new(Identity, Bounds,
            new(0, State == SavedWindowState.Normal ? 1u : State == SavedWindowState.Minimized ? 2u : 3u, 0, 0, 0, 0, Bounds), State), MotionOutcome.Applied);
        public CaptureResult Observe(NativeWindowIdentity identity) => ObservationOutcome == MotionOutcome.Applied
            ? new CaptureResult(new(identity, Bounds, new(0, 1, 0, 0, 0, 0, Bounds), State), MotionOutcome.Applied)
            : new CaptureResult(null, ObservationOutcome);
        public DesktopTopology ReadTopology() => new([new("primary", new(new(0, 0), new(1920, 1080)), new(new(0, 0), new(1920, 1040)), true)]);
        public IReadOnlyList<MotionResult> MoveBatch(IReadOnlyList<NativeMove> moves, CancellationToken cancellationToken) =>
            moves.Select(m => new MotionResult(m.WindowId, MotionOutcome.Applied, ObservedBounds: m.Target)).ToArray();
        public MotionResult Restore(RecoveryEntry entry, DesktopTopology topology, bool startup) => new(entry.WindowId, MotionOutcome.Applied);
        public void ReleaseIdentity(NativeWindowIdentity identity) { }
        public bool IsLifetimeClosed(NativeWindowIdentity identity) => LifetimeClosed;
    }

    private sealed class Journal : IRecoveryJournal
    {
        public RecoveryDocument? Document;
        public Task<JournalReadResult> ReadAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new JournalReadResult(Document is null ? JournalReadKind.Missing : JournalReadKind.Valid, Document));
        public Task WriteAsync(RecoveryDocument document, CancellationToken cancellationToken) { Document = document; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Activation : IPhantomActivationService
    {
        public List<PhantomKind> Restored = [];
        public List<PhantomKind> Relaunched = [];
        public bool RestoreResult = true;
        public bool RelaunchResult = true;
        public Task<bool> RestoreAsync(PhantomWindow phantom, CancellationToken cancellationToken) { Restored.Add(phantom.Kind); return Task.FromResult(RestoreResult); }
        public Task<bool> RelaunchAsync(PhantomWindow phantom, CancellationToken cancellationToken) { Relaunched.Add(phantom.Kind); return Task.FromResult(RelaunchResult); }
    }

    private sealed class Titles : IWindowTitleSource
    {
        public string? Title;
        public string? ReadTitle(long handleValue) => Title;
    }

    private static (WindowManagementEngine Engine, Platform Platform, Activation Activation, Titles Titles) CreateEngine(Activation? activation = null, Titles? titles = null)
    {
        var platform = new Platform();
        var store = Store();
        var controller = new ComposerController(store);
        activation ??= new Activation();
        titles ??= new Titles();
        var engine = new WindowManagementEngine(controller, store, platform, new Journal(), null, activation, titles);
        return (engine, platform, activation, titles);
    }

    [Fact]
    public async Task Minimized_tracked_window_creates_a_minimized_phantom()
    {
        var (engine, platform, _, titles) = CreateEngine(titles: new Titles { Title = "Editor" });
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(4242, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Empty(engine.Phantoms.Active);
        platform.State = SavedWindowState.Minimized;
        engine.NotifyLifecycleChanged();
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        var phantom = Assert.Single(engine.Phantoms.Active);
        Assert.Equal(PhantomKind.Minimized, phantom.Kind);
        Assert.Equal("Editor", phantom.Title);
        Assert.Equal(4242, phantom.HandleValue);
        Assert.Equal(new VirtualPoint(100, 100), phantom.Bounds.Position);
        await engine.DisposeAsync();
    }

    [Fact]
    public async Task Closed_tracked_window_creates_a_closed_phantom()
    {
        var (engine, platform, _, _) = CreateEngine();
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(4242, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        platform.ObservationOutcome = MotionOutcome.NotFound;
        platform.LifetimeClosed = true;
        engine.NotifyLifecycleChanged();
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        var phantom = Assert.Single(engine.Phantoms.Active);
        Assert.Equal(PhantomKind.Closed, phantom.Kind);
        Assert.Equal("fixture.exe", phantom.ExecutablePath);
        await engine.DisposeAsync();
    }

    [Fact]
    public async Task Enter_activation_restores_a_minimized_phantom_and_never_relaunches()
    {
        var (engine, platform, activation, _) = CreateEngine();
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(4242, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        platform.State = SavedWindowState.Minimized;
        engine.NotifyLifecycleChanged();
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        var phantom = Assert.Single(engine.Phantoms.Active);
        Assert.True(await engine.ActivatePhantomAsync(phantom.Id, TestContext.Current.CancellationToken));
        Assert.Equal(PhantomKind.Minimized, Assert.Single(activation.Restored));
        Assert.Empty(activation.Relaunched);
        Assert.Empty(engine.Phantoms.Active);
        await engine.DisposeAsync();
    }

    [Fact]
    public async Task Enter_activation_relaunches_a_closed_phantom_and_never_restores()
    {
        var (engine, platform, activation, _) = CreateEngine();
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(4242, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        platform.ObservationOutcome = MotionOutcome.NotFound;
        platform.LifetimeClosed = true;
        engine.NotifyLifecycleChanged();
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        var phantom = Assert.Single(engine.Phantoms.Active);
        Assert.True(await engine.ActivatePhantomAsync(phantom.Id, TestContext.Current.CancellationToken));
        Assert.Equal(PhantomKind.Closed, Assert.Single(activation.Relaunched));
        Assert.Empty(activation.Restored);
        Assert.Empty(engine.Phantoms.Active);
        await engine.DisposeAsync();
    }

    [Fact]
    public async Task Dismissal_removes_the_phantom_without_activating_anything()
    {
        var (engine, platform, activation, _) = CreateEngine();
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(4242, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        platform.State = SavedWindowState.Minimized;
        engine.NotifyLifecycleChanged();
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        var phantom = Assert.Single(engine.Phantoms.Active);
        engine.DismissPhantom(phantom.Id);
        Assert.Empty(engine.Phantoms.Active);
        Assert.Empty(activation.Restored);
        Assert.Empty(activation.Relaunched);
        await engine.DisposeAsync();
    }

    [Fact]
    public async Task Re_minimizing_after_dismissal_creates_a_fresh_phantom()
    {
        var (engine, platform, _, _) = CreateEngine();
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(4242, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        platform.State = SavedWindowState.Minimized;
        engine.NotifyLifecycleChanged();
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Single(engine.Phantoms.Active);
        engine.DismissPhantom(Assert.Single(engine.Phantoms.Active).Id);
        Assert.Empty(engine.Phantoms.Active);
        // Restore the window, then minimize again: a new phantom must appear.
        platform.State = SavedWindowState.Normal;
        engine.NotifyLifecycleChanged();
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        platform.State = SavedWindowState.Minimized;
        engine.NotifyLifecycleChanged();
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Single(engine.Phantoms.Active);
        await engine.DisposeAsync();
    }

    [Fact]
    public async Task Restoring_a_minimized_window_removes_its_phantom()
    {
        var (engine, platform, _, _) = CreateEngine();
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(4242, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        platform.State = SavedWindowState.Minimized;
        engine.NotifyLifecycleChanged();
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Single(engine.Phantoms.Active);
        platform.State = SavedWindowState.Normal;
        engine.NotifyLifecycleChanged();
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Empty(engine.Phantoms.Active);
        await engine.DisposeAsync();
    }
}