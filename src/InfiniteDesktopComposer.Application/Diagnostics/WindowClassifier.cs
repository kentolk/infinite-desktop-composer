namespace InfiniteDesktopComposer.Application.Diagnostics;

public static class WindowClassifier
{
    private const long ChildStyle = 0x40000000;
    private const long DisabledStyle = 0x08000000;
    private const long DialogModalFrameStyle = 0x00000001;
    private const long ToolWindowStyle = 0x00000080;
    private const long NoActivateStyle = 0x08000000;

    public static WindowDecision Classify(WindowFacts facts, DiagnosticOptions options)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(options);

        var reasons = new List<WindowExclusionReason>();
        if (facts.ProcessId == options.OwnProcessId) reasons.Add(WindowExclusionReason.OwnProcess);
        if (facts.IsSystemWindow || IsShellClass(facts.ClassName)) reasons.Add(WindowExclusionReason.System);
        if (!facts.IsVisible) reasons.Add(WindowExclusionReason.Hidden);
        if (facts.IsCloaked == true) reasons.Add(WindowExclusionReason.Cloaked);
        if (facts.IsCloaked is null) reasons.Add(WindowExclusionReason.UnknownCloaking);
        if (facts.OwnerHandle != nint.Zero || facts.ClassName == "#32770"
            || (facts.ExtendedStyle & DialogModalFrameStyle) != 0)
            reasons.Add(WindowExclusionReason.OwnedOrDialog);
        if ((facts.ExtendedStyle & ToolWindowStyle) != 0) reasons.Add(WindowExclusionReason.ToolWindow);
        if ((facts.ExtendedStyle & NoActivateStyle) != 0) reasons.Add(WindowExclusionReason.NoActivate);
        if (!facts.IsEnabled || (facts.Style & DisabledStyle) != 0) reasons.Add(WindowExclusionReason.Disabled);
        if ((facts.Style & ChildStyle) != 0) reasons.Add(WindowExclusionReason.ChildWindow);
        if (facts.ProcessProtection == ProtectionState.Protected || facts.CaptureProtection == ProtectionState.Protected)
            reasons.Add(WindowExclusionReason.Protected);
        if (facts.ProcessProtection is not (ProtectionState.None or ProtectionState.Protected))
            reasons.Add(WindowExclusionReason.UnknownProtection);
        if (facts.Access == WindowAccess.Restricted) reasons.Add(WindowExclusionReason.Restricted);
        if (facts.HasHigherIntegrity == true) reasons.Add(WindowExclusionReason.HigherIntegrity);
        if (facts.HasHigherIntegrity is null) reasons.Add(WindowExclusionReason.UnknownIntegrity);
        if (options.ExcludedProcessNames.Contains(facts.ProcessName, StringComparer.OrdinalIgnoreCase)
            || options.ExcludedClassNames.Contains(facts.ClassName, StringComparer.OrdinalIgnoreCase))
            reasons.Add(WindowExclusionReason.Excluded);
        if (facts.Bounds is not { IsUsable: true }) reasons.Add(WindowExclusionReason.InvalidGeometry);
        if (facts.Handle == nint.Zero || facts.ProcessId <= 0 || string.IsNullOrWhiteSpace(facts.ProcessName)
            || string.IsNullOrWhiteSpace(facts.ClassName)
            || facts.Access is not (WindowAccess.Accessible or WindowAccess.Restricted))
            reasons.Add(WindowExclusionReason.Unavailable);

        // Display-affinity Unknown remains in the raw facts; it alone says nothing about process protection.
        // Minimized/maximized state, monitor overlap and window DPI do not imply movability or restoration.
        return new WindowDecision(reasons.Count == 0, reasons);
    }

    private static bool IsShellClass(string className) => className is "Progman" or "WorkerW"
        or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "#32769";
}
