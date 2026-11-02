using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Input;

[Flags]
public enum InputModifiers { None = 0, Alt = 1, Control = 2, Shift = 4, Windows = 8 }

public sealed record EmergencyHotkey
{
    public EmergencyHotkey(InputModifiers modifiers, uint virtualKey)
    {
        if ((modifiers & ~(InputModifiers.Alt | InputModifiers.Control | InputModifiers.Shift | InputModifiers.Windows)) != 0
            || (modifiers & (InputModifiers.Alt | InputModifiers.Control)) == 0)
            throw new ArgumentOutOfRangeException(nameof(modifiers));
        if (virtualKey is 0 or > 255 or 0x7B) throw new ArgumentOutOfRangeException(nameof(virtualKey));
        Modifiers = modifiers;
        VirtualKey = virtualKey;
    }

    public InputModifiers Modifiers { get; }
    public uint VirtualKey { get; }
    public static EmergencyHotkey Default { get; } = new(InputModifiers.Control | InputModifiers.Alt | InputModifiers.Shift, 0x52);
}

public sealed record GlobalInputOptions(EmergencyHotkey EmergencyHotkey);
public sealed record DesktopWheelInput(ScreenPoint Pointer, int Delta);
public sealed record InputStartResult(bool Started, int? NativeError = null, string? Message = null);

public interface IGlobalInputSource : IAsyncDisposable
{
    bool IsRunning { get; }
    Task<InputStartResult> StartAsync(GlobalInputOptions options, CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}

public enum PointerInputKind { Move, MiddleDown, MiddleUp, Other }

/// <summary>Used only on its input owner's thread. Button ownership outlives command cancellation.</summary>
public sealed class PointerGestureRouter(IComposerCommandSink sink)
{
    private int pressed;
    private bool middleDown, waitingForNeutral, enabled, desktopOrigin;
    private Guid? activeGesture;
    public bool OwnsMiddleSequence { get; private set; }
    public bool CanUseDesktopWheel => enabled && !waitingForNeutral && pressed == 0 && !middleDown && activeGesture is null;

    public void Initialize(IReadOnlyCollection<uint> pressedModifierKeys, bool middleInitiallyDown)
    {
        ArgumentNullException.ThrowIfNull(pressedModifierKeys);
        pressed = 0;
        foreach (var key in pressedModifierKeys) pressed |= ModifierBit(key);
        middleDown = middleInitiallyDown;
        waitingForNeutral = pressed != 0 || middleDown;
        enabled = true;
        OwnsMiddleSequence = false;
        activeGesture = null;
        desktopOrigin = false;
    }

    public void HandleKey(uint virtualKey, bool isDown)
    {
        var bit = ModifierBit(virtualKey);
        if (bit != 0)
        {
            pressed = isDown ? pressed | bit : pressed & ~bit;
            if (activeGesture is not null && !desktopOrigin && (pressed & 3) == 0) Cancel(InputCancelReason.ModifierReleased);
            else if (activeGesture is not null && (pressed & ~3) != 0) Cancel(InputCancelReason.AdditionalModifier);
            ObserveNeutral();
        }
        else if (virtualKey == 0x1B && isDown) Cancel(InputCancelReason.Escape);
    }

    public bool HandlePointer(PointerInputKind kind, ScreenPoint point, double? timestampMilliseconds = null, bool isDesktopSurface = false)
    {
        ArgumentNullException.ThrowIfNull(point);
        switch (kind)
        {
            case PointerInputKind.MiddleDown:
                if (middleDown) return OwnsMiddleSequence;
                middleDown = true;
                if (!enabled || waitingForNeutral || (!isDesktopSurface && (pressed & 3) == 0) || (pressed & ~3) != 0) return false;
                var gesture = Guid.NewGuid();
                if (!sink.TryPost(new BeginPan(gesture, point, timestampMilliseconds))) return false;
                activeGesture = gesture;
                desktopOrigin = isDesktopSurface;
                OwnsMiddleSequence = true;
                return true;
            case PointerInputKind.MiddleUp:
                middleDown = false;
                var owned = OwnsMiddleSequence;
                OwnsMiddleSequence = false;
                if (activeGesture is { } ending && !sink.TryPost(new EndPan(ending, point, timestampMilliseconds)))
                    sink.RequestCancel(InputCancelReason.QueueOverflow);
                activeGesture = null;
                ObserveNeutral();
                return owned;
            case PointerInputKind.Move:
                if (activeGesture is { } moving) sink.TryPost(new MovePan(moving, point, timestampMilliseconds));
                return false;
            default: return false;
        }
    }

    public void Cancel(InputCancelReason reason)
    {
        activeGesture = null;
        sink.RequestCancel(reason);
    }

    public void Recovery()
    {
        activeGesture = null;
        sink.RequestRecovery();
    }

    public void Disable()
    {
        enabled = false;
        Cancel(InputCancelReason.InputDisabled);
    }

    private void ObserveNeutral()
    {
        if (pressed == 0 && !middleDown) waitingForNeutral = false;
    }

    private static int ModifierBit(uint key) => key switch
    {
        0x12 or 0xA4 => 1, 0xA5 => 2,
        0x11 or 0xA2 => 4, 0xA3 => 8,
        0x10 or 0xA0 => 16, 0xA1 => 32,
        0x5B => 64, 0x5C => 128,
        _ => 0,
    };
}
