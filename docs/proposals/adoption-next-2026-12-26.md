# Spec: the next features to adopt

**Status:** Plan accepted by the owner on 2026-12-26, with the answers in section 6. Nothing here is normative until the ADR of a task is merged.
**Date:** 2026-12-26
**Phase:** 2
**Related:** [adoption proposal](computer-use-landscape-2026-12-24.md) section 3, [tasks](adoption-next-2026-12-26.tasks.md)

## 1. Summary

This turns what is still open in the [adoption proposal](computer-use-landscape-2026-12-24.md) into tasks of one pull request each. The order puts small steps with a clear gain first, and everything that makes refs live longer after the check that a window is still the same one.

## 2. Scope

| Task | Feature of the proposal | Follow this pattern |
|---|---|---|
| T-1 | Not in the proposal: `snapshot` and `get_properties` still return long values whole ([ADR-0006](../adr/0006-get-text-pages.md)) | `TextPart.cs`, `GetTextPartsTests.cs` |
| T-2 | 6, second half: switch off single tools | `ReadOnlyMode.cs`, `ReadOnlyModeTests.cs`, [ADR-0005](../adr/0005-read-only-mode.md) |
| T-3 | 8: window identity | `ProtectedWindows.cs` (process start time), `RefTableTests.cs` |
| T-4, T-5 | 4: refs that survive a new snapshot | T-4: [get-text-pages](get-text-pages-2026-12-26.md) with its ADR. T-5: `RefTable.cs`, `RefTableTests.cs` |
| T-6 | 4: show only what changed | `UemModels.cs` (`CutAt`), `SnapshotDepthTests.cs` |
| T-7 | 7: action log with secrets removed | `ScenarioEngine.cs` (secrets in receipts), [TR-P2-MOD-Observability-001](../requirements/modules/observability.md) |
| T-8 | 1, second stage: state of the target | `ActionEffects.cs`, `ActionEffectsTests.cs`, [ADR-0003](../adr/0003-action-effects.md) |
| T-9 | 9: several steps in one call | [action-effects](action-effects-2026-12-24.md) as a specification |

Rules for every task:

- A task that changes what a tool accepts or returns adds an ADR, and changes [tools.md](../tools.md) together with the code. T-4 and T-9 are documents only.
- Tests come first and fail without the change. Tests that open windows run in CI.
- The rules in section 3 of the proposal still hold. An unknown effect is not an error, and no element is found again by `AutomationId` alone.

## 3. Acceptance criteria

### T-1 Long values

- **AC-1.** WHEN the `value` or `name` of an element in a `snapshot` or `snapshotDelta` is longer than the limit THEN the node has its first part, says which field was cut and how long it is, and no emoji is split.
- **AC-2.** WHEN `get_properties` reads a `value` longer than the limit of `get_text` THEN it returns the first part with the same marks, and `get_text` with that ref returns the rest.
- **AC-3.** WHEN a field was cut in the result THEN `find_element` and `wait_for` still compare with the whole field.
- **AC-4.** WHEN no field is longer than the limit THEN the result is the same as before, and a password field still shows neither its value nor its length.

### T-2 Switch off single tools

- **AC-5.** WHEN the setting names a tool THEN the tool is missing from `tools/list` and is refused in a direct call, through `execute_tool` under every alias, and in scenario steps, before anything is done.
- **AC-6.** WHEN the setting contains a name that is no tool THEN the server does not start and says which name is wrong.
- **AC-7.** WHEN the read-only mode is on as well THEN a tool runs only if both settings allow it.

### T-3 Window identity

- **AC-8.** WHEN a ref or a `handle` that the server returned earlier now belongs to a window of another process, or of a later process with the same id, THEN an action on it fails before any input is sent, and the error says to look at the windows again.
- **AC-9.** WHEN the same process has reused a handle for a window of another class THEN the same refusal applies.
- **AC-10.** WHEN the identity cannot be read, or the server never returned that handle, THEN the call works as before and nothing claims that the window was checked.

### T-4 and T-5 Lasting refs

- **AC-11.** The specification says when a ref survives a new snapshot, what counts as the same element, when a match is not certain, and how [data-model.md](../data-model.md) changes. It states measurements on at least three applications, and the owner has answered its open questions.
- **AC-12.** WHEN a new snapshot finds an element that is certainly the same THEN its earlier ref still works and is given to it again.
- **AC-13.** WHEN the match is not certain THEN the earlier ref is refused as stale, and it never names a different element.

### T-6 Only what changed

- **AC-14.** WHEN the caller asks for changes since an earlier snapshot THEN the result lists added, removed and changed elements by ref. Applying them to the earlier snapshot gives the new one.
- **AC-15.** WHEN the earlier snapshot is unknown, or one of the two is incomplete, THEN the result is a full snapshot that says why.

### T-7 Action log

- **AC-16.** WHEN the log is switched on THEN each tool call and scenario step adds one entry with tool, refs, result code and duration. It is off by default, and no result returns the log.
- **AC-17.** WHEN an entry is written THEN typed text, values, texts read from windows, window titles, scenario secrets and screenshots are not in it, only their lengths. A password field gets no length either.
- **AC-18.** WHEN writing the log fails, or it reaches its size limit, THEN the tool call returns the same result as without the log.

### T-8 State of the target

- **AC-19.** WHEN an action by ref changes the toggle, selection, expand state, focus or value of its element THEN `effect` reports the state before and after. For a value it reports only that it changed.
- **AC-20.** WHEN the state cannot be read afterwards, or the element is a password field, THEN the state is `unknown`, the call still succeeds, and refs stay valid.
- **AC-21.** The pull request states the time that this adds to an action, measured on at least three applications.

### T-9 Several steps in one call

- **AC-22.** The specification recommends building it or not, after comparing it with `run_scenario`. It says when a run of steps stops, what is reported after an unknown outcome, and how T-2, the read-only mode and the scenario guards apply to each step.

## 4. Already filed, not repeated here

| Ticket | Boundary |
|---|---|
| `wgui-8f7yq` | Fewer elements in a snapshot, and a named root. T-1 only shortens long fields |
| `wgui-1uvlb` | Hover |
| `wgui-ramlc` | `toggle` with a wanted state, and expectations stated by the caller. T-8 only reports. Its idea to find a recreated window again is the opposite of T-3, which refuses |

## 5. Not planned

- Waiting until the UI Automation tree settles ([#95](https://github.com/synthet/win-gui-mcp/pull/95)): on hold until the owner decides.
- Everything in section 4 of the proposal.

## 6. Decisions

The owner accepted these recommendations on 2026-12-26.

| # | Question | Decision |
|---|---|---|
| 1 | How long may a field in a `snapshot` be? | 1,000 characters. `get_properties` uses the 10,000 of `get_text` for `value` |
| 2 | What should a wrong tool name in T-2 do? | Stop the start. Otherwise a typing mistake leaves the tool switched on |
| 3 | Should the action log contain window titles? | No. Titles often hold file names, addresses or subjects of mails |
| 4 | Should the server pause while the user uses the mouse or keyboard? | Not now |
| 5 | Should `element-gone` accept part of a name on request? | Not now. Exact names stay the default |
