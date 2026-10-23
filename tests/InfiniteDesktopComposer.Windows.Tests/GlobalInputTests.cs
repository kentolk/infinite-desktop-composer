using System.Runtime.InteropServices;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Input;
using InfiniteDesktopComposer.Infrastructure.Windows.Input;

namespace InfiniteDesktopComposer.Windows.Tests;

[CollectionDefinition("Global input", DisableParallelization = true)]
public sealed class GlobalInputCollection;

[Collection("Global input")]
public sealed class GlobalInputTests
{
    [Fact]
    public async Task DefaultOffCanStartStopRestartAndDisposeWithoutLeavingHotkeyRegistered()
    {
        var source = new WindowsGlobalInputSource(new Sink());
        Assert.False(source.IsRunning);
        var options = new GlobalInputOptions(new EmergencyHotkey(InputModifiers.Control | InputModifiers.Alt | InputModifiers.Shift, 0x79));
        for (var count = 0; count < 2; count++)
        {
            var result = await source.StartAsync(options, TestContext.Current.CancellationToken);
            Assert.True(result.Started, $"Native startup failed: {result.NativeError} {result.Message}");
            Assert.True(source.IsRunning);
            Assert.True((await source.StartAsync(options, TestContext.Current.CancellationToken)).Started);
            await source.StopAsync(TestContext.Current.CancellationToken);
            Assert.False(source.IsRunning);
            await source.StopAsync(TestContext.Current.CancellationToken);
            Assert.True(RegisterHotKey(0, 0x4567, 0x4007, 0x79), $"Hotkey leaked: {Marshal.GetLastPInvokeError()}");
            Assert.True(UnregisterHotKey(0, 0x4567));
        }
        await source.DisposeAsync();
        await source.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => source.StartAsync(options, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ConflictReturnsNativeErrorAndPreservesOriginalRegistration()
    {
        using var registration = new HotkeyRegistration();
            await using var source = new WindowsGlobalInputSource(new Sink());
            var result = await source.StartAsync(new GlobalInputOptions(new EmergencyHotkey(InputModifiers.Control | InputModifiers.Alt | InputModifiers.Shift, 0x78)), TestContext.Current.CancellationToken);
            Assert.False(result.Started);
            Assert.Equal(1409, result.NativeError);
            Assert.False(source.IsRunning);
        registration.Dispose();
        Assert.True(registration.ReleasedOriginal);
    }

    [Fact]
    public async Task CancelledStartCannotLeakHooksOrHotkey()
    {
        await using var source = new WindowsGlobalInputSource(new Sink());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.StartAsync(new GlobalInputOptions(EmergencyHotkey.Default), cancellation.Token));
        Assert.False(source.IsRunning);
    }

    [Fact]
    public async Task CancellationAndStopRacingStartupAlwaysReleaseRegistration()
    {
        await using var source = new WindowsGlobalInputSource(new Sink());
        var options = new GlobalInputOptions(new EmergencyHotkey(InputModifiers.Control | InputModifiers.Alt | InputModifiers.Shift, 0x76));
        for (var index = 0; index < 10; index++)
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var startup = source.StartAsync(options, cancellation.Token);
            if ((index & 1) == 0) cancellation.Cancel();
            var stop = source.StopAsync(TestContext.Current.CancellationToken);
            try { await startup; } catch (OperationCanceledException) { Assert.True(cancellation.IsCancellationRequested); }
            await stop;
            Assert.False(source.IsRunning);
            Assert.True(RegisterHotKey(0, 0x4569, 0x4007, 0x76), $"Racing startup leaked hotkey: {Marshal.GetLastPInvokeError()}");
            Assert.True(UnregisterHotKey(0, 0x4569));
        }
    }

    private sealed class Sink : IComposerCommandSink
    {
        public bool TryPost(ComposerCommand command) => true;
        public void RequestCancel(InputCancelReason reason) { }
        public void RequestRecovery() { }
    }

    private sealed class HotkeyRegistration : IDisposable
    {
        private readonly ManualResetEventSlim ready = new(), release = new();
        private readonly Thread thread;
        private int error;
        public bool ReleasedOriginal { get; private set; }
        public HotkeyRegistration()
        {
            thread = new Thread(() =>
            {
                if (!RegisterHotKey(0, 0x4568, 0x4007, 0x78)) error = Marshal.GetLastPInvokeError();
                ready.Set();
                release.Wait();
                if (error == 0) ReleasedOriginal = UnregisterHotKey(0, 0x4568);
            }) { IsBackground = true };
            thread.Start();
            Assert.True(ready.Wait(TimeSpan.FromSeconds(5)));
            Assert.Equal(0, error);
        }
        public void Dispose() { release.Set(); Assert.True(thread.Join(TimeSpan.FromSeconds(5))); }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint window, int id);
}
