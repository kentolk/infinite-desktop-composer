using InfiniteDesktopComposer.Application.Diagnostics;

namespace InfiniteDesktopComposer.Tests;

public sealed class DiagnosticsTests
{
    private static readonly DiagnosticOptions Options = new(99);

    private static WindowFacts OrdinaryWindow() => new((nint)123, 42, "explorer", "Documents", "CabinetWClass")
    {
        Bounds = new(-1920, -200, -920, 600),
        IsVisible = true,
        IsCloaked = false,
        Access = WindowAccess.Accessible,
        ProcessProtection = ProtectionState.None,
        CaptureProtection = ProtectionState.None,
        HasHigherIntegrity = false
    };

    [Fact]
    public void Normal_explorer_is_only_a_candidate_and_unknown_capture_affinity_does_not_imply_process_protection()
    {
        var facts = OrdinaryWindow() with { CaptureProtection = ProtectionState.Unknown };
        var decision = WindowClassifier.Classify(facts, Options);

        Assert.True(decision.IsCandidate);
        Assert.Empty(decision.Reasons);
        Assert.Equal(ProtectionState.Unknown, facts.CaptureProtection);
    }

    [Theory]
    [InlineData(WindowExclusionReason.OwnProcess)]
    [InlineData(WindowExclusionReason.System)]
    [InlineData(WindowExclusionReason.Hidden)]
    [InlineData(WindowExclusionReason.Cloaked)]
    [InlineData(WindowExclusionReason.UnknownCloaking)]
    [InlineData(WindowExclusionReason.OwnedOrDialog)]
    [InlineData(WindowExclusionReason.ToolWindow)]
    [InlineData(WindowExclusionReason.NoActivate)]
    [InlineData(WindowExclusionReason.Disabled)]
    [InlineData(WindowExclusionReason.ChildWindow)]
    [InlineData(WindowExclusionReason.Protected)]
    [InlineData(WindowExclusionReason.UnknownProtection)]
    [InlineData(WindowExclusionReason.Restricted)]
    [InlineData(WindowExclusionReason.HigherIntegrity)]
    [InlineData(WindowExclusionReason.UnknownIntegrity)]
    [InlineData(WindowExclusionReason.Excluded)]
    [InlineData(WindowExclusionReason.InvalidGeometry)]
    [InlineData(WindowExclusionReason.Unavailable)]
    public void Each_independent_exclusion_prevents_candidacy(WindowExclusionReason reason)
    {
        var ordinary = OrdinaryWindow();
        var facts = reason switch
        {
            WindowExclusionReason.OwnProcess => ordinary with { ProcessId = 99 },
            WindowExclusionReason.System => ordinary with { IsSystemWindow = true },
            WindowExclusionReason.Hidden => ordinary with { IsVisible = false },
            WindowExclusionReason.Cloaked => ordinary with { IsCloaked = true },
            WindowExclusionReason.UnknownCloaking => ordinary with { IsCloaked = null },
            WindowExclusionReason.OwnedOrDialog => ordinary with { OwnerHandle = (nint)456 },
            WindowExclusionReason.ToolWindow => ordinary with { ExtendedStyle = 0x80 },
            WindowExclusionReason.NoActivate => ordinary with { ExtendedStyle = 0x08000000 },
            WindowExclusionReason.Disabled => ordinary with { IsEnabled = false },
            WindowExclusionReason.ChildWindow => ordinary with { Style = 0x40000000 },
            WindowExclusionReason.Protected => ordinary with { ProcessProtection = ProtectionState.Protected },
            WindowExclusionReason.UnknownProtection => ordinary with { ProcessProtection = ProtectionState.Unknown },
            WindowExclusionReason.Restricted => ordinary with { Access = WindowAccess.Restricted },
            WindowExclusionReason.HigherIntegrity => ordinary with { HasHigherIntegrity = true },
            WindowExclusionReason.UnknownIntegrity => ordinary with { HasHigherIntegrity = null },
            WindowExclusionReason.InvalidGeometry => ordinary with { Bounds = new(5, 5, 5, 9) },
            WindowExclusionReason.Unavailable => ordinary with { Access = WindowAccess.Unavailable },
            _ => ordinary
        };
        var options = reason == WindowExclusionReason.Excluded
            ? new DiagnosticOptions(99, ["EXPLORER"])
            : Options;

        var decision = WindowClassifier.Classify(facts, options);

        Assert.False(decision.IsCandidate);
        Assert.Equal([reason], decision.Reasons);
    }

