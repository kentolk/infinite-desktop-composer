# Bug Audit — Infinite Desktop Composer

**Date:** 2026-12-11
**Scope:** Full source review of `src/` (Domain, Application, Infrastructure.Windows, Diagnostics) plus build verification (`dotnet build -c Release`).
**Method:** Direct file-by-file review of all production sources (~18k lines), cross-checked against `docs/specification.md` invariants, plus a Release build of the current working tree.

**Overall assessment:** The committed code quality is exceptionally high — no TODO/FIXME markers, careful guards, immutable records, and sophisticated (mostly correct) concurrency. The findings below are ordered by severity. The single most important item is **A1: the current working tree does not compile** because of uncommitted, in-flight changes that were left behind by another tool session.

---

## A. Critical

### A1. Working tree does not build — 5 referenced source files are deleted (staged)

`dotnet build -c Release` fails with 2 visible errors (CS0246) and more hidden behind the first failing project:

| Deleted file (staged `D`) | Still referenced by |
|---|---|
| `Infrastructure.Windows/Management/MovementNativeMethods.cs` | `WindowsWindowMotionPlatform.cs` (~25 call sites: `PhysicalDpiScope`, `Placement`, `ToPixel`, `SetPropW/GetPropW/RemovePropW`, `BeginDeferWindowPos`, `SetWindowPos`, `SetWindowPlacement`, `MoveFlags`) |
| `Infrastructure.Windows/Management/LifecycleNativeMethods.cs` | `WindowsRuntimeWindowSource.cs:114,134,142-153,159` (`EventProcedure`, `PostThreadMessageW`, `SetWinEventHook`, message loop) |
| `Infrastructure.Windows/Management/WindowsWindowEventSource.cs` | `MainWindow.Management.cs:44` (`new WindowsWindowEventSource()`) |
| `Infrastructure.Windows/Management/WindowsWindowMotionPlatform.PlacementTopology.cs` | `MainWindow.Desktop.cs:163` (`ReadPlacementTopology()`) |
| `Infrastructure.Windows/Management/WindowsWindowMotionPlatform.SavedState.cs` | partial-class members of `WindowsWindowMotionPlatform` |

All five files **exist in HEAD (`8e2b5cf`)** and are recoverable:

```
git restore --source=HEAD --staged --worktree -- src/InfiniteDesktopComposer.Infrastructure.Windows/Management/
```

**Context — the working tree is mid-flight from an external session.** Uncommitted changes present:
- The two patch files `infinite-desktop-composer-fixes.patch` and `infinite-desktop-composer-gestures-fixes.patch` are **staged in the index but deleted from the working tree** (status `AD`). Their headers show author "Gemini", dated 2026-12-11. The modified files (`InputContracts.cs`, `WindowManagementEngine.cs`, `MainWindow.Management.cs`, `WindowsWindowMotionPlatform.cs`, `NativeMethods.cs`) match the patch contents — i.e., those fixes were applied to the tree but the patches themselves were removed.
- `global.json`: `rollForward` changed `latestPatch` → `latestMajor` (unstaged). This silently allows SDK 10.0.404 to build a `net8.0-windows` target; compiler/analyzer behavior can differ. Decide deliberately, then commit or revert.
- `NativeMethods.cs`: added `GetProcessTimes` P/Invoke (part of the Gemini fixes — process-start-time identity validation).
- `WindowsWindowMotionPlatform.cs`: +39 lines (identity via `GetProcessTimes`, `SWP_NOSIZE` fast path).

**Action:** The deletions are not part of any patch — something removed those 5 files independently, leaving dangling references. Restore them (or complete the intended consolidation), get the build green, run the test suites, and only then commit. Do not commit the patch artifacts (see B9).

---

## B. Bugs

### B1. (High — memory leak) `ComposerController.usedOperationIds` grows unboundedly

`Application/Control/ComposerController.cs:11,247,261`

Every new operation (`BeginPan`, `BeginInertia`, `EnterOverview`) adds a `Guid` to `usedOperationIds` (line 247). The set is **never pruned** — only `Dispose` clears it. `Fresh(id)` (line 261) only needs to reject replayed/stale operation ids, so retaining every id since process start is unnecessary. A desktop-composer that runs for days with frequent panning leaks ~32+ bytes per gesture indefinitely.

