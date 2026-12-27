# Error catalog

WinGuiMcp tools return structured errors so agents can retry, re-snapshot, or escalate without parsing free-text messages.

## Error envelope

Failed tool calls return MCP tool errors with this JSON shape in the message content:

```json
{
  "ok": false,
  "code": "ElementNotFound",
  "message": "Ref w1e42 is stale; take a new snapshot.",
  "details": {
    "ref": "w1e42",
    "stale": true,
    "snapshotId": "550e8400-e29b-41d4-a716-446655440000"
  }
}
```

Successful calls may include warnings (not failures):

```json
{
  "ok": true,
  "_warning": "Action executed via SendInput, but UI state remains unaltered. Verify target or wait for latency."
}
```

## Error codes

| Code | Severity | When | Agent recovery hint |
|------|----------|------|---------------------|
| `ElementNotFound` | recoverable | Ref unknown, stale, or locator matched nothing | Call `snapshot` or refine `find_element` criteria |
| `Ambiguous` | recoverable | Locator matched multiple nodes | Narrow locator (`automationId`, `nth`, parent context) |
| `PatternNotSupported` | recoverable | Requested action needs a UIA pattern the element lacks | Retry with `click` (SendInput fallback) or pick another element |
| `ElementNotEnabled` | recoverable | Target exists but `enabled: false` | Wait or find alternate control |
| `InvalidState` | recoverable | The application refused a UIA call as not valid in its current state, for example while a dialog is open, or while it hangs or has crashed | Look at `details.relatedWindows` for a dialog or an error report, deal with it, take a new snapshot, then try again. With `outcomeUnknown: true` (`type_text`, `set_value`) the value may be in the field all the same: read it first |
| `VisibilityMismatch` | recoverable | Target exists but offscreen, hidden, or zero-size bbox, or another window covers the point where the mouse input for a `ref` would go, or the point given with `handle` is not in that window (that input was not sent). With `details.stale: true`: the point comes from an outdated screenshot, nothing was sent (ADR-0004) | Enable `includeOffscreen`, scroll into view, or pick visible sibling. For a covered element, look at `details.relatedWindows`, move or close the covering window, take a new snapshot, then try again. For a point outside the `handle` window, take a new screenshot, or pass the handle of the window that the error names. With `stale: true`, see `details.reason` in [tools.md](tools.md#click); a new screenshot normally helps |
| `UIPIBlocked` | hard | Target process higher integrity than server | Relaunch server elevated; see [security.md](security.md) |
| `SecureDesktop` | hard | UAC / Winlogon / locked desktop | User must dismiss dialog or unlock session |
| `Timeout` | recoverable | `wait_for` exceeded, or a UIA provider did not answer: within 15 s, counted from the last typed character while `type_text` is typing ([tools.md](tools.md#uia-execution-boundary)), or within UIA's own shorter limit, about 2 s when attaching to a window. Also a window that has to come to the front and does not respond within 5 s; then nothing was done by the switch. The window is still open, but its application may be busy, hung or crashed | Look at `details.relatedWindows` for a dialog or an error report. `wait_for`: increase timeout, re-snapshot, or change condition. With `outcomeUnknown: true` the call may have acted: inspect the application, take a new snapshot, and only then decide whether to send it again. With `workerUnavailable: true` close the application that does not respond, or restart the server |
| `WindowGone` | recoverable | HWND invalid or window closed, or attaching to it failed for a reason other than a timeout (then with `details.relatedWindows`) | `list_windows` and re-attach |
| `FocusFailed` | recoverable | Could not foreground target window, or the `type_text` ref did not take keyboard focus (nothing was typed), or another window took the foreground while typing (`details.sentCount` characters were sent), or `snapshot` with `scope: "focused-control"` while the focus is not in the top-level window of `handle` | Call `focus_window`; check if minimized; for `type_text`, pick a focusable ref or use `method: "pattern"`. With `outcomeUnknown: true` do not send the whole text again: read the field first, then send the rest or clear it |
| `TextMismatch` | recoverable | `type_text` by keyboard: the field was read after typing and does not hold the text as it was typed. Characters were lost or mixed up, `clearFirst` did not clear the field, or the application changed the text. Always with `outcomeUnknown: true`; `details.typedLength` and `details.fieldLength` give the lengths, never the text. Enter was not sent | Do not send the text again as it is: read the field (`get_text`), then correct it, for example with `clearFirst: true`, or with `ref` and `method: "pattern"` |
| `InvalidArgument` | client | Malformed params or unknown enum; the desktop window as `handle`; `set_value`, or `type_text` with a `ref`, with a name that is not in a classic drop-down list; `select` or `click` when a classic list changed as it closed; `snapshot` with a `rootRef` of another window | Fix request schema. For a list: expand it and take a snapshot to see its items. With `outcomeUnknown: true` the list has changed, and may show another item: read it first |
| `CVLowConfidence` | recoverable | Phase 3: vision detection below threshold | Retry with `useVision: true` or manual `screenshot` |
| `CaptureFailed` | recoverable | Screenshot or WGC capture error | Retry; check if window is occluded. A covered window is not an error: `screenshot` reports `occluded: true` (ADR-0002) |
| `LaunchFailed` | recoverable | `launch_app` could not start process | Verify path/AUMID and permissions |
| `ConfirmationRequired` | hard | Phase 4: destructive action blocked pending user ack | User confirms via client; retry with `confirmationId` |
| `InternalError` | hard | Unexpected server exception, or an application that answered an action with an error other than a refusal, or Windows took no mouse or keyboard input, or only a part of it | With `outcomeUnknown: true` the action may have been carried out: take a new snapshot before you decide whether to send it again. Otherwise log and retry once; report if persistent |
| `ScenarioInvalid` | client | Scenario file, params or expression malformed or beyond the limits in [scenarios.md](scenarios.md); unknown param | Fix the file or params; `validate_scenario` lists every problem |
| `StepNotFound` | client | A step names a tool or `ns.step` no provider serves | Check `list_scenarios` / tools.md names |
| `AssertionFailed` | recoverable | An `assert`, `expect` or `fail` step was false | Inspect the receipt; adjust the app state or the scenario |
| `WritesNotAllowed` | client | A non-read-only step ran without `allowWrites` | Review the scenario, then rerun with `allowWrites: true` |
| `WritesNotAllowed` with `details.readOnlyServer: true` | hard | The server is [read-only](tools.md#read-only-mode) and the tool, step or run would change something. Nothing was done. A `blocked` scenario has no `details`; its message says the same | Do not retry, no argument helps. Tell the user, who can turn `WINGUI_READ_ONLY` off. A scenario that only reads runs without `allowWrites` |
| `TargetNotAllowed` | hard | An actuating step hit a window outside `target.processes`, a restricted system app, or a stale handle, also when another window came up just before the input; or the scenario declares no `target`. ADR-0002: any actuating tool aimed at a protected window (the server's host window or a `WINGUI_PROTECTED_WINDOWS` entry) without `allowSelf: true` | Fix `target` or the step; never widen it to system apps. For a protected window, pick the intended window; pass `allowSelf` only when the host window really is the target |
| `GuardFailed` | recoverable | A step's `guard:` foreground check failed; nothing was sent | Wait, refocus, or re-capture; then resume or rerun |
| `ResumeTokenInvalid` | client | Unknown, used, expired or forged token; scenario changed; secret param missing; the saved state is damaged or belongs to another Windows account or PC | Start a new run |

### Severity

- **recoverable** — Agent should adapt strategy and retry.
- **hard** — Requires environment change (elevation, user action, config).
- **client** — Fix the tool call; no retry without changing input.

### Optional `details` fields (Phase 2+)

Errors may include machine-readable context for agents and trajectory logs:

| Field | When |
|-------|------|
| `selector` / `by`, `value` | Locator failures |
| `backend` | `"uia"`, `"msaa"`, `"cv"`, `"sendinput"` — last resolution path attempted |
| `candidates` | Short list of `{ ref, name, role }` on `Ambiguous` |
| `traceId` | Links to observability log entry |
| `outcomeUnknown` | `Timeout` of a UIA call: `true` when it was running and may have acted, `false` when it was never started. Missing when attaching for a snapshot or for `close_window` timed out, because that does not act. Any code: `true` when the action was carried out and only the snapshot after it (`includeSnapshot`) failed, when `launch_app` started the application, or may have, but has no window to return, or when `type_text`, `hotkey`, `press_key`, `click`, `drag` or `scroll` failed after it had written, sent, pressed or scrolled something (the focus click and Ctrl+A count too; moving the pointer does not), when a drop-down list shows another item after `set_value`, when a classic list, combo box or multi-line field did not take the change of `set_value`, `type_text`, `select` or `click` after the first message ([tools.md](tools.md#set_value)), or when the application answered an action on a `ref` or `close_window` with an error that is not a refusal: a click can close the window of its own button. A refusal (`InvalidState`, or a disabled or unsupported control) does not set it, unless `type_text` cannot tell from the field that nothing was written, or a classic control had already got a message. Never send a call again without looking when it is `true` |
| `effect` | The action was carried out and only the snapshot after it (`includeSnapshot`) failed: the windows that opened or closed, as in a successful result ([tools.md](tools.md#effect-on-action-tools)). Errors of the action itself do not have it |
| `workerUnavailable` | `Timeout`: `true` when too many UIA calls are stuck, so no call is started until one returns or the server restarts. `stuckWindows` then lists the windows those calls were for: `[{ handle, title, processName }]` |
| `relatedWindows` | `Timeout`, `InvalidState`, a failed attach, and `VisibilityMismatch` for a covered element, a point outside the `handle` window or a point from an outdated screenshot, when the target window is known: visible windows that may explain it, topmost first, as `[{ handle, title, processName, className, sameApp, coversTarget }]`. `sameApp` marks other windows of the target's application, `coversTarget` windows of any application that are above the target and overlap it (rectangles only, so a transparent full-screen overlay counts). The desktop and the taskbar are left out. Missing for calls that were never started, when a classic control did not take the change, for `launch_app` and for `wait_for` conditions without a window |
| `foregroundHwnd`, `foregroundTitle` | Errors from direct tool calls that go through `Phase1Tools.Execute` (not `wait_for` or `execute_tool`): the window holding the foreground when the error was returned. Catalog and scenario paths omit them ([ADR-0001](adr/0001-core-library-and-scenarios.md)) |
| `stale`, `reason`, `handle` | `VisibilityMismatch` for a point from an outdated screenshot (ADR-0004): `stale` is `true`, `reason` is `"moved"`, `"otherWindow"` or `"closed"`. `handle` is the window that moved, else the one at the point now |
| `seenRect`, `currentRect` | With `reason: "moved"`: the window's position and size in the screenshot and now, as `{ x, y, width, height }` in physical pixels |
| `total` | `InvalidArgument` of `get_text` for a `start` behind the end (ADR-0006): how long the text is now |
| `protectedHandle`, `reason` | `TargetNotAllowed` for a protected window (ADR-0002): the handle, and `"host-window"` or `"configured"` |

### Research terminology aliases

Landscape survey ([research/deep-research-report.md](research/deep-research-report.md)) uses alternate names — map to WinGuiMcp codes:

| Research term | WinGuiMcp code |
|---------------|----------------|
| `AmbiguousMatch` | `Ambiguous` |
| `StaleElement` | `ElementNotFound` (`details.stale: true`) |
| `ActionNotSupported` | `PatternNotSupported` |
| `FocusDenied` | `FocusFailed` |
| `PrivilegeBoundary` | `UIPIBlocked` |
| `WindowClosed` | `WindowGone` |
| `LowConfidenceVisionMatch` | `CVLowConfidence` |
| `TimeoutExceeded` | `Timeout` |

## Per-tool error mapping

| Tool | Common codes |
|------|----------------|
| `snapshot` | `WindowGone`, `InvalidArgument` (`handle` is `0` or the desktop window, or `rootRef` is of another window), `Timeout`, `CaptureFailed`, `UIPIBlocked`; with `rootRef` also `ElementNotFound`; with `scope: "focused-control"` also `FocusFailed` |
| `find_element` | `ElementNotFound`, `Ambiguous`, `WindowGone`, `InvalidArgument` (`handle` as for `snapshot`, unknown `by` or `match`), `Timeout` |
| `get_properties` | `ElementNotFound` |
| `get_text` | `ElementNotFound`, `InvalidArgument` (`start` or `limit`), `Timeout`, `InvalidState` |
| `click`, `type_text`, `set_value` | `ElementNotFound`, `PatternNotSupported`, `ElementNotEnabled`, `InvalidState`, `VisibilityMismatch`, `UIPIBlocked`, `FocusFailed`, `TargetNotAllowed`, `Timeout`; `type_text` also `TextMismatch`; `click`, `set_value` and `type_text` with a `ref` also `InvalidArgument` (classic drop-down lists); `InternalError` with `outcomeUnknown` when the application answered with another error; `click` and `type_text` with `handle` also `WindowGone`, `InvalidArgument`; `WindowGone` also with `includeSnapshot` when the action closed the window |
| `expand`, `collapse`, `toggle`, `select` | `ElementNotFound`, `PatternNotSupported`, `InvalidState`, `Timeout`, `TargetNotAllowed`; `InternalError` with `outcomeUnknown` as for `click`; `select` also `ElementNotEnabled` and `InvalidArgument` (classic drop-down lists) |
| `scroll`, `drag` | `ElementNotFound`, `InvalidArgument`, `VisibilityMismatch`, `UIPIBlocked`, `FocusFailed`, `TargetNotAllowed`, `Timeout`, `InternalError`; with `handle`, or with `includeSnapshot` when the action closed the window, also `WindowGone` |
| `hotkey`, `press_key` | `InvalidArgument`, `WindowGone`, `FocusFailed` (`details.sentCount` once sending has started), `UIPIBlocked`, `TargetNotAllowed`, `InternalError`; `Timeout` as for `focus_window` |
| `focus_window` | `WindowGone`, `InvalidArgument` (`handle` as for `snapshot`), `FocusFailed`, `UIPIBlocked`, `Timeout` when the window does not respond |
| `launch_app` | `LaunchFailed`, `Timeout` |
| `wait_for` | `Timeout`, `WindowGone`, `InvalidArgument`, `CaptureFailed` (`region-*`) |
| `screenshot` | `WindowGone`, `CaptureFailed`, `InvalidArgument` (partial region, or a region value or `handle` that is not a number; `outputPath` outside the capture root or not `.png`) |

## Post-action warnings

Inspired by VLAA-GUI completeness verification. **Specified in this catalog; emitted by the server starting Phase 2** (not required for Phase 1 MVP).

Emitted on success when:

| Condition | `_warning` text |
|-----------|-----------------|
| Click/type had no detectable UI tree delta within 500 ms | UI state unchanged after action |
| SendInput used instead of UIA pattern | Action used synthetic input fallback |
| Target was offscreen; scroll attempted first | Element was offscreen; scrolled into view |

Warnings do not set `ok: false`. Agents should treat them as signals to verify task completion before stopping.

## Ambiguous locator

When `find_element` matches multiple nodes and `nth` is not sufficient:

```json
{
  "ok": false,
  "code": "Ambiguous",
  "message": "Locator matched 3 elements; narrow criteria or set nth.",
  "details": {
    "matchCount": 3,
    "refs": ["w1e5", "w1e12", "w1e19"]
  }
}
```

## Stale ref detection

When `ref` was issued in snapshot `A` but the current session snapshot is `B`:

```json
{
  "ok": false,
  "code": "ElementNotFound",
  "message": "Ref w1e42 is stale; take a new snapshot.",
  "details": {
    "ref": "w1e42",
    "stale": true,
    "expectedSnapshotId": "…current…",
    "refSnapshotId": "…original…"
  }
}
```

The snapshot ids are optional: refs that a newer snapshot, a closed window, a UIA timeout or a session timeout has already removed come without them. A ref that the server never issued has no `stale` field.

## UIPI and elevation

When input or UIA cross-process call is blocked by integrity level:

```json
{
  "ok": false,
  "code": "UIPIBlocked",
  "message": "Cannot interact with elevated process 'Task Manager' (PID 1234). Run WinGuiMcp as Administrator.",
  "details": {
    "targetProcess": "Taskmgr.exe",
    "targetPid": 1234,
    "serverElevated": false
  }
}
```

See [security.md](security.md) for operational guidance.