    [Theory]
    [InlineData("Progman")]
    [InlineData("WorkerW")]
    [InlineData("Shell_TrayWnd")]
    [InlineData("Shell_SecondaryTrayWnd")]
    [InlineData("#32769")]
    public void Shell_classes_are_excluded_without_excluding_every_explorer_window(string className)
    {
        var decision = WindowClassifier.Classify(OrdinaryWindow() with { ClassName = className }, Options);

        Assert.False(decision.IsCandidate);
        Assert.Contains(WindowExclusionReason.System, decision.Reasons);
    }

    [Fact]
    public void Dialog_class_and_modal_frame_and_disabled_style_are_independent_exclusions()
    {
        Assert.Equal([WindowExclusionReason.OwnedOrDialog],
            WindowClassifier.Classify(OrdinaryWindow() with { ClassName = "#32770" }, Options).Reasons);
        Assert.Equal([WindowExclusionReason.OwnedOrDialog],
            WindowClassifier.Classify(OrdinaryWindow() with { ExtendedStyle = 1 }, Options).Reasons);
        Assert.Equal([WindowExclusionReason.Disabled],
            WindowClassifier.Classify(OrdinaryWindow() with { Style = 0x08000000 }, Options).Reasons);
    }

    [Fact]
    public void All_rejection_reasons_survive_a_scan_with_multiple_failures()
    {
        var facts = OrdinaryWindow() with
        {
            IsVisible = false,
            IsCloaked = null,
            Access = WindowAccess.Unavailable,
            ProcessProtection = ProtectionState.Unknown,
            HasHigherIntegrity = null,
            Bounds = null
        };

        var decision = WindowClassifier.Classify(facts, Options);

        Assert.False(decision.IsCandidate);
        Assert.Equal(6, decision.Reasons.Count);
        Assert.Contains(WindowExclusionReason.Hidden, decision.Reasons);
        Assert.Contains(WindowExclusionReason.UnknownCloaking, decision.Reasons);
        Assert.Contains(WindowExclusionReason.UnknownProtection, decision.Reasons);
        Assert.Contains(WindowExclusionReason.UnknownIntegrity, decision.Reasons);
        Assert.Contains(WindowExclusionReason.InvalidGeometry, decision.Reasons);
        Assert.Contains(WindowExclusionReason.Unavailable, decision.Reasons);
    }

    [Fact]
    public void Incomplete_raw_observations_remain_representable_and_fail_closed()
    {
        var facts = new WindowFacts(nint.Zero, 0, "", "", "");
        var decision = WindowClassifier.Classify(facts, Options);

        Assert.False(decision.IsCandidate);
        Assert.Contains(WindowExclusionReason.Unavailable, decision.Reasons);
        Assert.Contains(WindowExclusionReason.UnknownProtection, decision.Reasons);
        Assert.Contains(WindowExclusionReason.UnknownCloaking, decision.Reasons);
        Assert.Contains(WindowExclusionReason.UnknownIntegrity, decision.Reasons);
    }

    [Fact]
    public void Missing_live_identity_and_unrecognized_native_states_cannot_become_candidates()
    {
        WindowFacts[] incomplete =
        [
            OrdinaryWindow() with { Handle = nint.Zero },
            OrdinaryWindow() with { ProcessId = 0 },
            OrdinaryWindow() with { ProcessName = " " },
            OrdinaryWindow() with { ClassName = "" },
            OrdinaryWindow() with { Access = (WindowAccess)999 },
            OrdinaryWindow() with { ProcessProtection = (ProtectionState)999 }
        ];

        Assert.All(incomplete, facts => Assert.False(WindowClassifier.Classify(facts, Options).IsCandidate));
    }

    [Fact]
    public void Capture_protection_excludes_even_when_process_protection_is_none()
    {
        var decision = WindowClassifier.Classify(
            OrdinaryWindow() with { CaptureProtection = ProtectionState.Protected }, Options);

        Assert.False(decision.IsCandidate);
        Assert.Equal([WindowExclusionReason.Protected], decision.Reasons);
    }

