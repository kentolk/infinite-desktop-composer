# Phase 10 Desktop UI and Release Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox tracking.

**Goal:** Ship approved dark tray-first editor/settings, monitor-anchored fading HUD and portable package.

**Architecture:** Keep phase9 engine/coordinator authority. Extend immutable Application settings/backward-compatible JSON. Separate preferences, editor/theme, HUD and root tray/settings/lifecycle integration.

**Tech Stack:** .NET8/WPF/Win32/SQLite/xUnit; Windows Forms NotifyIcon via WindowsDesktop framework; self-contained win-x64 publish.

**Spec:** docs/superpowers/specs/2026-10-26-phase-10-desktop-ui-design.md plus specification.md and development-roadmap.md. User explicitly approved mock and execution; work continues in-place on codex/phase-10-desktop-ui using established checkout preference.

## Global Constraints

- Domain has no WPF/Win32/SQLite dependencies; Application references Domain only.
- Preserve Alt+MMB, individual pins, normal1:1 camera, monitor anchors, explicit launch permissions, original Recovery and startup confirmation.
- Normal startup tray-only; editor/settings close back to tray, explicit Exit safely restores current windows.
- Palette #11131B/#1B1F2D/#A6ADFF/#E8EBF7; margins4–8DIP, compact readable controls.
- HUD nofocus/nohitbox/AltTab/taskbar; final opacity0+Hide; persistent monitor choice survives fallback.
- Tests never mutate real Run or arbitrary user HWND. Native runners sequential.
- Check/commit/push completed increments to private task branch, verify remote SHA; exclude userdata/bin/obj/artifacts/secrets.

## Review Focus

- Missing/unknown monitor/DPI and hotplug during fade: preserve selection, safe fallback/hide, no focus.
- Settings v1/v2/corrupt/future/save failure/hotkey conflict: retain old data and show actual applied state.
- New exclusions cannot prevent old-window Recovery; discovery remains complete.
- Reopened editor/settings and dirty draft: no stale callbacks/DWM registrations or native motion before Apply.
- Tray startup, pending Recovery and Exit races: app accessible, no premature shutdown/lost obligations.

### Task 1: Settings and runtime policy (settings agent)

Files: Application/Persistence/DesktopPreferences.cs, Control/InertiaSettings.cs, WorkspacePersistenceContracts.cs, codec, controller/commands/InertiaMotion; IAutostartService and Infrastructure.Windows/Desktop/WindowsUserAutostartService; capture-only exclusions and focused tests.

Interfaces: HudPreferences(bool enabled=true,string? monitorId=null,TimeSpan? visibleFor=null,TimeSpan? fadeDuration=null), getters Enabled/MonitorId/VisibleFor/FadeDuration, defaults2s/900ms. InertiaSettings(bool enabled=true,double retentionPerFrame=.92,double stopSpeed=.02), Application.Control. DesktopPreferences(HudPreferences? hud=null,InertiaSettings? inertia=null,IEnumerable<string>? excludedProcessNames=null,IEnumerable<string>? excludedClassNames=null,bool startWithWindows=false,bool startInputOnLaunch=false). WorkspaceUserSettings(existing3args,DesktopPreferences? desktop=null), property Desktop. UpdateInertiaSettings(InertiaSettings Settings) atomically cancels old input. IAutostartService bool IsEnabled/get, void SetEnabled(bool). WindowsWindowMotionPlatform.UpdateUserExclusions(processNames,classNames) checks only new Capture.

- [ ] RED defaults/invalid/immutable collections; v1 read/v2 roundtrip/future/corrupt; default/custom/disabled inertia and stale ticks; exclusion denies new capture but permits original Recovery.
- [ ] Implement typed settings/codec without SQL reset, safe runtime command and capture-only exclusion snapshot.
- [ ] RED isolated registry owned-value/read-no-write/quoted exe/failure tests; implement per-user autostart, never startup mutation.
- [ ] Focused GREEN tests, own review/report; root commits/pushes completed increment.

### Task 2: Editor/theme/workspace panel (editor agent)

Files: App.xaml/new DarkTheme.xaml; OverviewWindow.xaml/.cs/new .Editor.cs and thumbnail color resources; WorkspacePanel.xaml/.cs plus compatible WorkspaceWindow wrapper. No MainWindow files.

