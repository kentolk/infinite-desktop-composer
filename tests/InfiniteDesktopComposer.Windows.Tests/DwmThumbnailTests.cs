using System.Runtime.InteropServices;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Infrastructure.Windows;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;
using InfiniteDesktopComposer.Infrastructure.Windows.Overview;

namespace InfiniteDesktopComposer.Windows.Tests;

[Collection("Global input")]
public sealed class DwmThumbnailTests
{
    [Fact]
    public void RemovingViewportCropExplicitlyResetsNativeSourceRectangle()
    {
        var destination = new PixelRect(20, 20, 280, 180);
        var clipped = WindowsDwmThumbnail.CreateProperties(destination, new(100, 0, 400, 200), new(600, 400), true);
        Assert.NotEqual(0u, clipped.Flags & 0x2u);
        var reset = WindowsDwmThumbnail.CreateProperties(destination, null, new(600, 400), true);
        Assert.NotEqual(0u, reset.Flags & 0x2u);
        Assert.Equal(0, reset.Source.Left); Assert.Equal(0, reset.Source.Top);
        Assert.Equal(600, reset.Source.Right); Assert.Equal(400, reset.Source.Bottom);
    }

    [Fact]
    public async Task OwnedTopLevelPreviewQueriesUpdatesHidesAndDisposesWithoutReleasingSourceNonce()
    {
        await using var server = await MovementTests.Server.Start();
        var platform = Platform();
        var capture = Capture(platform, server);
        var before = WindowsDwmThumbnail.ActiveRegistrationCount;
        try
        {
            using var destination = new OwnedWindow();
            var foreground = GetForegroundWindow();
            var created = WindowsDwmThumbnail.TryCreate(destination.Handle.ToInt64(), capture.Identity, platform);
            Assert.Equal(ThumbnailStatus.Available, created.Status);
            using var thumbnail = Assert.IsType<WindowsDwmThumbnail>(created.Thumbnail);
            Assert.Equal(before + 1, WindowsDwmThumbnail.ActiveRegistrationCount);
            Assert.True(thumbnail.SourceSize.Width > 0 && thumbnail.SourceSize.Height > 0);
            Assert.True(thumbnail.Update(new(20, 20, 280, 180)).IsAvailable);
            Assert.True(thumbnail.Update(new(20, 20, 280, 180), visible: false).IsAvailable);
            Assert.True(thumbnail.Update(new(20, 20, 280, 180), new(0, 0, thumbnail.SourceSize.Width, thumbnail.SourceSize.Height)).IsAvailable);
            Assert.Equal(foreground, GetForegroundWindow());
            thumbnail.Dispose();
            thumbnail.Dispose();
            Assert.Equal(before, WindowsDwmThumbnail.ActiveRegistrationCount);
            Assert.Equal(ThumbnailStatus.Closed, thumbnail.Update(new(20, 20, 280, 180)).Status);
            Assert.Equal(MotionOutcome.Applied, platform.Observe(capture.Identity).Outcome);
        }
        finally { platform.ReleaseIdentity(capture.Identity); }
        Assert.Equal(before, WindowsDwmThumbnail.ActiveRegistrationCount);
    }

    [Fact]
    public async Task InvalidChildAndForeignDestinationsNeverRegister()
    {
        await using var server = await MovementTests.Server.Start();
        var platform = Platform();
        var capture = Capture(platform, server);
        var before = WindowsDwmThumbnail.ActiveRegistrationCount;
        try
        {
            using var parent = new OwnedWindow();
            using var child = new OwnedWindow(parent.Handle);
            foreach (var handle in new[] { 0L, -12345L, child.Handle.ToInt64(), server.Selections[1].HandleValue })
            {
                var result = WindowsDwmThumbnail.TryCreate(handle, capture.Identity, platform);
                Assert.Equal(ThumbnailStatus.Unavailable, result.Status);
                Assert.Null(result.Thumbnail);
            }
            Assert.Equal(before, WindowsDwmThumbnail.ActiveRegistrationCount);
        }
        finally { platform.ReleaseIdentity(capture.Identity); }
    }

    [Fact]
    public async Task WrongSourceLifetimeIsRejectedBeforeRegistration()
    {
        await using var server = await MovementTests.Server.Start();
        var platform = Platform();
        var capture = Capture(platform, server);
        var before = WindowsDwmThumbnail.ActiveRegistrationCount;
        try
        {
            using var destination = new OwnedWindow();
            var original = capture.Identity;
            var wrong = new NativeWindowIdentity(Guid.NewGuid(), original.HandleValue, original.ProcessId,
                original.ProcessCreationFileTimeUtc, original.ThreadId, original.ExecutablePath, original.ClassName);
            var result = WindowsDwmThumbnail.TryCreate(destination.Handle.ToInt64(), wrong, platform);
            Assert.Equal(ThumbnailStatus.IdentityMismatch, result.Status);
            Assert.Null(result.Thumbnail);
            Assert.Equal(before, WindowsDwmThumbnail.ActiveRegistrationCount);
            Assert.Equal(MotionOutcome.Applied, platform.Observe(original).Outcome);
        }
        finally { platform.ReleaseIdentity(capture.Identity); }
    }