    [Fact]
    public void Explicit_class_exclusion_is_case_insensitive()
    {
        var decision = WindowClassifier.Classify(OrdinaryWindow(), new(99, excludedClassNames: ["cabinetwclass"]));

        Assert.False(decision.IsCandidate);
        Assert.Equal([WindowExclusionReason.Excluded], decision.Reasons);
    }

    [Fact]
    public void Minimized_observation_preserves_native_rect_frame_and_dpi_without_restoration()
    {
        var facts = OrdinaryWindow() with
        {
            IsMinimized = true,
            Bounds = new(-32000, -32000, -31000, -31200),
            FrameBounds = new(-31990, -31990, -31010, -31210),
            Dpi = 144
        };
        var decision = WindowClassifier.Classify(facts, Options);

        Assert.True(decision.IsCandidate);
        Assert.True(facts.IsMinimized);
        Assert.Equal(new(-32000, -32000, -31000, -31200), facts.Bounds);
        Assert.Equal(new(-31990, -31990, -31010, -31210), facts.FrameBounds);
        Assert.Equal(144u, facts.Dpi);
    }

    [Fact]
    public void Raw_pixel_geometry_supports_negative_coordinates_and_extents_larger_than_int32()
    {
        var rect = new PixelRect(int.MinValue, -200, int.MaxValue, 600);

        Assert.True(rect.IsUsable);
        Assert.Equal(4294967295L, rect.Width);
        Assert.Equal(800L, rect.Height);
        Assert.False(new PixelRect(1, 1, 0, 2).IsUsable);
        Assert.False(new PixelRect(1, 1, 2, 1).IsUsable);
    }

    [Fact]
    public void Pixel_intersection_requires_positive_overlap_and_usable_rectangles()
    {
        var leftMonitor = new PixelRect(-1920, -200, 0, 880);

        Assert.True(leftMonitor.Intersects(new(-1, -1, 100, 100)));
        Assert.False(leftMonitor.Intersects(new(0, -200, 1920, 880)));
        Assert.False(leftMonitor.Intersects(new(-1920, 880, 0, 1960)));
        Assert.False(leftMonitor.Intersects(new(-1800, 0, -1800, 100)));
        Assert.False(new PixelRect(0, 0, -10, 10).Intersects(leftMonitor));
    }

    [Fact]
    public void Options_take_a_defensive_readonly_copy_of_exclusions()
    {
        var processNames = new List<string> { "editor" };
        var classNames = new List<string> { "Utility" };
        var options = new DiagnosticOptions(99, processNames, classNames);
        processNames.Clear();
        classNames.Clear();

        Assert.Equal(["editor"], options.ExcludedProcessNames);
        Assert.Equal(["Utility"], options.ExcludedClassNames);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)options.ExcludedProcessNames).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)options.ExcludedClassNames).Clear());
    }

    [Fact]
    public void Decisions_and_scan_results_own_immutable_snapshots()
    {
        var reasons = new List<WindowExclusionReason> { WindowExclusionReason.Hidden };
        var decision = new WindowDecision(false, reasons);
        reasons.Clear();
        var windows = new List<WindowDiagnostic> { new(OrdinaryWindow(), decision) };
        var monitors = new List<MonitorDiagnostic> { new((nint)1, "DISPLAY1", new(-1920, 0, 0, 1080), new(-1920, 0, 0, 1040), false) };
        var failures = new List<ProbeFailure> { new((nint)123, "GetWindowRect", 5, "Access denied") };
        var result = new WindowScanResult(windows, monitors, failures);
        windows.Clear();
        monitors.Clear();
        failures.Clear();

        Assert.Equal([WindowExclusionReason.Hidden], decision.Reasons);
        Assert.Single(result.Windows);
        Assert.Single(result.Monitors);
        Assert.Single(result.Failures);
        Assert.Null(result.Monitors[0].PersistentDeviceId);
        Assert.Throws<NotSupportedException>(() => ((IList<WindowExclusionReason>)decision.Reasons).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<WindowDiagnostic>)result.Windows).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<MonitorDiagnostic>)result.Monitors).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<ProbeFailure>)result.Failures).Clear());
    }
}
