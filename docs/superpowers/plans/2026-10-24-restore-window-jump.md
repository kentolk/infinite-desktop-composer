# Fix restored managed-window jump

User supplied a 24.75-second video and requested a fix. Inspecting the clip shows maximize around 11s, restore around 20s, and a large discontinuity on the following pan. Source root cause: `ProcessAsync` never records a nonnormal observation for an initially Normal placement. Its existing one-time initial-nonnormal branch cannot run after a later maximize/restore, so old world bounds overwrite fresh native bounds. Win32 Observe itself is current.

## Intended behavior

Restored normal position and size become the new geometry, so the next pan applies only its own delta. Journal before-images, per-window pinning, identity checks, recovery barrier, launch defaults/profiles and native safety remain intact. This fixes reconciliation at the next native observation; a complete WinEvent lifecycle implementation remains phase 6.

## Approach

- Keep a small runtime observation record per managed binding: last confirmed physical rectangle, camera corresponding to that normal rectangle, last observed show state, and camera most recently observed while nonnormal.
- Before projecting, observe every binding including pinned ones. A normal rectangle differing from the last confirmed rectangle indicates an external restore/move/resize, including maximize/restore entirely between processed camera frames. Rebase world geometry using its previous physical anchor's camera, so the pending pan delta is retained rather than swallowed.
- A sampled nonnormal state blocks pan and updates its frozen-camera anchor; when it returns Normal, use the last nonnormal observation camera to exclude travel already skipped while maximized/minimized. Initial nonnormal enrollment follows the same rule. Exact timing of transitions never observed between frames is not inferred or claimed.
- Preserve pin state and refresh the physical pin anchor if an external restore changes pinned geometry. Preserve size, matching preferences, AutoLaunch, profile and immutable IDs. Use phase-4 guarded numeric conversion/CAS; rejected or stale work does not mutate native windows.
- Update runtime confirmed geometry from actual native acknowledgments (and legitimate unchanged frames), so our own moves are not repeatedly treated as external changes. Remove tracking after durable release/disposal. Keep original recovery document unchanged except the existing acknowledgment workflow.

## Tasks

- [ ] Add meaningful failing core regressions for initially Normal -> max/min -> Normal; transition fully between camera frames; camera travel while nonnormal; pinned restore; repeated own moves; resize; stale CAS and failed geometry verification. Implement minimal engine reconciliation and prove GREEN.
- [ ] Add a real owned cross-process regression: enroll and pan fixture, maximize then restore/reposition/resize while no engine frame runs, pan again; actual result must start from restored geometry and apply only new drag. Include pinned case or state sampled while maximized where practical. Never use user's running windows or real recovery file.
- [ ] Independent review of observation anchoring, queue/CAS/Recovery races and false self-motion detection. Run Release build/test, existing serial WPF/movement smoke; no UI/input-test overlap. Inspect final screenshot if UI smoke regenerates it.
- [ ] Document evidence/limits, commit and push `codex/fix-restore-window-jump`, integrate verified fast-forward `main` as already authorized, check remote SHA/private/clean tree. Video frames and reports remain in ignored artifacts.

Ownership: implementation agent owns `Application/Management/WindowManagementEngine.cs` plus `tests/InfiniteDesktopComposer.Tests/ManagementTests.cs`; native regression agent owns only `tests/InfiniteDesktopComposer.Windows.Tests/MovementTests.cs`; root owns docs/integration and commits. Shared-file changes require coordination.