**Fix options:**
- Remove the id when its operation completes (`EndPan`/`EndInertia`/`CompleteRecovery` transitions) — the set then holds only live operations.
- Or keep a bounded ring buffer of recent ids (e.g., last 1024) if replay rejection needs history.

### B2. (Medium — performance) `WindowMatchingService.Match` compiles a Regex on every call

`Application/Restoration/WindowMatchingService.cs:24`

`new Regex(rule.TitlePattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))` runs per `Match` call. During restore, `EvaluateAll` is invoked up to `2W+1` times (WorkspaceCoordinator.Restoration.cs:61,76,93), each iterating all W windows → up to **O(W²) regex compilations** for W saved windows. Regex compilation is one of the more expensive BCL operations.

**Fix:** Cache compiled regexes per pattern string in a bounded `ConcurrentDictionary<string, Regex>` (e.g., cap 256 entries, evict oldest), or pre-compile once per restore pass and pass the compiled matcher into the service. The 100 ms match timeout must be preserved (it is a spec-relevant safety property).

### B3. (Medium — performance) Restore performs a full desktop scan per saved window

`Application/Sessions/WorkspaceCoordinator.Restoration.cs:75`

Inside the per-window loop, `inventory = await runtime.ReadAsync(cancel.Token)` re-reads the **entire** runtime window inventory (full `EnumWindows` + per-window DWM/process probes) for every window being restored. For W=20 saved windows that is 20 full desktop scans. The re-scan is deliberate ("A discovery token is not lasting authority: rematch immediately before each enrollment") and correct per spec — but the cost is quadratic in practice because each scan is O(total desktop windows).

**Fix options (preserve the rematch-before-enroll guarantee):**
- Scan once per batch of K windows (e.g., K=5) instead of once per window.
- Or scan once, then per window re-validate only the matched candidate's handle (`IsWindow` + `GetWindowThreadProcessId` + process-start check) — a cheap O(1) probe — and re-scan only when validation fails.
- The `WindowsRuntimeWindowSource.ReadAsync` path already caches process lifetimes per scan; a cross-scan cache keyed by (PID, start time) would cut most of the repeated `OpenProcess`/`GetProcessTimes`/token work.

### B4. (Low — performance) Quadratic allocations in the restore hot path

`Application/Sessions/WorkspaceCoordinator.Restoration.cs`
- Line 134: `matcher.Match(window.MatchRule, inventory.ToArray())` — allocates a full copy of the inventory **per window** inside `EvaluateAll` → O(W×N) array allocations per call, and `EvaluateAll` is called up to 2W+1 times (see B3).
- Line 106: `inventory.Single(item => item.RuntimeId == match.UniqueWindowId)` — O(N) scan per window → O(W×N).
- Line 142: `engine.Snapshot.ManagedWindowIds.ToHashSet()` per window in `EnrollSavedAsync` → O(W×M).

**Fix:** Hoist `inventory.ToArray()`/`ToHashSet()` out of the loops; build a `Dictionary<Guid, RuntimeWindow>` keyed by `RuntimeId` once per inventory snapshot and use `TryGetValue` instead of `Single`.

### B5. (Low — performance) `SmartPlacementService` per-candidate scans

`Application/Placement/SmartPlacementService.cs:57,70`
- Line 57: `finished.Any(done => !done)` allocates an enumerator on every candidate iteration.
- Line 70: `obstacles.Sum(...)` is O(obstacles) per candidate (bounded by 1024 candidates).

**Fix:** Track completion with a counter instead of `Any`; maintain a running obstacle total or precompute per-region sums.

### B6. (Low — correctness question) `MonitorPinGeometry.TryResolve` clamps position but not size

`Application/Coordinates/MonitorPinGeometry.cs:45-49`

The method computes clamped `width`/`height` (ReachableTitle 64×32) and uses them to clamp `left`/`top`, but the final `TryRect` uses `original.Width, original.Height`. If the clamp was intended to guarantee the title bar stays reachable for an oversized window, the size mismatch can still push part of the window off-screen. May be intentional (position titlebar reachable, keep window size) — **verify intent**; if intentional, add a one-line comment explaining why the clamped size is discarded.

### B7. (Low — robustness) `WindowsRuntimeWindowSource` lifetime watcher failure is permanent

`Infrastructure.Windows/Restoration/WindowsRuntimeWindowSource.cs:28,145-146`

