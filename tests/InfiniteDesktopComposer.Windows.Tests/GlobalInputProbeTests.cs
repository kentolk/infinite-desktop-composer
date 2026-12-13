using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Input;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Infrastructure.Windows.Input;

namespace InfiniteDesktopComposer.Windows.Tests;

[Collection("Global input")]
public sealed class GlobalInputProbeTests(ITestOutputHelper output)
{
    [Fact]
    public void ActivationHandoffWithoutOptInDoesNotInspectOrPublishWindow()
    {
        var request = new OwnedInputActivationRequest(123, DateTime.UtcNow, "0x456", "class", "title", Guid.NewGuid());
        Assert.False(OwnedInputActivationHandoff.TryWait(null, request,
            () => throw new InvalidOperationException("Must not inspect without opt-in."),
            () => throw new InvalidOperationException("Must not inspect without opt-in."), CancellationToken.None));
    }

    [Fact]
    public void ActivationHandoffPublishesExactIdentityAndCleansOnlyItsRequest()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"IDC.InputActivation.{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var unrelated = Path.Combine(directory, "unrelated.ready.json");
        File.WriteAllText(unrelated, "keep");
        try
        {
            var request = new OwnedInputActivationRequest(123, DateTime.UtcNow, "0x456", "unique-class", "unique-title", Guid.NewGuid());
            Assert.True(OwnedInputActivationHandoff.TryWait(directory, request, () => true, () =>
            {
                var path = Path.Combine(directory, $"owned-input-{request.Token:N}.ready.json");
                using var json = JsonDocument.Parse(File.ReadAllText(path));
                var identity = json.RootElement;
                Assert.Equal(request.ProcessId, identity.GetProperty("ProcessId").GetInt32());
                Assert.Equal(request.ProcessStartTimeUtc, identity.GetProperty("ProcessStartTimeUtc").GetDateTime());
                Assert.Equal(request.WindowHandle, identity.GetProperty("WindowHandle").GetString());
                Assert.Equal(request.WindowClass, identity.GetProperty("WindowClass").GetString());
                Assert.Equal(request.WindowTitle, identity.GetProperty("WindowTitle").GetString());
                Assert.Equal(request.Token, identity.GetProperty("Token").GetGuid());
                Assert.InRange(identity.GetProperty("ExpiresAtUtc").GetDateTime(), DateTime.UtcNow, DateTime.UtcNow.AddSeconds(61));
                return true;
            }, CancellationToken.None));
            Assert.Equal([unrelated], Directory.GetFiles(directory));
        }
        finally
        {
            File.Delete(unrelated);
            Directory.Delete(directory);
        }
    }

    [Fact]
    public void ActivationHandoffTimesOutAndRejectsChangedOwnershipWithoutAcceptingForeground()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"IDC.InputActivation.{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var request = new OwnedInputActivationRequest(123, DateTime.UtcNow, "0x456", "class", "title", Guid.NewGuid());
            Assert.False(OwnedInputActivationHandoff.TryWait(directory, request, () => true,
                () => throw new InvalidOperationException("Expired handoff must reject before foreground acceptance."),
                CancellationToken.None, TimeSpan.Zero));
            Assert.Empty(Directory.GetFiles(directory));
            var ownershipChecks = 0;
            Assert.False(OwnedInputActivationHandoff.TryWait(directory, request, () => ++ownershipChecks == 1,
                () => throw new InvalidOperationException("Changed ownership must reject before foreground acceptance."),
                CancellationToken.None));
            Assert.Empty(Directory.GetFiles(directory));
        }
        finally { Directory.Delete(directory); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StopDrainsClaimedUpOrFailsOpenAfterBoundedTimeout(bool releaseDuringDrain)
    {
        using var fixture = new ProbeWindow();
        using var controller = new ComposerController(new(new(new(Guid.NewGuid(), "Drain probe"), new CameraState(new(0, 0), 1), [])));
        await using var pump = new ComposerCommandPump(controller);
        var sink = new ProbeSink(pump);
        await using var source = new WindowsGlobalInputSource(sink);
        Assert.True((await source.StartAsync(new GlobalInputOptions(EmergencyHotkey.Default), TestContext.Current.CancellationToken)).Started);
        try
        {
            fixture.InjectBatch([ProbeWindow.Move(200, 170), ProbeWindow.Key(0xA4, false), ProbeWindow.Mouse(0x20)]);
            await WaitUntil(() => controller.Snapshot.Mode == ComposerMode.Panning);
            var token = controller.OperationToken;
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var stop = source.StopAsync(TestContext.Current.CancellationToken);
            if (releaseDuringDrain)
            {
                fixture.InjectBatch([ProbeWindow.Mouse(0x40), ProbeWindow.Key(0xA4, true)]);
                await stop.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Assert.Equal(0, fixture.ForwardedUps);
            }
            else
            {
                await stop.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Assert.InRange(elapsed.ElapsedMilliseconds, 200, 2500);
                fixture.InjectBatch([ProbeWindow.Mouse(0x40), ProbeWindow.Key(0xA4, true)]);
                await WaitUntil(() => fixture.ForwardedUps == 1);
            }
            await WaitUntil(() => controller.Snapshot.Mode == ComposerMode.Normal);
            Assert.True(token.IsCancellationRequested);
            Assert.False(source.IsRunning);
            Assert.Equal(0, fixture.ForwardedDowns);
            output.WriteLine($"Claimed-Up drain: releaseDuringDrain={releaseDuringDrain}, stopElapsedMs={elapsed.ElapsedMilliseconds}, forwardedDown/Up={fixture.ForwardedDowns}/{fixture.ForwardedUps}.");
        }
        finally { fixture.ReleaseOwnInputAndRestoreCursor(); }
    }

    [Fact]
    public void RejectedOwnedForegroundAfterStartupCleansUpFixtureThreadWindowAndHook()
    {
        Assert.Throws<InvalidOperationException>(() => new ProbeWindow(forceForegroundRejection: true));
        Assert.Equal(0, ProbeWindow.ActiveOwnerThreads);
    }

    [Fact]
    public async Task OwnedForegroundSendInputPansAndPassesOrdinaryAndCtrlAltMiddleToNextHook()
    {
        using var fixture = new ProbeWindow();
        using var controller = new ComposerController(new(new(new(Guid.NewGuid(), "Owned input probe"), new CameraState(new(100, 200), 1), [])));
        await using var pump = new ComposerCommandPump(controller);
        var sink = new ProbeSink(pump);
        await using var source = new WindowsGlobalInputSource(sink);
        Assert.True((await source.StartAsync(new GlobalInputOptions(EmergencyHotkey.Default), TestContext.Current.CancellationToken)).Started);
        try
        {
            // Check ordinary delivery before Alt can place DefWindowProc in native menu mode.
            fixture.InjectBatch([ProbeWindow.Move(200, 170), ProbeWindow.Mouse(0x20), ProbeWindow.Mouse(0x40)]);
            await WaitUntil(() => fixture.MiddleUps == 1);
            Assert.Equal(1, fixture.MiddleDowns);
            Assert.Equal(1, fixture.ForwardedDowns);
            Assert.Equal(1, fixture.ForwardedUps);

            // Time=0 permits Windows to assign different times while delivering one SendInput batch.
            // This scenario explicitly represents equal capture times and must remain a non-fling.
            var batchedCaptureTime = unchecked((uint)Environment.TickCount64);
            if (batchedCaptureTime == 0) batchedCaptureTime = 1;
            var gestureInputs = new[] {
                ProbeWindow.Move(200, 170), ProbeWindow.Key(0xA4, false), ProbeWindow.Mouse(0x20),
                ProbeWindow.Move(225, 185), ProbeWindow.Mouse(0x40), ProbeWindow.Key(0xA4, true) };
            for (var index = 0; index < gestureInputs.Length; index++)
                if (gestureInputs[index].Type == 0) gestureInputs[index].Data.Mouse.Time = batchedCaptureTime;
            fixture.InjectBatch(gestureInputs);
            await WaitUntil(() => sink.Commands.Any(command => command is EndPan));
            // The unclaimed Alt release reaches the owner after the gesture's mouse input.
            // A sent Flush message alone can overtake queued hardware messages.
            await WaitUntil(() => fixture.AltReleases == 1);
            Assert.Equal(1, fixture.MiddleDowns);
            Assert.Equal(1, fixture.MiddleUps);
            Assert.Equal(1, fixture.ForwardedDowns);
            Assert.Equal(1, fixture.ForwardedUps);
            var begin = Assert.IsType<BeginPan>(sink.Commands.First());
            var end = Assert.IsType<EndPan>(sink.Commands.Last());
            output.WriteLine($"Batched native captures: begin={begin.TimestampMilliseconds}; moves={string.Join(",", sink.Commands.OfType<MovePan>().Select(command => command.TimestampMilliseconds))}; end={end.TimestampMilliseconds}.");
            Assert.Equal(begin.GestureId, end.GestureId);
            Assert.Equal(begin.TimestampMilliseconds, end.TimestampMilliseconds);
            Assert.All(sink.Commands.OfType<MovePan>(), move => Assert.Equal(begin.TimestampMilliseconds, move.TimestampMilliseconds));
            // Read actual physical hook coordinates; Windows absolute normalization may round by a pixel.
            Assert.InRange(end.Pointer.X - begin.Pointer.X, 24, 26);
            Assert.InRange(end.Pointer.Y - begin.Pointer.Y, 14, 16);
            await WaitUntil(() => controller.Snapshot.Mode == ComposerMode.Normal
                && controller.Snapshot.Session.Camera.Fallback.Position.X < 100);
            Assert.Equal(new VirtualPoint(100 - (end.Pointer.X - begin.Pointer.X),
                200 - (end.Pointer.Y - begin.Pointer.Y)), controller.Snapshot.Session.Camera.Fallback.Position);

            fixture.InjectBatch([ProbeWindow.Key(0xA2, false), ProbeWindow.Key(0xA4, false),
                ProbeWindow.Mouse(0x20), ProbeWindow.Mouse(0x40), ProbeWindow.Key(0xA4, true), ProbeWindow.Key(0xA2, true)]);
            await WaitUntil(() => fixture.ForwardedUps == 2);
            Assert.Equal(2, fixture.ForwardedDowns);
            Assert.Single(sink.Commands.OfType<BeginPan>());
            Assert.Single(sink.Commands.OfType<EndPan>());
            fixture.InjectBatch([ProbeWindow.Key(0xA2, false), ProbeWindow.Key(0xA4, false), ProbeWindow.Key(0xA0, false),
                ProbeWindow.Key(0x52, false), ProbeWindow.Key(0x52, true), ProbeWindow.Key(0xA0, true), ProbeWindow.Key(0xA4, true), ProbeWindow.Key(0xA2, true)]);
            await WaitUntil(() => sink.Recoveries == 1 && controller.Snapshot.Mode == ComposerMode.Recovery);
            output.WriteLine($"Injected route: camera={controller.Snapshot.Session.Camera.Fallback.Position}; own target ordinary MMB Down/Up=1/1; ordinary+CtrlAlt forwarded Down/Up={fixture.ForwardedDowns}/{fixture.ForwardedUps}; target combined Down/Up={fixture.MiddleDowns}/{fixture.MiddleUps}. CtrlAlt target delivery depends on downstream handlers and is not claimed.");
            output.WriteLine($"Injected Ctrl+Alt+Shift+R recovery callbacks={sink.Recoveries}; controller mode={controller.Snapshot.Mode}.");
        }
        finally { fixture.ReleaseOwnInputAndRestoreCursor(); }
        await source.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task OwnedForegroundPacedDragStartsAutomaticInertiaAndEscapeStopsIt()
    {
        using var fixture = new ProbeWindow();
        using var controller = new ComposerController(new(new(new(Guid.NewGuid(), "Paced inertia input probe"), new CameraState(new(100, 200), 1), [])));
        await using var pump = new ComposerCommandPump(controller);
        var sink = new ProbeSink(pump);
        await using var source = new WindowsGlobalInputSource(sink);
        Assert.True((await source.StartAsync(new GlobalInputOptions(EmergencyHotkey.Default), TestContext.Current.CancellationToken)).Started);
        try
        {
            fixture.InjectBatch([ProbeWindow.Move(200, 170), ProbeWindow.Key(0xA4, false), ProbeWindow.Mouse(0x20)]);
            await WaitUntil(() => controller.Snapshot.Mode == ComposerMode.Panning);
            await Task.Delay(20, TestContext.Current.CancellationToken);
            fixture.InjectBatch([ProbeWindow.Move(225, 185)]);
            await Task.Delay(20, TestContext.Current.CancellationToken);
            fixture.InjectBatch([ProbeWindow.Move(250, 200)]);
            // Release MMB while Alt is held, then release only this test's Alt.
            fixture.InjectBatch([ProbeWindow.Mouse(0x40), ProbeWindow.Key(0xA4, true)]);
            await WaitUntil(() => sink.Commands.Any(command => command is EndPan)
                && controller.Snapshot.Mode == ComposerMode.Inertia);

            var begin = Assert.Single(sink.Commands.OfType<BeginPan>());
            var end = Assert.Single(sink.Commands.OfType<EndPan>());
            Assert.NotNull(begin.TimestampMilliseconds);
            Assert.NotNull(end.TimestampMilliseconds);
            var capturedDuration = end.TimestampMilliseconds.Value - begin.TimestampMilliseconds.Value;
            Assert.True(capturedDuration >= 8, $"Paced native sample duration was {capturedDuration}ms.");
            Assert.Equal(begin.GestureId, end.GestureId);
            var dragOnly = new VirtualPoint(100 - (end.Pointer.X - begin.Pointer.X), 200 - (end.Pointer.Y - begin.Pointer.Y));
            await WaitUntil(() =>
            {
                var live = controller.Snapshot;
                return live.Mode == ComposerMode.Inertia && live.Session.Camera.Fallback.Position.X < dragOnly.X - 1;
            });
            var continued = controller.Snapshot.Session.Camera.Fallback.Position;
            Assert.True(continued.X < dragOnly.X - 1);
            await WaitUntil(() => fixture.AltReleases == 1);

            fixture.InjectBatch([ProbeWindow.Key(0x1B, false), ProbeWindow.Key(0x1B, true)]);
            await WaitUntil(() => controller.Snapshot.Mode == ComposerMode.Normal
                && controller.Snapshot.LastCancellation == InputCancelReason.Escape);
            var stopped = controller.Snapshot;
            Assert.Null(stopped.OperationId);
            await Task.Delay(80, TestContext.Current.CancellationToken);
            Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
            Assert.Equal(stopped.Session.Camera.Fallback.Position, controller.Snapshot.Session.Camera.Fallback.Position);
            Assert.Equal(0, fixture.ForwardedDowns);
            Assert.Equal(0, fixture.ForwardedUps);

            await source.StopAsync(TestContext.Current.CancellationToken);
            await source.DisposeAsync();
            Assert.False(source.IsRunning);
            await WaitUntil(() => fixture.TestKeysNeutral);
            output.WriteLine($"Paced native input: capturedDurationMs={capturedDuration}; dragOnly={dragOnly}; automaticInertia={continued}; escaped={stopped.Session.Camera.Fallback.Position}; stoppedSource={!source.IsRunning}; testKeysNeutral={fixture.TestKeysNeutral}.");
        }
        finally { fixture.ReleaseOwnInputAndRestoreCursor(); }
    }

    [Fact]
    public async Task OwnedForegroundDesktopClassifierSeamPansWithoutAltAcrossApplicationSurface()
    {
        using var fixture = new ProbeWindow();
        using var controller = new ComposerController(new(new(new(Guid.NewGuid(), "Desktop input probe"), new CameraState(new(100, 200), 1), [])));
        await using var pump = new ComposerCommandPump(controller);
        var sink = new ProbeSink(pump);
        var classificationCalls = 0;
        // Model a desktop/app boundary inside the owned HWND; never inject into the real shell.
        await using var source = new WindowsGlobalInputSource(sink, null,
            pointer => { Interlocked.Increment(ref classificationCalls); return pointer.X < 220; });
        Assert.True((await source.StartAsync(new GlobalInputOptions(EmergencyHotkey.Default), TestContext.Current.CancellationToken)).Started);
        try
        {
            fixture.InjectBatch([ProbeWindow.Move(200, 170), ProbeWindow.Mouse(0x20),
                ProbeWindow.Move(250, 200), ProbeWindow.Mouse(0x40)]);
            await WaitUntil(() => sink.Commands.Any(command => command is EndPan));
            var begin = Assert.Single(sink.Commands.OfType<BeginPan>());
            var end = Assert.Single(sink.Commands.OfType<EndPan>());
            Assert.Equal(begin.GestureId, end.GestureId);
            Assert.InRange(end.Pointer.X - begin.Pointer.X, 49, 51);
            Assert.Equal(1, Volatile.Read(ref classificationCalls)); // Never query on Move/Up.
            Assert.Equal(0, fixture.ForwardedDowns);
            Assert.Equal(0, fixture.ForwardedUps);

            fixture.InjectBatch([ProbeWindow.Mouse(0x20), ProbeWindow.Move(200, 170), ProbeWindow.Mouse(0x40)]);
            await WaitUntil(() => fixture.ForwardedUps == 1);
            Assert.Equal(1, fixture.ForwardedDowns);
            Assert.Single(sink.Commands.OfType<BeginPan>());
            Assert.Equal(2, Volatile.Read(ref classificationCalls));
            output.WriteLine("Owned classifier seam: plain desktop-origin MMB crossed the app boundary and consumed both edges; app-origin MMB crossed the desktop boundary and passed both edges; hit test only on Down.");
        }
        finally { fixture.ReleaseOwnInputAndRestoreCursor(); }
    }

    [Fact]
    public async Task OwnedForegroundWheelSwallowsOnlyAcceptedNeutralDesktopWheel()
    {
        using var fixture = new ProbeWindow();
        using var controller = new ComposerController(new(new(new(Guid.NewGuid(), "Desktop wheel input probe"), new CameraState(new(0, 0), 1), [])));
        await using var pump = new ComposerCommandPump(controller);
        var sink = new ProbeSink(pump);
        var accepted = new ConcurrentQueue<DesktopWheelInput>();
        var offers = 0;
        var classificationCalls = 0;
        await using var source = new WindowsGlobalInputSource(sink, input =>
        {
            Interlocked.Increment(ref offers);
            if (input.Delta != -240) return false;
            accepted.Enqueue(input);
            return true;
        }, pointer => { Interlocked.Increment(ref classificationCalls); return pointer.X < 220; });
        Assert.True((await source.StartAsync(new GlobalInputOptions(EmergencyHotkey.Default), TestContext.Current.CancellationToken)).Started);
        try
        {
            fixture.InjectBatch([ProbeWindow.Move(200, 170), ProbeWindow.Wheel(-240), ProbeWindow.Wheel(120)]);
            await WaitUntil(() => fixture.ForwardedWheels == 1);
            var wheel = Assert.Single(accepted);
            Assert.Equal(-240, wheel.Delta);
            Assert.InRange(wheel.Pointer.X, 199, 201);
            Assert.InRange(wheel.Pointer.Y, 169, 171);
            Assert.Equal(2, Volatile.Read(ref offers));

            fixture.InjectBatch([ProbeWindow.Key(0xA2, false), ProbeWindow.Wheel(-240), ProbeWindow.Key(0xA2, true),
                ProbeWindow.Move(250, 170), ProbeWindow.Wheel(-240)]);
            await WaitUntil(() => fixture.ForwardedWheels == 3);
            Assert.Equal(2, Volatile.Read(ref offers));
            Assert.Equal(3, Volatile.Read(ref classificationCalls)); // Modified wheel never hit-tests.
            Assert.Empty(sink.Commands);
            output.WriteLine("Owned classifier seam wheel: accepted neutral desktop -240 swallowed; refused +120, Ctrl-wheel and app-surface wheel reached the next hook; callback received physical coordinates and signed delta.");
        }
        finally { fixture.ReleaseOwnInputAndRestoreCursor(); }
    }

    [Theory]
    [InlineData("Progman")]
    [InlineData("WorkerW")]
    public void OwnedDesktopClassSpoofIsRejectedByNativeHitTestWithoutInput(string desktopClass)
    {
        using var fixture = new ProbeWindow(windowClassName: desktopClass, readOnlyHitTest: true);
        var point = fixture.AssertOwnHitTestSurface();
        Assert.False(WindowsDesktopSurfaceHitTest.IsDesktopSurface(point));
        output.WriteLine($"Owned native class={desktopClass} at {point} rejected by actual shell PID; WindowFromPoint/root/own PID verified without foreground activation, hooks or SendInput.");
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (!condition() && Environment.TickCount64 < deadline)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(condition(), "Owned native input observation timed out.");
    }

    private sealed class ProbeSink(IComposerCommandSink downstream) : IComposerCommandSink
    {
        private int recoveries;
        public ConcurrentQueue<ComposerCommand> Commands { get; } = new();
        public int Recoveries => Volatile.Read(ref recoveries);
        public bool TryPost(ComposerCommand command) { if (!downstream.TryPost(command)) return false; Commands.Enqueue(command); return true; }
        public void RequestCancel(InputCancelReason reason) => downstream.RequestCancel(reason);
        public void RequestRecovery() { Interlocked.Increment(ref recoveries); downstream.RequestRecovery(); }
    }

    /// <summary>All HWND operations are restricted to this fixture. No unrelated keystrokes retained.</summary>
    private sealed class ProbeWindow : IDisposable
    {
        private const uint Stop = 0x8001, FlushMessage = 0x8002;
        private const nuint Tag = 0x49444333;
        private readonly Thread thread;
        private readonly ManualResetEventSlim ready = new();
        private readonly Procedure procedure;
        private readonly HookProcedure observeMouse;
        private readonly string className = $"IDC.InputProbe.{Guid.NewGuid():N}";
        private readonly Guid activationToken = Guid.NewGuid();
        private readonly string windowTitle;
        private readonly bool forceForegroundRejection;
        private readonly bool readOnlyHitTest;
        private readonly HashSet<ushort> injectedKeysDown = [];
        private bool injectedMiddleDown;
        private int down, up, unrelatedMove, forwardedDown, forwardedUp, forwardedWheels, altReleases, stopRequested;
        private static int activeOwnerThreads;
        private uint threadId;
        private nint window;
        private bool foregroundRequestSucceeded;
        private nint foregroundAfterRequest;
        private Point originalCursor, expectedCursor;
        private bool moved;
        private Exception? error;
        public int MiddleDowns => Volatile.Read(ref down);
        public int MiddleUps => Volatile.Read(ref up);
        public int ForwardedDowns => Volatile.Read(ref forwardedDown);
        public int ForwardedUps => Volatile.Read(ref forwardedUp);
        public int ForwardedWheels => Volatile.Read(ref forwardedWheels);
        public int AltReleases => Volatile.Read(ref altReleases);
        public bool TestKeysNeutral => new[] { 0x04, 0xA4, 0x1B }.All(key => (GetAsyncKeyState(key) & 0x8000) == 0);
        public static int ActiveOwnerThreads => Volatile.Read(ref activeOwnerThreads);

        public ProbeWindow(bool forceForegroundRejection = false, string? windowClassName = null, bool readOnlyHitTest = false)
        {
            this.forceForegroundRejection = forceForegroundRejection;
            this.readOnlyHitTest = readOnlyHitTest;
            if (readOnlyHitTest && forceForegroundRejection)
                throw new ArgumentException("Foreground rejection applies only to an input fixture.", nameof(forceForegroundRejection));
            if (windowClassName is not null) className = windowClassName;
            windowTitle = $"IDC owned input probe {activationToken:N}";
            if (!readOnlyHitTest)
            {
                Assert.True(GetCursorPos(out originalCursor));
                foreach (var key in new[] { 0x04, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C })
                    Assert.True((GetAsyncKeyState(key) & 0x8000) == 0, "Live probe requires neutral modifiers/MMB; no physical user key is released.");
            }
            procedure = WindowProc;
            observeMouse = ObserveMouse;
            thread = new Thread(Run) { IsBackground = true, Name = "IDC owned input probe" };
            thread.SetApartmentState(ApartmentState.STA);
            try
            {
                thread.Start();
                if (!ready.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Owned fixture readiness timed out.");
                if (error is not null) throw new InvalidOperationException("Owned input fixture startup failed.", error);
                if (readOnlyHitTest) { Assert.True(IsOwnWindow()); return; }
                if (forceForegroundRejection)
                    throw new InvalidOperationException("Foreground rejection was requested; input probe is unverified.");
                if (!IsOwnForeground() && !OwnedInputActivationHandoff.TryWait(
                    Environment.GetEnvironmentVariable("IDC_INPUT_ACTIVATION_DIRECTORY"),
                    new(Environment.ProcessId, System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime(),
                        $"0x{window:X}", className, windowTitle, activationToken),
                    IsOwnWindow, IsOwnForeground, TestContext.Current.CancellationToken))
                {
                    var foregroundAtReady = GetForegroundWindow();
                    throw new InvalidOperationException($"Windows did not grant foreground to the owned fixture; input probe is unverified. SetForegroundWindow={foregroundRequestSucceeded}; own=0x{window:X}; afterRequest=0x{foregroundAfterRequest:X}; atReady=0x{foregroundAtReady:X}.");
                }
            }
            catch { StopOwner(); ready.Dispose(); throw; }
        }

        private void Run()
        {
            Interlocked.Increment(ref activeOwnerThreads);
            threadId = GetCurrentThreadId();
            var module = GetModuleHandleW(null);
            nint observer = 0;
            ushort atom = 0;
            try
            {
                var wc = new WindowClass { Size = (uint)Marshal.SizeOf<WindowClass>(), Procedure = procedure, Instance = module, ClassName = className };
                atom = RegisterClassExW(ref wc);
                if (atom == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                window = CreateWindowExW(readOnlyHitTest ? 0x08000000u : 0, className, windowTitle, 0x00CF0000, 100, 100, 400, 260, 0, 0, module, 0);
                if (window == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                ShowWindow(window, readOnlyHitTest || forceForegroundRejection ? 4 : 5);
                if (readOnlyHitTest)
                {
                    // HWND_TOPMOST, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW.
                    if (!SetWindowPos(window, -1, 0, 0, 0, 0, 0x53)) throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
                else if (!forceForegroundRejection) foregroundRequestSucceeded = SetForegroundWindow(window);
                foregroundAfterRequest = GetForegroundWindow();
                if (!readOnlyHitTest)
                {
                    observer = SetWindowsHookExW(14, observeMouse, module, 0);
                    if (observer == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
                ready.Set();
                while (Volatile.Read(ref stopRequested) == 0 && GetMessageW(out var message, 0, 0, 0) > 0 && message.Id != Stop)
                { TranslateMessage(ref message); DispatchMessageW(ref message); }
            }
            catch (Exception exception) { error = exception; ready.Set(); }
            finally
            {
                if (observer != 0) UnhookWindowsHookEx(observer);
                if (window != 0 && IsWindow(window)) DestroyWindow(window);
                if (atom != 0) UnregisterClassW(className, module);
                GC.KeepAlive(procedure); GC.KeepAlive(observeMouse);
                Interlocked.Decrement(ref activeOwnerThreads);
            }
        }

        private nint ObserveMouse(int code, nuint wParam, nint lParam)
        {
            if (code >= 0 && Marshal.PtrToStructure<MouseHookData>(lParam).Extra == Tag)
            {
                if (wParam == 0x207) Interlocked.Increment(ref forwardedDown);
                if (wParam == 0x208) Interlocked.Increment(ref forwardedUp);
                if (wParam == 0x20A) Interlocked.Increment(ref forwardedWheels);
            }
            if (code >= 0 && wParam == 0x200 && Marshal.PtrToStructure<MouseHookData>(lParam).Extra != Tag)
                Interlocked.Exchange(ref unrelatedMove, 1);
            return CallNextHookEx(0, code, wParam, lParam);
        }

        private nint WindowProc(nint handle, uint message, nuint wParam, nint lParam)
        {
            if (message == 0x02) { PostQuitMessage(0); return 0; }
            if (message == 0x207) Interlocked.Increment(ref down);
            if (message == 0x208) Interlocked.Increment(ref up);
            if (message is 0x0101 or 0x0105 && wParam == 0x12) Interlocked.Increment(ref altReleases);
            return DefWindowProcW(handle, message, wParam, lParam);
        }

        public void Flush() => SendMessageW(window, FlushMessage, 0, 0);
        public ScreenPoint AssertOwnHitTestSurface()
        {
            Assert.True(readOnlyHitTest, "Read-only identity proof requires the non-input fixture mode.");
            Assert.True(IsOwnWindow(), "Owned spoof HWND identity changed.");
            Assert.True(GetWindowRect(window, out var bounds));
            Assert.True(bounds.Right > bounds.Left && bounds.Bottom > bounds.Top);
            var point = new Point { X = (bounds.Left + bounds.Right) / 2, Y = (bounds.Top + bounds.Bottom) / 2 };
            // Readiness is signaled before the owning message loop starts; allow its no-activate
            // show/topmost transition to become hit-testable without clicking another window.
            Assert.True(SpinWait.SpinUntil(() => IsOwnWindow() && WindowFromPoint(point) == window, TimeSpan.FromSeconds(5)),
                "Owned no-activate fixture did not become the hit-test surface.");
            var hit = WindowFromPoint(point);
            Assert.Equal(window, hit);
            Assert.Equal(window, GetAncestor(hit, 2));
            Assert.Equal(threadId, GetWindowThreadProcessId(hit, out var ownPid));
            Assert.Equal((uint)Environment.ProcessId, ownPid);
            var shell = GetShellWindow();
            Assert.NotEqual(0, shell);
            Assert.NotEqual(0u, GetWindowThreadProcessId(shell, out var shellPid));
            Assert.NotEqual(ownPid, shellPid);
            return new ScreenPoint(point.X, point.Y);
        }
        private bool IsOwnForeground() => GetForegroundWindow() == window && IsOwnWindow();
        private bool IsOwnWindow()
        {
            if (!IsWindow(window) || GetWindowThreadProcessId(window, out var pid) != threadId || pid != Environment.ProcessId)
                return false;
            // Leave room for one extra character so a longer prefix match cannot pass as exact.
            var actualClass = new StringBuilder(className.Length + 2);
            var actualTitle = new StringBuilder(windowTitle.Length + 2);
            return GetClassNameW(window, actualClass, actualClass.Capacity) == className.Length
                && actualClass.ToString() == className
                && GetWindowTextW(window, actualTitle, actualTitle.Capacity) == windowTitle.Length
                && actualTitle.ToString() == windowTitle;
        }

        public void InjectBatch(Input[] inputs)
        {
            Assert.False(readOnlyHitTest, "Read-only hit-test fixtures cannot inject input.");
            Assert.True(IsOwnForeground(), "Foreground ownership changed; aborting injection.");
            foreach (var input in inputs.Where(input => input.Type == 1 && (input.Data.Key.Flags & 2) == 0))
                Assert.True(injectedKeysDown.Contains(input.Data.Key.Key) || (GetAsyncKeyState(input.Data.Key.Key) & 0x8000) == 0,
                    "User modifier/key is physically held; aborting injection without releasing it.");
            var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
            // Track only the prefix Windows accepted, so finally releases only this test's held input.
            foreach (var input in inputs.Take((int)sent))
            {
                if (input.Type == 1)
                {
                    if ((input.Data.Key.Flags & 2) == 0) injectedKeysDown.Add(input.Data.Key.Key);
                    else injectedKeysDown.Remove(input.Data.Key.Key);
                }
                else
                {
                    if ((input.Data.Mouse.Flags & 0x20) != 0) injectedMiddleDown = true;
                    if ((input.Data.Mouse.Flags & 0x40) != 0) injectedMiddleDown = false;
                    if ((input.Data.Mouse.Flags & 1) != 0) moved = true;
                }
            }
            Assert.Equal((uint)inputs.Length, sent);
            if (moved) { Flush(); Assert.True(GetCursorPos(out expectedCursor)); }
        }

        public void ReleaseOwnInputAndRestoreCursor()
        {
            if (readOnlyHitTest) return;
            var releases = injectedKeysDown.Select(key => Key(key, true)).ToList();
            if (injectedMiddleDown) releases.Insert(0, Mouse(0x40));
            if (releases.Count != 0) SendInput((uint)releases.Count, releases.ToArray(), Marshal.SizeOf<Input>());
            injectedKeysDown.Clear(); injectedMiddleDown = false;
            if (moved && Volatile.Read(ref unrelatedMove) == 0 && GetCursorPos(out var cursor)
                && cursor.X == expectedCursor.X && cursor.Y == expectedCursor.Y)
            {
                var restore = Move(originalCursor.X, originalCursor.Y);
                SendInput(1, [restore], Marshal.SizeOf<Input>());
            }
            moved = false;
        }

        public void Dispose()
        {
            ReleaseOwnInputAndRestoreCursor();
            StopOwner();
            ready.Dispose();
        }

        private void StopOwner()
        {
            Interlocked.Exchange(ref stopRequested, 1);
            if (thread.IsAlive)
            {
                // Window messages also reach the fixture if Alt has entered DefWindowProc's
                // modal menu loop, which may consume custom thread messages without dispatch.
                if (window != 0) PostMessageW(window, 0x10, 0, 0);
                PostThreadMessageW(threadId, Stop, 0, 0);
                Assert.True(thread.Join(TimeSpan.FromSeconds(5)), "Owned probe thread did not stop.");
            }
        }

        public static Input Mouse(uint flags) => new() { Data = new InputUnion { Mouse = new MouseInput { Flags = flags, Extra = Tag } } };
        public static Input Wheel(int delta)
        {
            var input = Mouse(0x800);
            input.Data.Mouse.Data = unchecked((uint)delta);
            return input;
        }
        public static Input Key(ushort key, bool up) => new() { Type = 1, Data = new InputUnion { Key = new KeyboardInput { Key = key, Flags = up ? 2u : 0, Extra = Tag } } };
        public static Input Move(int x, int y)
        {
            var input = Mouse(0xC001); // absolute + virtual-desktop + move
            input.Data.Mouse.X = (int)Math.Round((x - GetSystemMetrics(76)) * 65535.0 / (GetSystemMetrics(78) - 1));
            input.Data.Mouse.Y = (int)Math.Round((y - GetSystemMetrics(77)) * 65535.0 / (GetSystemMetrics(79) - 1));
            return input;
        }

        private delegate nint Procedure(nint window, uint message, nuint wParam, nint lParam);
        private delegate nint HookProcedure(int code, nuint wParam, nint lParam);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct WindowClass
        { public uint Size, Style; public Procedure Procedure; public int ClassExtra, WindowExtra; public nint Instance, Icon, Cursor, Background; public string? Menu; public string ClassName; public nint SmallIcon; }
        [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct Message { public nint Window; public uint Id; public nuint WParam; public nint LParam; public uint Time; public Point Point; public uint Private; }
        [StructLayout(LayoutKind.Sequential)] private struct MouseHookData { public Point Point; public uint Data, Flags, Time; public nuint Extra; }
        [StructLayout(LayoutKind.Sequential)] public struct Input { public uint Type; public InputUnion Data; }
        [StructLayout(LayoutKind.Explicit)] public struct InputUnion { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyboardInput Key; }
        [StructLayout(LayoutKind.Sequential)] public struct MouseInput { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
        [StructLayout(LayoutKind.Sequential)] public struct KeyboardInput { public ushort Key, Scan; public uint Flags, Time; public nuint Extra; }
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetCursorPos(out Point point);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassExW(ref WindowClass windowClass);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterClassW(string className, nint module);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(uint ex, string className, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint module, nint parameter);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(nint window, int command);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(nint window);
        [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
        [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint window, out Rect bounds);
        [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
        [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
        [DllImport("user32.dll")] private static extern nint GetShellWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, StringBuilder className, int maximum);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, StringBuilder title, int maximum);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint window);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
        [DllImport("user32.dll")] private static extern void PostQuitMessage(int exitCode);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);
        [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint window, uint message, nuint wParam, nint lParam);
        [DllImport("user32.dll")] private static extern int GetMessageW(out Message message, nint window, uint minimum, uint maximum);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TranslateMessage(ref Message message);
        [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Message message);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostThreadMessageW(uint thread, uint message, nuint wParam, nint lParam);
        [DllImport("user32.dll")] private static extern nint SendMessageW(nint window, uint message, nuint wParam, nint lParam);
        [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookExW(int id, HookProcedure callback, nint module, uint thread);
        [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nuint wParam, nint lParam);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWindowsHookEx(nint hook);
    }
}