    [Fact]
    public async Task SourceClosureFailsClosedAndUnregisters()
    {
        await using var server = await MovementTests.Server.Start();
        var platform = Platform();
        var capture = Capture(platform, server);
        var before = WindowsDwmThumbnail.ActiveRegistrationCount;
        using var destination = new OwnedWindow();
        var created = WindowsDwmThumbnail.TryCreate(destination.Handle.ToInt64(), capture.Identity, platform);
        Assert.Equal(ThumbnailStatus.Available, created.Status);
        using var thumbnail = Assert.IsType<WindowsDwmThumbnail>(created.Thumbnail);
        Assert.True(PostMessageW((nint)capture.Identity.HandleValue, 0x10, 0, 0));
        Assert.True(server.Process.WaitForExit(5000));
        Assert.False(thumbnail.Update(new(20, 20, 280, 180)).IsAvailable);
        Assert.Equal(before, WindowsDwmThumbnail.ActiveRegistrationCount);
        Assert.Equal(ThumbnailStatus.Closed, thumbnail.Update(new(20, 20, 280, 180)).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedUpdateAlwaysReleasesRegistration(bool destroyDestination)
    {
        await using var server = await MovementTests.Server.Start();
        var platform = Platform();
        var capture = Capture(platform, server);
        var before = WindowsDwmThumbnail.ActiveRegistrationCount;
        try
        {
            using var destination = new OwnedWindow();
            var created = WindowsDwmThumbnail.TryCreate(destination.Handle.ToInt64(), capture.Identity, platform);
            Assert.Equal(ThumbnailStatus.Available, created.Status);
            using var thumbnail = Assert.IsType<WindowsDwmThumbnail>(created.Thumbnail);
            if (destroyDestination) destination.Dispose();
            var rectangle = destroyDestination ? new PixelRect(20, 20, 280, 180) : new PixelRect(20, 20, 20, 180);
            Assert.Equal(ThumbnailStatus.Unavailable, thumbnail.Update(rectangle).Status);
            Assert.Equal(before, WindowsDwmThumbnail.ActiveRegistrationCount);
            Assert.Equal(ThumbnailStatus.Closed, thumbnail.Update(new(20, 20, 280, 180)).Status);
            Assert.Equal(MotionOutcome.Applied, platform.Observe(capture.Identity).Outcome);
        }
        finally { platform.ReleaseIdentity(capture.Identity); }
    }

    [Fact]
    public async Task RepeatedOverviewLifetimesHaveNoActiveRegistrationsAfterExit()
    {
        await using var server = await MovementTests.Server.Start();
        var platform = Platform();
        var capture = Capture(platform, server);
        var before = WindowsDwmThumbnail.ActiveRegistrationCount;
        try
        {
            using var destination = new OwnedWindow();
            for (var attempt = 0; attempt < 12; attempt++)
            {
                var result = WindowsDwmThumbnail.TryCreate(destination.Handle.ToInt64(), capture.Identity, platform);
                Assert.Equal(ThumbnailStatus.Available, result.Status);
                using (var thumbnail = Assert.IsType<WindowsDwmThumbnail>(result.Thumbnail))
                    Assert.True(thumbnail.Update(new(20, 20, 280, 180)).IsAvailable);
                Assert.Equal(before, WindowsDwmThumbnail.ActiveRegistrationCount);
            }
        }
        finally { platform.ReleaseIdentity(capture.Identity); }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void AspectFitUsesPhysicalClientPixelsAtEachDpi(double scale)
    {
        PixelRect Physical(int left, int top, int right, int bottom) => new((int)(left * scale), (int)(top * scale), (int)(right * scale), (int)(bottom * scale));
        Assert.True(DwmThumbnailLayout.TryFitAndClip(Physical(10, 20, 310, 220), Physical(0, 0, 400, 400), new(600, 300), out var destination, out var crop));
        Assert.Equal(Physical(10, 45, 310, 195), destination);
        Assert.Null(crop);
    }

    [Fact]
    public void ViewportClipCropsSourceInsteadOfDistortingThePreview()
    {
        Assert.True(DwmThumbnailLayout.TryFitAndClip(new(-100, 20, 300, 220), new(0, 0, 200, 200), new(800, 400), out var destination, out var crop));
        Assert.Equal(new PixelRect(0, 20, 200, 200), destination);
        Assert.Equal(new PixelRect(200, 0, 600, 360), crop);
    }

    [Fact]
    public void InvalidAndFullyClippedBodiesHaveNoNativeRectangle()
    {
        foreach (var body in new[] { new PixelRect(1, 1, 1, 2), new PixelRect(500, 500, 600, 600) })
            Assert.False(DwmThumbnailLayout.TryFitAndClip(body, new(0, 0, 100, 100), new(100, 100), out _, out _));
        Assert.False(DwmThumbnailLayout.TryFitAndClip(new(0, 0, 100, 100), new(0, 0, 100, 100), new(0, 100), out _, out _));
    }

    private static WindowsWindowMotionPlatform Platform() => new(new DiagnosticOptions(Environment.ProcessId));
    private static CapturedWindow Capture(WindowsWindowMotionPlatform platform, MovementTests.Server server)
    {
        var result = platform.Capture(server.Selections[0]);
        Assert.Equal(MotionOutcome.Applied, result.Outcome);
        return Assert.IsType<CapturedWindow>(result.Window);
    }

    private sealed class OwnedWindow : IDisposable
    {
        public nint Handle { get; private set; }
        public OwnedWindow(nint parent = default)
        {
            Handle = NativeMethods.CreateWindowExW(0, "STATIC", "IDC owned DWM destination", parent == 0 ? 0x00CF0000u : 0x40000000u,
                100, 100, 400, 300, parent, 0, 0, 0);
            Assert.NotEqual(0, Handle);
            if (parent == 0) ShowWindow(Handle, 4); // only this fixture; never activate.
        }
        public void Dispose() { if (Handle != 0) { Assert.True(NativeMethods.DestroyWindow(Handle)); Handle = 0; } }
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
}