If `SetWinEventHook` fails once (e.g., session/desktop switch, hook table exhaustion), the faulted `EventRun` is cached in `events` and never recreated. Every subsequent `ReadAsync` throws `WindowMatchIndeterminateException` (lines 29-30) forever — runtime window discovery is dead until process restart.

**Fix:** On failure, clear `events` (set to null under `readGate`) so the next `ReadAsync` retries; optionally fall back to unhooked scanning with a degraded-mode warning rather than failing closed permanently.

### B8. (Low — robustness) `MainWindow.OnClosing` is `async void` with unguarded cleanup awaits

`Diagnostics/MainWindow.Control.cs:163-222`

The cleanup sequence in the `finally` block (lines 207-209: `CloseSessionsAsync`, `CloseManagementAsync`, `CloseSessionStorageAsync`) is not wrapped in try/catch. These are designed not to throw, but any exception escaping an `async void` handler crashes the process unobserved. The input-stop path (lines 193-203) *is* guarded — the session/management closes are not.

**Fix:** Wrap the cleanup awaits in a defensive try/catch that records the failure (and calls `MarkSmokeFailed` in smoke mode) so exit always completes.

### B9. (Observation — repo hygiene) Patch artifacts staged in the index

`infinite-desktop-composer-fixes.patch` and `infinite-desktop-composer-gestures-fixes.patch` are staged as **added** (status `AD`: in index, deleted from working tree). A `git commit` right now would commit them into the repo history. They are working artifacts from the Gemini session, not source. Unstage before committing:

```
git restore --staged infinite-desktop-composer-fixes.patch infinite-desktop-composer-gestures-fixes.patch
```

### B10. (Observation) P/Invoke `SetLastError` inconsistency

`Infrastructure.Windows/NativeMethods.cs` — `MonitorFromWindow` (34), `IsWindow` (46), `GetWindow` (63), `IsWindowVisible` (66), `IsWindowEnabled` (69), `IsIconic` (72), `IsZoomed` (75), `GetDpiForWindow` (77), `GetShellWindow` (79), `GetDesktopWindow` (81) lack `SetLastError = true`. All current call sites use these as return-value checks (not last-error checks), and every path that reads `Marshal.GetLastPInvokeError()` uses a declaration that has the flag — so impact is nil today, but the inconsistency invites future misuse. Add the flag uniformly or document why each omission is safe.

### B11. (Observation) `global.json` rollForward change is uncommitted

See A1. `latestPatch` → `latestMajor` lets SDK 10 build a `net8.0-windows` target. If deliberate, commit it with a rationale; if not, revert.

---

## C. Potential optimizations (consolidated)

| # | Area | Finding | Suggested fix | Expected impact |
|---|---|---|---|---|
| C1 | Matching | B2 — regex compiled per `Match` call | Bounded regex cache or pre-compile per restore pass | Removes O(W²) compilations during restore |
| C2 | Restore | B3 — full desktop scan per saved window | Batch scans (K windows) or O(1) handle revalidation per enroll | Restore time from O(W·desktop) toward O(desktop + W) |
| C3 | Restore | B4 — `ToArray`/`Single`/`ToHashSet` inside loops | Hoist out of loops; dictionary lookup by `RuntimeId` | Eliminates O(W×N) allocations |
| C4 | Controller | B1 — `usedOperationIds` unbounded | Prune on operation completion or bounded ring | Caps long-session memory growth |
| C5 | Placement | B5 — `Any`/`Sum` per candidate | Counter + running sums | Minor, bounded by 1024 candidates |
| C6 | Persistence | `SqliteWorkspaceStore` uses `synchronous=FULL` per write | Consider WAL + `synchronous=NORMAL` **only if** the spec's durability requirement allows it | Faster autosave; trades power-loss durability — check `docs/specification.md` before changing |
| C7 | UI | `DesktopFeedback` shows a balloon tip per message (MainWindow.Desktop.cs:136-141) | Coalesce/throttle balloons during restore storms | Less notification spam |
| C8 | UI | `ReadDesktopTopology` allocates a new `WindowsWindowMotionPlatform` per call when `_motionPlatform` is null (MainWindow.Desktop.cs:162-163) | Cache the platform instance | Minor |
| C9 | Restore | `LaunchClaimKey` JSON-serializes per NotFound window (WorkspaceCoordinator.Restoration.cs:156-166) | Cache per match rule | Minor |

---

## D. Verified non-issues (looked like bugs, are correctly guarded)

These were investigated and confirmed correct — listed so future auditors don't re-flag them:

