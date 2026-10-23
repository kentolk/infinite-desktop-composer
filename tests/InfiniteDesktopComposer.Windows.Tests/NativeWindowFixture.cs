using System.ComponentModel;
using System.Runtime.InteropServices;

namespace InfiniteDesktopComposer.Windows.Tests;

/// <summary>Owns only HWNDs created by its dedicated thread; no user HWND is ever modified.</summary>
internal sealed class NativeWindowFixture : IDisposable
{
    internal const string Title = "Infinite Desktop Composer native integration fixture";
    private const uint StopMessage = 0x8001;
    private readonly Thread thread;
    private readonly ManualResetEventSlim ready = new();
    private readonly List<nint> handles = [];
    private readonly WindowProcedure procedure;
    private Exception? initializationError;
    private uint threadId;
    private bool disposed;

    public NativeWindowFixture()
    {
        procedure = WindowProc;
        thread = new Thread(Run) { IsBackground = true, Name = "IDC native test fixture" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!ready.Wait(TimeSpan.FromSeconds(15)))
            throw new TimeoutException("Native fixture did not initialize.");
        if (initializationError is not null)
        {
            Dispose();
            throw new InvalidOperationException("Could not create native fixture.", initializationError);
        }
    }

    public string ClassName { get; } = $"IDC.Test.{Guid.NewGuid():N}";
    public IReadOnlyList<nint> Handles => handles;
    public nint Normal { get; private set; }
    public nint Owned { get; private set; }
    public nint Tool { get; private set; }
    public nint Hidden { get; private set; }
    public nint Disabled { get; private set; }
    public nint NoActivate { get; private set; }
    public nint CaptureProtected { get; private set; }

    private void Run()
    {
        threadId = GetCurrentThreadId();
        var previousDpi = SetThreadDpiAwarenessContext(-4); // Per-monitor v2, only this fixture thread.
        var module = GetModuleHandleW(null);
        var windowClass = new WindowClass
        {
            Size = (uint)Marshal.SizeOf<WindowClass>(), Procedure = procedure,
            Instance = module, ClassName = ClassName,
        };
        ushort atom = 0;
        try
        {
            atom = RegisterClassExW(ref windowClass);
            if (atom == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            Normal = Create(0, 0, visible: true);
            Owned = Create(0, Normal, visible: true);
            Tool = Create(0x80, 0, visible: true);
            Hidden = Create(0, 0, visible: false);
            Disabled = Create(0, 0, visible: true, disabled: true);
            NoActivate = Create(0x08000000, 0, visible: true);
            CaptureProtected = Create(0, 0, visible: true);
            if (!SetWindowDisplayAffinity(CaptureProtected, 0x11))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            ready.Set();
            while (true)
            {
                var result = GetMessageW(out var message, 0, 0, 0);
                if (result == -1) throw new Win32Exception(Marshal.GetLastPInvokeError());
                if (result == 0 || message.Id == StopMessage) break;
                TranslateMessage(ref message);
                DispatchMessageW(ref message);
            }
        }
        catch (Exception exception)
        {
            initializationError = exception;
            ready.Set();
        }
        finally
        {
            // Reverse order destroys the owned window before its owner.
            for (var index = handles.Count - 1; index >= 0; index--)
            {
                var candidate = handles[index];
                if (IsWindow(candidate) && GetWindowThreadProcessId(candidate, out var pid) == threadId
                    && pid == (uint)Environment.ProcessId)
                    DestroyWindow(candidate);
            }
            if (atom != 0) UnregisterClassW(ClassName, module);
            if (previousDpi != 0) SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    private nint Create(uint extendedStyle, nint owner, bool visible, bool disabled = false)
    {
        var handle = CreateWindowExW(extendedStyle, ClassName, Title,
            0x00CF0000u | (disabled ? 0x08000000u : 0), 80, 90, 360, 220, owner, 0, GetModuleHandleW(null), 0);
        if (handle == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        handles.Add(handle);
        if (visible) ShowWindow(handle, 4); // SW_SHOWNOACTIVATE, fixture-owned HWND only.
        return handle;
    }

    private static nint WindowProc(nint window, uint message, nuint wParam, nint lParam) =>
        DefWindowProcW(window, message, wParam, lParam);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (thread.IsAlive)
        {
            if (!PostThreadMessageW(threadId, StopMessage, 0, 0))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            if (!thread.Join(TimeSpan.FromSeconds(15)))
                throw new TimeoutException("Native fixture thread did not stop.");
        }
        ready.Dispose();
        GC.KeepAlive(procedure);
    }

    private delegate nint WindowProcedure(nint window, uint message, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Size, Style;
        public WindowProcedure Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WindowClass windowClass);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClassW(string className, nint instance);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? name);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint extendedStyle, string className, string title,
        uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint DefWindowProcW(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetMessageW(out Message message, nint window, uint minimum, uint maximum);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint DispatchMessageW(ref Message message);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessageW(uint thread, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetThreadDpiAwarenessContext(nint context);
}
