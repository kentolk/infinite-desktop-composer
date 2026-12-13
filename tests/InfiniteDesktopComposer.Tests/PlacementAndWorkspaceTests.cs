using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class PlacementAndWorkspaceTests
{
    private static readonly WorkspaceIdentity First = new(Guid.Parse("10000000-0000-0000-0000-000000000001"), "First");
    private static readonly WorkspaceIdentity Second = new(Guid.Parse("10000000-0000-0000-0000-000000000002"), "Second");
    private static readonly CameraState Camera = new(new VirtualPoint(0, 0), 1);
    private static readonly VirtualRect Bounds = new(new VirtualPoint(100, 200), new VirtualSize(800, 600));
    private static WindowPlacement Window(Guid? id = null, WorkspaceIdentity? workspace = null) =>
        new(id ?? Guid.NewGuid(), (workspace ?? First).Id, new WindowMatchRule("editor"), Bounds);

    [Fact]
    public void Pinning_one_of_two_same_process_windows_does_not_pin_the_other()
    {
        var selected = Window();
        var other = Window();
        var session = new WorkspaceSession(First, Camera, [selected, other]);
        var pin = new PinState(new ScreenPoint(-120, 50), "display-opaque-id");

        var updated = session.WithWindow(selected.Pin(pin));

        Assert.Equal(pin, updated.Windows.Single(w => w.Id == selected.Id).PinState);
        Assert.Null(updated.Windows.Single(w => w.Id == other.Id).PinState);
        Assert.Null(session.Windows.Single(w => w.Id == selected.Id).PinState);
    }

    [Fact]
    public void Workspace_layout_camera_and_pins_are_independent()
    {
        var firstWindow = Window().Pin(new PinState(new ScreenPoint(10, 20)));
        var secondWindow = Window(workspace: Second);
        var firstSession = new WorkspaceSession(First, Camera, [firstWindow]);
        var secondSession = new WorkspaceSession(Second, new CameraState(new VirtualPoint(-500, 20), 0.5), [secondWindow]);

        var movedCamera = firstSession.WithCamera(new CameraState(new VirtualPoint(1_000_000, 800), 0.75));

        Assert.Equal(Bounds, movedCamera.Windows[0].Bounds);
        Assert.Equal(new ScreenPoint(10, 20), movedCamera.Windows[0].PinState!.Position);
        Assert.Equal(-500, secondSession.Camera.Fallback.Position.X);
        Assert.Null(secondSession.Windows[0].PinState);
        Assert.Equal(0, firstSession.Camera.Fallback.Position.X);
    }

    [Fact]
    public void Transfer_preserves_identity_geometry_and_preferences_but_clears_pin()
    {
        var original = Window().Pin(new PinState(new ScreenPoint(20, 30))).WithAutoLaunch(false);

        var transferred = original.TransferTo(Second);

        Assert.Equal(original.Id, transferred.Id);
        Assert.Equal(Second.Id, transferred.WorkspaceId);
        Assert.Equal(Bounds, transferred.Bounds);
        Assert.False(transferred.AutoLaunch);
        Assert.Null(transferred.PinState);
        Assert.NotNull(original.PinState);
        Assert.Same(original, original.TransferTo(First));
    }

    [Fact]
    public void Unpin_uses_the_explicitly_calculated_world_position_and_preserves_size()
    {
        var pinned = Window().Pin(new PinState(new ScreenPoint(40, 50)));

        var unpinned = pinned.Unpin(new VirtualPoint(-99_000, 120_000));

        Assert.Null(unpinned.PinState);
        Assert.Equal(new VirtualPoint(-99_000, 120_000), unpinned.Bounds.Position);
        Assert.Equal(new VirtualSize(800, 600), unpinned.Bounds.Size);
    }

    [Fact]
    public void Session_rejects_duplicate_and_foreign_windows()
    {
        var own = Window();
        Assert.Throws<ArgumentException>(() => new WorkspaceSession(First, Camera, [own, own]));
        Assert.Throws<ArgumentException>(() => new WorkspaceSession(First, Camera, [Window(workspace: Second)]));
        var session = new WorkspaceSession(First, Camera, [own]);
        Assert.Throws<ArgumentException>(() => session.WithWindow(own.TransferTo(Second)));
        Assert.Throws<KeyNotFoundException>(() => session.WithWindow(Window()));
    }

    [Fact]
    public void Session_owns_a_defensive_readonly_snapshot()
    {
        var window = Window();
        var input = new List<WindowPlacement> { window };
        var session = new WorkspaceSession(First, Camera, input);

        input.Clear();

        Assert.Single(session.Windows);
        Assert.Throws<NotSupportedException>(() => ((IList<WindowPlacement>)session.Windows).Clear());
    }

    [Fact]
    public void Overview_edits_preserve_source_and_prior_draft_snapshots()
    {
        var window = Window();
        var session = new WorkspaceSession(First, Camera, [window]);
        var draft = new OverviewDraft(session);
        var editedBounds = new VirtualRect(new VirtualPoint(-900, 500), new VirtualSize(300, 200));

        var edited = draft.WithWindowBounds(window.Id, editedBounds)
            .WithCamera(new CameraState(new VirtualPoint(500, 600), 0.25));

        Assert.Equal(Bounds, session.Windows[0].Bounds);
        Assert.Equal(Bounds, draft.Layout.Windows[0].Bounds);
        Assert.Equal(editedBounds, edited.Layout.Windows[0].Bounds);
        Assert.Equal(1, session.Camera.Fallback.Zoom);
        Assert.Equal(1, draft.Layout.Camera.Fallback.Zoom);
        Assert.Equal(0.25, edited.Layout.Camera.Fallback.Zoom);
        Assert.Same(session, edited.Source);
    }

    [Fact]
    public void Saved_window_state_and_composer_mode_reject_undefined_enum_values()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WindowPlacement(Guid.NewGuid(), First.Id,
            new WindowMatchRule("editor"), Bounds, (SavedWindowState)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WorkspaceSession(First, Camera, [], (ComposerMode)99));
    }

    [Fact]
    public void Empty_identity_null_windows_and_missing_draft_window_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => new WorkspaceIdentity(Guid.Empty, "First"));
        Assert.Throws<ArgumentException>(() => new WorkspaceIdentity(Guid.NewGuid(), " "));
        Assert.Throws<ArgumentException>(() => new WindowPlacement(Guid.Empty, First.Id, new WindowMatchRule("editor"), Bounds));
        Assert.Throws<ArgumentException>(() => new WindowPlacement(Guid.NewGuid(), Guid.Empty, new WindowMatchRule("editor"), Bounds));
        Assert.Throws<ArgumentException>(() => new WorkspaceSession(First, Camera, [null!]));
        Assert.Throws<KeyNotFoundException>(() => new OverviewDraft(new WorkspaceSession(First, Camera, []))
            .WithWindowBounds(Guid.NewGuid(), Bounds));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Pin_screen_coordinates_are_finite_physical_pixels(double invalid)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScreenPoint(invalid, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScreenPoint(0, invalid));
    }

    [Fact]
    public void Cloning_a_value_cannot_mutate_the_original_valid_state()
    {
        var original = Window().Pin(new PinState(new ScreenPoint(-20, 10)));
        var clone = original with { };
        var moved = clone.Move(new VirtualRect(new VirtualPoint(500, 500), Bounds.Size));

        Assert.Equal(Bounds, original.Bounds);
        Assert.Equal(new VirtualPoint(500, 500), moved.Bounds.Position);
        Assert.NotNull(original.PinState);
    }
}