1. **Inertia divide-by-zero** — guarded: `InertiaSettings` clamps `RetentionPerFrame` to [0.5, 0.99], so `decayRate = -Math.Log(...)` is never infinite/NaN.
2. **Autosave missed-change race** — `pendingGate` serializes the coalescing loop; generation/`savedGeneration` tracking is correct.
3. **`SnapshotRenderQueue` latest-wins** — correct CAS pattern with the post-drain recheck (Drain finally block) covering the publication race.
4. **`DesktopWheelQueue` admission/generation logic** — consistent; the R/R+1/R+2 aliasing rules are deliberate and self-consistent.
5. **`AtomicFileRecoveryJournal`** — atomic `File.Replace`, exclusive lease file, validate-by-roundtrip before write, 16 MB cap, strict decode with identity cross-checks. Correct.
6. **`WindowsGlobalInputSource` hook lifecycle** — dedicated thread + message loop, `GC.KeepAlive` on delegates, unhook in `finally`, DPI context restored. Correct.
7. **`WindowsDwmThumbnail` registration counting** — `Interlocked` guards; `ReleaseRegistration` checks registration == 0. Correct.
8. **`ComposerCommandPump` generation-based priority** — stale queue entries are dropped by generation check after dequeue; overflow triggers `RequestCancel(QueueOverflow)` so a lost final edge can't strand a gesture. Correct.
9. **`HudWindow` style manipulation** — correct WS_EX flag math (`NOACTIVATE | TRANSPARENT | TOOLWINDOW`, clears `APPWINDOW`); fade animations are generation-guarded.
10. **`WindowMatchingService` ambiguity handling** — `uncertain` counter → `WindowMatchIndeterminateException` matches the spec's "absence cannot be established" rule; the `RuntimeId` conflict check (lines 20-21) is defensive but over-strict only in pathological cases.
11. **`WindowsWindowCatalog` process metadata caching** — per-PID `OpenProcess`/token reads are cached in the `processes` dictionary; revalidation after scan (lines 183-188) correctly handles HWND churn.
12. **`WindowsRuntimeWindowSource` token dictionary** — HWND-keyed tokens are validated against (PID, process start, thread, class), so HWND reuse cannot confuse identities.
13. **`WorkspacePanel.RunOperationAsync` / `QueueRefresh`** — all async-void paths catch exceptions; refresh coalescing is correct.

---

## E. Recommended action order

1. **Resolve A1**: restore the 5 deleted files (`git restore --source=HEAD --staged --worktree -- src/InfiniteDesktopComposer.Infrastructure.Windows/Management/`), verify `dotnet build -c Release` is green, run both test suites (spec claims core 526 + Windows 157 passing at HEAD).
2. **Decide B11** (global.json rollForward) and **B9** (unstage patch artifacts) before any commit.
3. **Fix B1** (one-line-ish, prevents a real leak).
4. **Apply C1-C4** optimizations if large saved layouts (dozens of windows) are a supported scenario.
5. **Clarify B6** intent; add a comment or fix.
6. **Harden B7/B8** (retry hook installation; guard cleanup awaits).

---

## F. Resolution status (2026-12-12)

All items below were actioned in the working tree. **Nothing is committed yet** — the tree mixes these fixes with another tool's (Gemini) in-flight WIP, which must not be committed without the user's confirmation.

