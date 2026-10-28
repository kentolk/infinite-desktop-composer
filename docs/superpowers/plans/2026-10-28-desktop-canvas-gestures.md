# Desktop Canvas Gestures Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans. Steps use checkbox tracking.

**Goal:** Plain desktop MMB pan and desktop-wheel fullscreen zoom with safe return at100%.

**Architecture:** Keep engine/pins/Recovery authority. Extend input classification and add a readonly fullscreen presentation of existing admitted Overview; commit only normal camera navigation through the engine.

**Tech Stack:** .NET8/WPF/Win32/DWM/xUnit/SQLite, existing portable script.

**Spec:** docs/superpowers/specs/2026-10-28-desktop-canvas-gestures-design.md. User explicitly requested pan and confirmed desktop-wheel overview/100% behavior. Existing in-place checkout preference retained; branch codex/desktop-canvas-gestures.

## Global Constraints

- Domain independent of WPF/Win32/SQLite; Application references Domain only.
- Preserve normal1:1 native geometry, individual pins, Recovery, monitor return and launch permissions.
- No hook-time WPF/native movement/file IO. Owned native tests only, serialized by root.
- Input opt-in; ordinary app MMB/wheel and modified wheel pass through.
- Check/commit/push completed increments, verify remote SHA; exclude artifacts/data/secrets/bin/obj.

## Review Focus

- Spoofed desktop classes/Explorer File Explorer/taskbar must not count as desktop.
- Own matching Up after cancellation/Alt release and no stealing a late existing MMB sequence.
- Queued wheel/async entry cannot reopen after Recovery/Exit or race an editor.
- Negative virtual origin/mixed DPI, cursor anchor and pinned geometry survive zoom.
- Camera return is rejected after a newer gesture/workspace/Recovery; cancel never commits navigation.

### Task1: Input routes and desktop hit test

Files: Application/Input/InputContracts.cs; Infrastructure.Windows/Input/WindowsGlobalInputSource.cs/InputNativeMethods.cs/new WindowsDesktopSurfaceHitTest.cs; core InputTests and native GlobalInputProbeTests/new classification tests.

Interfaces: immutable `DesktopWheelInput(ScreenPoint Pointer,int Delta)` in Application.Input; public source ctor `(IComposerCommandSink sink, Func<DesktopWheelInput,bool>? tryDesktopWheel=null)`. An internal classifier seam is allowed for own native tests. Router HandlePointer appends optional `bool isDesktopSurface=false`; `CanUseDesktopWheel` means enabled, neutral, no active/held gesture.

- [ ] RED plain desktop pan continues across app surface; ordinary app MMB unchanged, modifier/Up/neutral/disable cases; desktop wheel acceptance/refusal and spoofed identities.
- [ ] Implement bounded shell identity hit test only at Down/wheel, desktop-origin pan flag, optional wheel callback outside command controller; WPF pending work belongs to root.
- [ ] Focused core GREEN; root coordinates native verification and commits/pushes.

### Task2: Fullscreen readonly desktop Overview

Files: OverviewWindow.xaml/.cs/new .Desktop.cs and Application/Overview/DesktopOverviewGeometry.cs plus core geometry tests. No MainWindow/engine/input edits.

Interfaces: append optional `DesktopOverviewOptions? desktop=null` to ctor; internal record options `(PixelRect Bounds, CameraState SourceCamera, ScreenPoint Pointer, int WheelDelta)`. `IsDesktopNavigation`, `ApplyDesktopWheel(ScreenPoint,int)`, event `DesktopViewAccepted EventHandler<CameraState>` (global normal target Zoom1). Reuse existing NavigateWindowRequested for double-click card.

- [ ] RED cursor anchor, negative virtual origin, clamped2–100%, normal camera roundtrip, readonly pins.
- [ ] Present full physical virtual bounds without editor chrome, seed source camera (notFit); wheel and MMB pan local view, no card editing;100% emits accepted target once, Esc cancels. Pin previews remain screen-fixed. Topology/DPI change cancels; dispose thumbnails.
- [ ] Build/core GREEN; root extends owned smoke and visual inspection, commits/pushes.

### Task3: Engine canvas camera navigation

Files: ComposerCommands.cs/ComposerController.cs; WindowManagementEngine.Navigation.cs; core controller/engine navigation tests.

Interfaces: `NavigateCanvasCamera(long ExpectedVersion, Guid WorkspaceId, CameraState TargetCamera)`; `Task<MotionResult> NavigateCanvasAsync(Guid workspaceId, CameraState target, CancellationToken cancellationToken=default)` with Guid.Empty result WindowId. ModeNormal/zoom1 only; engine cancels old input, mutation/epoch/revision guards, uses normal state-driven movement, no direct geometry edits.

- [ ] RED unpinned native projection camera-only/pins unchanged, stale workspace/version/new input/Recovery/nonfinite rejected.
- [ ] Implement equivalent to existing navigation barrier without target-window requirement; preserve existing NavigateToAsync behavior.
- [ ] Core GREEN and report; root coordinates owned smoke and commits/pushes.

### Task4: Host integration and delivery

Files: new MainWindow.DesktopZoom.cs; MainWindow.Control.cs/Overview.cs/Picker.cs/DesktopSmoke.cs as necessary; Verify-DesktopSmoke.ps1; README/spec/status, portable artifact.

- [ ] Coalesce wheel bounded on input callback; Dispatcher entry gated by ready/input/mode/lifetime; open via BeginOverviewAsync then DesktopOverviewOptions. Keep editor/zoom single owner, stale requests cannot reopen.
- [ ] At100% close/cancel view then engine NavigateCanvasAsync on same workspace; double-click reuses navigation, Exit/Recovery/settings/editor transitions safe.
- [ ] Update user-facing gesture hints and explicit owned smoke for zoom/100%/Esc/pins/unchanged sizes/DWM cleanup.
- [ ] Release build/fulltest, old/new smoke serial, focused review; publish current self-contained ZIP with packaged smoke; audit/commit/push/remote SHA and report exact evidence/limits.
