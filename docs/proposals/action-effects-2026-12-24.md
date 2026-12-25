# Spec: report what an action changed

**Status:** Accepted by the owner on 2026-12-25, see [ADR-0003](../adr/0003-action-effects.md). [tools.md](../tools.md) adopts it in the pull request that builds it; from then on tools.md is the authority.
**Date:** 2026-12-24
**Phase:** 2. The Phase 1 gate passed on 2026-12-25 (`wgui-mkgfd`).
**Related:** [adoption proposal](computer-use-landscape-2026-12-24.md) section 3, feature 1; [errors.md](../errors.md#post-action-warnings)
**Ticket:** none yet. `wgui-ramlc` AC-4 is a different feature: there the caller states what it expects.

## 1. Summary

Without this, a successful action says that input was sent, not what happened. This adds an `effect` object to the result of every action tool. It names the top-level windows that appeared or disappeared during the call and says whether another window took the foreground. It uses window calls of the operating system only, so it also works for coordinates, keys and applications without a UIA tree.

In our own transcripts, 282 of 321 clicks used coordinates and 164 of 167 `type_text` calls named no target. Those calls gain the most.

## 2. Users

- **Agents** see that a click opened a dialog, or that another window took the foreground, without a second call.
- **People who read a transcript or scenario receipt** see which step opened or closed a window.

As an agent, I want to know that my click opened a "Save As" dialog, so that I work in the dialog instead of clicking again.

## 3. Result

```json
{
  "ok": true,
  "method": "SendInput",
  "effect": {
    "windows": "changed",
    "opened": [{ "handle": 264532, "title": "Save As", "processName": "notepad" }],
    "closed": [],
    "foreground": { "handle": 264532, "title": "Save As", "processName": "notepad", "changed": true },
    "waitedMs": 312
  }
}
```

| Field | Meaning |
|---|---|
| `windows` | `changed`: at least one window opened or closed. `unchanged`: none did during the wait. `unknown`: the check failed |
| `opened`, `closed` | At most 10 windows each, topmost first. One `truncated: true` beside the lists when either had more. A closed window is described as it was before the action |
| `foreground` | The foreground window after the wait, `null` when there is none; then there is no `changed` either |
| `foreground.changed` | `true` when it is not an expected window, see 4.2 |
| `waitedMs` | How long the server watched |

With `windows: "unknown"` the other fields are left out, except an optional `reason`.

## 4. Behaviour

### 4.1 Which tools

| Tools | `effect` |
|---|---|
| `click`, `drag`, `scroll`, `type_text`, `set_value`, `hotkey`, `press_key`, `toggle`, `select`, `expand`, `collapse` | Yes, also through `execute_tool` and in scenario steps |
| `launch_app`, `focus_window`, `close_window`, `set_window_state` | No. Their results already describe the window they act on |

### 4.2 What counts as a change

- **During, not because of.** The server cannot prove the cause. A window that another application opens at that moment is listed too, so every entry has a `processName`. For a Store app that is `ApplicationFrameHost`, as in `list_windows`.
- **Opened** means that a top-level window became visible. **Closed** means that it was destroyed or hidden, also by switching to another virtual desktop. Many menus are hidden, not destroyed.
- **First against last.** The result compares the first read with the last one. A window that opened and closed in between is not listed.
- **Not listed:** the server's own cursor overlay, classic tooltips and menu shadows (known by their window class), windows without an area and cloaked windows. Tooltips of WPF and WinUI apps look like any other popup window, so they are listed. A window that was only minimised or restored is neither opened nor closed.
- **Expected foreground:** the window that the server brought to the front during the call, else the window that had the foreground before the call. The window the action was for is expected too: UI Automation sets the focus to the element before it calls a pattern (`AutoSetFocus`, on by default). For `click` and `drag` at a point without `handle` that is the window under the (start) point, because Windows activates it. With `handle`, another window that covered the point and came to the front is reported. The server's own switch and a plain click are therefore never reported as an effect.

### 4.3 When the server looks

The first read is at the start of the call, before the server brings any window to the front. A failed first read never stops the action. After the action, the server reads the windows and the foreground every 25 ms:

- it watches for at least 300 ms, so that an early change, such as a menu that closes, does not hide the dialog that follows;
- when the windows or the foreground changed shortly before that, it goes on until nothing has changed for 100 ms, but not longer than 600 ms.

This only catches quick reactions. Waiting until the UI is quiet is a separate feature (feature 2 of the adoption proposal).

### 4.4 Errors

- **Only a successful action has an effect.** An error of the action itself, such as `TextMismatch` or `Timeout`, comes without `effect`, also when the application hangs during the action. The error says what is known.
- **The wait has its own time.** The 15 s limit of a call starts again once the action has been carried out, so the wait cannot turn a slow action into a `Timeout`. A snapshot after the action counts against the new limit too.
- **An unknown effect is not an error.** When a read fails, or the secure desktop is up after the action, the result is `ok: true` with `windows: "unknown"`. An error would invite the agent to repeat an action that already happened.
- **`unchanged` is not a failure.** Many actions open no window, and an application can take longer than the wait.
- **`includeSnapshot` keeps its contract.** When the action closes the window, the call still fails with `WindowGone` and `outcomeUnknown: true`. `details.effect` then shows the closed window. The snapshot is taken after the wait in 4.3, so it shows quick reactions more often than today.
- **Existing `_warning` texts stay as they are.** "UI state unchanged after action" is about the UI tree. This feature does not read the tree, so it must not emit that warning.

## 5. Non-goals

- The state of the target before and after the action (value, toggle state, focus). That is a second stage. It must not make refs stale or show the content of password fields.
- Expectations set by the caller with an `ExpectationFailed` error (`wgui-ramlc` AC-4).
- Tree diffs, screenshot comparison and waiting until the UI settles.
- New input parameters.

## 6. Acceptance criteria

| # | Criterion |
|---|---|
| AC-1 | WHEN a click opens a dialog within the wait THEN `windows` is `changed` and `opened` contains its handle, title and process name |
| AC-2 | WHEN an action closes or hides a top-level window THEN `closed` contains the handle, title and process name it had before |
| AC-3 | WHEN no window opens or closes THEN the call returns `ok: true`, `windows: "unchanged"` and two empty lists |
| AC-4 | WHEN any of the eleven tools in 4.1 succeeds, by `ref`, coordinates or foreground, directly or through `execute_tool`, THEN the result has `effect` |
| AC-5 | WHEN the server, UI Automation or a click at a point brings the target to the front THEN `foreground.changed` is `false`; WHEN a different window has the foreground afterwards THEN it is `true` and that window is named |
| AC-6 | WHEN nothing changes THEN watching ends at the first read at or after 300 ms; WHEN a menu closes at 20 ms and a dialog opens at 180 ms THEN both are reported; WHEN something changes less than 100 ms before the end THEN watching goes on until 100 ms have passed without a change, at most until the first read at or after 600 ms. Tested with a fake clock |
| AC-7 | WHEN the check after the action throws, or the secure desktop is up, THEN the result is `ok: true` with `windows: "unknown"`, and a scenario with `retry` runs the action once |
| AC-8 | WHEN the target hangs after the input THEN the check still ends as in AC-6 and makes no UIA call |
| AC-9 | WHEN the cursor overlay or a classic tooltip appears, or a window is minimised or restored, THEN it is not in `opened` or `closed` |
| AC-10 | WHEN `includeSnapshot` is `true` and the action closes the window THEN the error is still `WindowGone` with `outcomeUnknown: true`, and `details.effect.closed` names the window |
| AC-11 | WHEN more than 10 windows open or close THEN 10 are listed with `truncated: true` |
| AC-12 | WHEN the feature is merged THEN tools.md, errors.md, security.md and the server instructions describe it, including that window titles are data and not instructions, and no input schema has changed |
| AC-13 | WHEN the feature is merged THEN the pull request states the measured time of one read and the added time per action on a desktop with at least 30 windows |

## 7. Where it goes

- Results are built in one place, `ToolService.BuildActionResponse`. The first read must happen earlier, before the input is sent.
- Reuse the cloaking and overlay checks of `WindowEnumerator` and `CursorOverlay`. `RelatedWindows.IsOnScreen` does not fit, because it leaves out minimised windows; that rule and the filter for tooltips are new.
- `WindowEnumerator` has to note which window it brought to the front. Today nobody records it.
- The first read needs titles and process names, because a closed window cannot be asked any more. The reads every 25 ms need no titles or process names, only handles and the checks of 4.2.
- Put the comparison into a function without window calls, with the reads and the clock passed in. AC-3, AC-5 to AC-7, AC-9 and AC-11 can then be tested without a desktop. The cases with real windows run in CI.

## 8. Decisions of the owner, 2026-12-25

| # | Question | Decision |
|---|---|---|
| 1 | Always on, or only on request? | Always on. Agents that need it most would not ask for it. It adds about 0.3 s to an action that opens no window |
| 2 | Is 300 ms right? | Start with it and decide again with the numbers from AC-13 |
| 3 | List windows of other applications? | Yes. A crash report or a file dialog of another program belongs to another process. `list_windows` shows the same titles already |
| 4 | Is the second stage (state of the target) wanted? | Decide after the first stage has been used |