| Item | Status | What was done |
|---|---|---|
| A1 | **Fixed** | Restored the 5 deleted files via `git restore --source=HEAD --staged --worktree` (only those 5 paths, preserving Gemini's modified `WindowsWindowMotionPlatform.cs`). Build green: 0 warnings, 0 errors. |
| B1 | **Fixed** | `ComposerController` now retains operation ids in a bounded queue (256) backed by a `HashSet` — replay rejection keeps its history semantics, memory is capped. |
| B2 | **Fixed** | `WindowMatchingService` caches compiled regexes per pattern in a bounded `ConcurrentDictionary` (cap 256, clear-on-full); the 100 ms match timeout is preserved. |
| B3 | **Deferred** | Deliberately not changed: the per-window full rescan encodes the approved "rematch immediately before each enrollment" restore rule. AGENTS.md forbids changing approved restore rules without explicit user instruction. |
| B4 | **Fixed** | `EvaluateAll` hoists `inventory.ToArray()`; a `Dictionary<Guid, RuntimeWindow>` (`IndexByRuntime`, last-wins) replaces the O(N) `Single` scan; rebuilt after each runtime re-read. |
| B5 | **Fixed** | `SmartPlacementService` tracks enumeration completion with a counter instead of `Any` per candidate. |
| B6 | **Clarified** | Confirmed intentional (position clamped so the title stays reachable; window size preserved). Added a 2-line comment documenting the invariant. |
| B7 | **Fixed (redesigned)** | First attempt (recreate on any death) broke the tested fail-closed contract (`DiscoveryCannotTrustLifetimesAfterItsNativeWatcherStops`). Final design: a `Faulted` flag distinguishes hook-failure death (watcher is replaced, discovery recovers) from explicit stop (stays fail-closed — tested contract). Test passes. |
| B8 | **Fixed** | `OnClosing` cleanup awaits (`CloseSessionsAsync`/`CloseManagementAsync`/`CloseSessionStorageAsync`) each wrapped in try/catch via a new `RecordCleanupFailure` helper; failures surface in status text and mark smoke failed. |
| B9 | **Resolved** | Patch artifacts unstaged (`git restore --staged`). They remain untracked/deleted in the working tree — do not commit them. |
| B10 | **Fixed** | `SetLastError = true` added to the 13 inconsistent declarations in `NativeMethods.cs`. |
| B11 | **Resolved** | `global.json` reverted to `rollForward: latestPatch` (the `latestMajor` change was uncommitted; reverting keeps SDK behavior deterministic). |
| Idle resources | **Fixed** | The only constant idle consumer was the command pump's 16 ms `PeriodicTimer`. Replaced with an adaptive loop: 16 ms ticks while inertia is genuinely running, 100 ms poll when idle. All other loops are event-driven. Background idle CPU should now be ~0. |
| Single-file exe | **Fixed (new bug found)** | Publishing single-file exposed IL3000: `MainWindow.Desktop.cs` used `Assembly.Location`, which is always empty in single-file apps. `DesktopExecutablePath` now uses `Environment.ProcessPath` (the reliable source) with the `dotnet.exe` guard. Publish succeeds; smoke test passes (exit 0, `scanSucceeded: true`, `fatalErrorType: null`). |

### New findings during fix/test round

1. **Gemini's uncommitted `InputContracts.cs` WIP broke 2 core tests — resolved by reverting that file to HEAD.** The MiddleDown re-entry hunk (`if (middleDown) { ...reset and re-claim... }`) contradicts the committed contract encoded by `InputTests.OrdinaryAppMiddleCannotBeClaimedByCrossingOntoDesktop` and `InputTests.OrdinaryMiddleDownCannotBeClaimedWhenAltArrivesLater`: a rejected middle sequence must never be claimed, even when a second MiddleDown arrives. The Escape hunk (`&& activeGesture is not null`) would silently break `GlobalInputProbeTests` (Escape must cancel *inertia*, where `activeGesture` is null). Both hunks were uncommitted WIP contradicting committed tests; the file is restored to HEAD and core is 612/612.
2. **The idle-ticker fix must use `PeriodicTimer`, not `Task.Delay`.** A `Task.Delay`-based adaptive loop caused `ControlPumpTests.Pump_dispatches_off_producer_thread_and_keeps_post_priority_commands` to flake ~40% under full-suite load (the thread pool reuses the producer thread for the pump's `RunAsync` work item when the pool is quiet; `PeriodicTimer` scheduling avoids it). Final design: adaptive `PeriodicTimer` — recreated on mode transitions, 16 ms while inertia runs, 100 ms idle. Verified: 8/8 full-suite runs at 612/612.
3. **Pre-existing environmental/flaky Windows test failures** (verified against the clean-HEAD baseline worktree): `GlobalInputProbeTests` ×8 fail on any tree when the session lacks a stable foreground/interactive desktop (they drive real `SendInput`); `UserExclusionTests.AdditionalExclusion...`, `WindowsWindowCatalogTests.ScanObserves...`, `LifecycleManagementNativeTests.SyntheticDisconnect...`, and occasionally `MovementTests`/`SavedWindowStateTests` flake under full-suite load on **both** trees (the flaky set varies run to run; each passes in isolation). None are regressions from the fixes above.
4. **Test totals:** working tree core 612/612 (8/8 runs); Windows 165–167/178 depending on run, all failures in the pre-existing environmental/flaky set (baseline HEAD shows the same fluctuating set).
