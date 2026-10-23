using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace InfiniteDesktopComposer.WindowProbes;

/// <summary>Only handles directly created by this harness, or its isolated browser process, can be mutated.</summary>
internal sealed class OwnedFixture : IDisposable
{
    private readonly DateTime processStart;
    private readonly string executablePath;
    private readonly string token;
    private readonly Window? wpf;
    private readonly Process? browser;
    private bool disposed;

    private OwnedFixture(string kind, nint handle, string token, Window? wpf = null, Process? browser = null)
    {
        Kind = kind; Handle = handle; this.token = token; this.wpf = wpf; this.browser = browser;
        Native.GetWindowThreadProcessId(handle, out var pid);
        ProcessId = checked((int)pid);
        using var process = Process.GetProcessById(ProcessId);
        processStart = process.StartTime.ToUniversalTime();
        executablePath = process.MainModule?.FileName ?? throw new InvalidOperationException("Cannot validate fixture executable.");
        EnsureIdentity();
    }

    public string Kind { get; }
    public nint Handle { get; }
    public int ProcessId { get; }

    public void EnsureIdentity()
    {
        if (disposed || !Native.IsWindow(Handle)) throw new InvalidOperationException("Probe fixture no longer exists.");
        Native.GetWindowThreadProcessId(Handle, out var pid);
        if (pid != ProcessId) throw new InvalidOperationException("Fixture owning PID changed; mutation refused.");
        using var process = Process.GetProcessById(ProcessId);
        if (process.StartTime.ToUniversalTime() != processStart ||
            !string.Equals(process.MainModule?.FileName, executablePath, StringComparison.OrdinalIgnoreCase) ||
            !Native.Title(Handle).Contains(token, StringComparison.Ordinal))
            throw new InvalidOperationException("Fixture identity changed; mutation refused.");
    }

    public static OwnedFixture Win32(string token)
    {
        var handle = Native.CreateWindowExW(0, "STATIC", $"IDC Native Probe {token}", 0x00CF0000, 90, 110, 520, 320, 0, 0, Native.GetModuleHandleW(null), 0);
        if (handle == 0) throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
        Native.ShowWindow(handle, 4); // show without activating
        try { return new("Win32", handle, token); }
        catch { Native.DestroyWindow(handle); throw; }
    }

    public static OwnedFixture Wpf(string token)
    {
        var window = new Window
        {
            Title = $"IDC WPF Probe {token}", Width = 520, Height = 320, Left = 100, Top = 120,
            ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Content = new TextBlock { Text = "Infinite Desktop Composer\nИзолированное тестовое окно WPF", FontSize = 24, Margin = new Thickness(24) }
        };
        window.Show();
        try { return new("WPF", new WindowInteropHelper(window).Handle, token, wpf: window); }
        catch { window.Close(); throw; }
    }

    public static async Task<OwnedFixture> Chromium(string executable, string workspace, string token)
    {
        executable = Path.GetFullPath(executable);
        if (!File.Exists(executable)) throw new FileNotFoundException("Chromium executable does not exist.", executable);
        var profile = Path.Combine(workspace, "profile-" + token);
        Directory.CreateDirectory(profile);
        var htmlPath = Path.Combine(workspace, "fixture-" + token + ".html");
        await File.WriteAllTextAsync(htmlPath, $"<!doctype html><meta charset='utf-8'><title>IDC Chromium Probe {token}</title><body style='font:24px Segoe UI;padding:40px;background:#e8eef7'><h1>Chromium probe</h1><p>{token}</p><p>Изолированный профиль, только локальная страница.</p></body>");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        start.ArgumentList.Add("--user-data-dir=" + profile);
        start.ArgumentList.Add("--no-first-run");
        start.ArgumentList.Add("--no-default-browser-check");
        start.ArgumentList.Add("--disable-background-mode");
        start.ArgumentList.Add("--window-size=520,360");
        start.ArgumentList.Add("--app=" + new Uri(htmlPath).AbsoluteUri);
        var process = Process.Start(start) ?? throw new InvalidOperationException("Chromium did not start.");
        var started = Stopwatch.StartNew();
        try
        {
            while (started.Elapsed < TimeSpan.FromSeconds(20))
            {
                process.Refresh();
                if (process.HasExited) throw new InvalidOperationException("Isolated browser process exited before HWND verification; no external window will be selected.");
                nint handle = 0;
                Native.EnumProc callback = (candidate, _) =>
                {
                    Native.GetWindowThreadProcessId(candidate, out var pid);
                    if (pid == process.Id && Native.Title(candidate).Contains(token, StringComparison.Ordinal)) { handle = candidate; return false; }
                    return true;
                };
                Native.EnumWindows(callback, 0);
                GC.KeepAlive(callback);
                if (handle != 0)
                {
                    if (!string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Browser executable identity mismatch.");
                    return new("Chromium", handle, token, browser: process);
                }
                await Task.Delay(60);
            }
            throw new TimeoutException("Dedicated Chromium HWND did not appear.");
        }
        catch
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true); // only the process directly launched above
            process.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        try
        {
            EnsureIdentity();
            if (wpf is not null) wpf.Close();
            else if (browser is not null) Native.PostMessageW(Handle, 0x0010, 0, 0);
            else Native.DestroyWindow(Handle);
        }
        catch (InvalidOperationException) { /* A changed identity must never be touched during cleanup. */ }
        finally
        {
            disposed = true;
            // Cleanup of our directly launched process must still run if HWND inspection throws.
            if (browser is not null)
            {
                try { if (!browser.WaitForExit(2500) && browser.StartTime.ToUniversalTime() == processStart) browser.Kill(entireProcessTree: true); }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
                finally { browser.Dispose(); }
            }
        }
    }
}