Interfaces: append DesktopTopology? topology=null to OverviewWindow ctor; events ManageWindowsRequested/SettingsRequested and PinChangeRequested with WindowPinRequest(Guid WindowId,bool Pinned). Add and pin changes enabled only clean draft; root cancels editor, executes existing Normal engine command, reopens. WorkspacePanel forwards existing8smoke helpers and explicit disposal; Unloaded is not final disposal. Wrapper preserves existing static ParseArguments and all internal smoke methods; all settings copies retain Desktop.

- [ ] Pin meaningful bounds-edit/read-only/view-only/empty-monitor regressions before behavior change, preserve existing overview/session smoke.
- [ ] Implement compact dark resources and remove light overrides; sidebar search/select, finite numeric bounds64x48 min, explicit clean-draft pin/unpin, monitors transformed through source camera, interactive minimap outside DWM overlay (click/drag navigates local view only).
- [ ] Extract workspace content properly with async lifetime/profile arguments intact; wrap dense toolbar for Settings host.
- [ ] Build, coordinate old smoke/visual evidence with root, report invariants; root commits/pushes.

### Task 3: HUD (HUD agent)

Files: Application/Hud/HudPlacement.cs+tests; Diagnostics/HudWindow.xaml/.cs and HudSmokeProbe.cs. No shared root/theme/prefs files.

Interfaces: HudWindow(Func<DesktopTopology> topology), Configure(HudPreferences), ShowStatus(string), RefreshPlacement(), Dispose(). Pure placement uses persistent match→primary/first, known DPI,300x40DIP bottomcenter8DIP; no stored-choice mutation. HudSmokeProbe.RunAsync(Func<DesktopTopology>) returns evidence for root smoke.

- [ ] RED negatives/gaps/DPI/fallback/clamp/no-monitor placement; implement.
- [ ] Owned layered nonactivating clickthrough HWND, transparent hit test, coalesced DPI/display/workarea refresh.
- [ ] Generation-safe repeated show/configure/fade1→0+Hide, disabled/disposed cannot resurrect.
- [ ] Owned native smoke styles/foreground/midfade/finalhidden/repeat/disabled, coordinated with root; report and root commit/push.

### Task 4: Tray/settings/picker integration (root)

Files: MainWindow.Desktop.cs/Settings.cs/Picker.cs as needed; SettingsWindow.xaml/.cs; WindowPickerWindow.xaml/.cs; App/HostOptions, MainWindow lifecycle/control/session, Diagnostics csproj. Diagnostic host remains on-demand.

- [ ] RED tray-only startup/close-to-tray versus Exit, desktop CLI/isolation evidence.
- [ ] Create NotifyIcon before fallible persistence initialization; single-instance windows/actions/failure status/Recovery when storage blocked. Exit closes editors, stops input, flushes sessions, recovers engine, disposes storage/HUD/tray once; hidden lifetime host stays accessible after all visible windows close.
- [ ] Settings input/hotkey/inertia/HUD monitor+fade preview/exclusions/workspaces/autostart/diagnostics. Preserve disconnected saved monitor choice as labelled selectable entry and retain Desktop in legacy settings reconstructions. Show registry/hotkey apply failure distinctly.
- [ ] Picker eligible-window scan/stable selection/clear refusal; clean editor→Normal→ManageNew→reopen. Never alter draft native windows prematurely.
- [ ] Apply controller/capture/catalog prefs without filtering runtime inventory; input starts only explicit choice, startup keeps old Recovery gate.
- [ ] Wire sparse meaningful HUD statuses and cached placement topology, no per-frame DPI probes.
- [ ] Desktop smoke own fixtures/isolated SQLite: editor/settings/tray/HUD/workspaces/Recovery/cleanup; retain old6smoke. Build/test, root commit/push.

### Task 5: Release/review/delivery (root)

Files: scripts/Publish-Portable.ps1, Diagnostics/Verify-DesktopSmoke.ps1, docs/phase-10-status.md, README/spec/roadmap and app icon if needed.

- [ ] Publish self-contained win-x64 folder+ZIP under ignored artifacts/phase10; packaged smoke uses isolated data/owned fixture and validates native SQLite.
- [ ] Validate compact dark contrast, keyboard/Esc, tray-only startup, monitor/DPI placement, migration and safe exit.
- [ ] Standard Release build/test and old/new smokes serial native; exact failures/hardware limits, no skip/false-green.
- [ ] Fresh whole-change review on most-capable model; reproduce/fix material findings with focused tests in one final fix wave.
- [ ] Update docs/ledger/checklist, staged audit, commit/push private task branch, exact remote SHA and portable delivery link.
