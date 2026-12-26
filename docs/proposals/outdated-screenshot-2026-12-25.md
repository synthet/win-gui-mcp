# Spec: refuse a click on an outdated screenshot

**Status:** Accepted by the owner on 2026-12-25, see [ADR-0004](../adr/0004-outdated-screenshots.md). Built in [#102](https://github.com/synthet/win-gui-mcp/pull/102); [tools.md](../tools.md#click) is the authority now.
**Date:** 2026-12-25
**Phase:** 2
**Related:** [adoption proposal](computer-use-landscape-2026-12-24.md) section 3, feature 3; [action effects](action-effects-2026-12-24.md); [`click`](../tools.md#click); [`screenshot`](../tools.md#screenshot)
**Ticket:** none yet

## 1. Summary

An agent reads a position from a screenshot and clicks there later. If the window has moved by then, or another one has opened on top of it, the click hits something the agent never saw. This feature compares the windows at the point with the ones in the screenshot. If they do not match, the server sends nothing and says why.

It compares windows, not pixels. It does not notice that the content of a window scrolled or changed, see section 6.

The idea comes from Hybrid Computer Use. Its server checks before each coordinate action that [the window under the point has not changed](https://github.com/microsoft/Hybrid-Computer-Use/blob/3dce91a97018837ea4bf5522924e6851ec2cb4a0/docs/ARCHITECTURE.md#L315-L318) since the screenshot.

## 2. Why automatic

Our own transcripts have 184 calls with coordinates. 119 of them are one stress test. Of the other 65:

- **56 passed no `handle`.** An optional parameter would hardly be used, so the check needs none.
- **46 came after at least one other action since the last screenshot.** Agents fill in a form from one screenshot. So the check must not refuse only because something on the screen changed.

The transcripts do not show how many clicks hit the wrong window.

## 3. Terms

| Term | Meaning |
|---|---|
| Point | The `x,y` of `click` and `scroll`, and a start point of `drag` given as `startX,startY`, also when its target is a ref. Not the end of a drag, as for the `handle` check today |
| Hit window | The top-level window that would get the input at the point (`WindowFromPoint`, then its root) |
| Window | Always a top-level window, known by its handle and process id. The same handle with another process id is another window. When a `handle` names a child window, its top-level window counts |
| Position | Left, top, width and height of `GetWindowRect`, in physical pixels |
| Window list | The visible windows that `EnumWindows` returns, topmost first, including the desktop and the taskbar. Left out are cloaked and minimised windows, and windows that never get a click (`WS_EX_LAYERED` with `WS_EX_TRANSPARENT`), such as the cursor overlay of the server |
| View | What one `screenshot` showed: the screen area of the returned image, and the windows in it with their positions, topmost first |
| Gone | Closed, hidden or cloaked. A window that no longer exists is gone. That is not a failed read as in 4.5. A minimised window that is not cloaked is not gone |

## 4. Behaviour

### 4.1 What the server remembers

- **Only `screenshot` makes a view,** also with `outputPath` and through `execute_tool`, and only when it succeeds. No other tool result gives a position inside a window.
- **The area is that of the returned image.** After a crop to a region it is only that region. What the image did not show, older views decide.
- **Captured from the window itself** (`wgc`, `printWindow`): the view has this one window, also when others covered it. A minimised window makes no view.
- **Copied from the desktop** (`captureMethod: desktop`, with or without `handle`): the view has all windows of the window list that overlap the area.
- **Read before and after the capture:** the position of the window, or the window list of the area. If the two differ, or a read fails, the screenshot succeeds but makes no view.
- **The last 20 views are kept,** also when their windows have closed. Older ones are forgotten. They hold handles, process ids and numbers, no image and no title. Nothing is written to disk, and they end with the session.

**Scenario steps neither make views nor are checked.** Their coordinates come from the file and not from a screenshot that the agent looked at. Otherwise the result of a scenario would depend on what the agent did before it.

### 4.2 When it checks

After the focus change and before the input, where the `handle` check runs today. A refusal is final only after 200 ms, because windows may still be settling. **Each try starts from the beginning:** find the exact window at the point and its top-level window, check that neither is protected, check `handle`, then compare with the views.

- The earlier checks keep their errors and their timing. A protected window at the point is refused at once without `handle`. With `handle`, a protected window that is not part of the `handle` window is refused when it is still there after the 200 ms. In no try is input sent to it.
- A point given by a `ref` is not checked, because a ref has its own rules. A `drag` without a complete start and end is not compared and stays `InvalidArgument`. A protected end point is reported before an outdated start point.

Nothing is compared, and the call behaves as today, when

- no window is at the point, or
- the hit window is not in the window list now. That applies to the Start menu, Search and notifications, which `EnumWindows` leaves out.

### 4.3 How it compares

Go through the views whose area contains the point, newest first. In each view, go through the windows whose position contains the point, topmost first, and use the first row that fits. With `handle`, "wanted" is the `handle` window; the existing check has made sure that the hit window is that window or its popup. Without `handle`, "wanted" is the hit window.

| # | The window in the view | Without `handle` | With `handle` |
|---|---|---|---|
| V1 | It is the wanted window or the hit window, at the same position as now | Send | Send. The hit window can be a menu of the `handle` window that the image showed |
| V2 | It is the wanted window, at a different position | Refuse, reason `moved` | Refuse, reason `moved` |
| V3 | It is gone | Next older view | Next older view |
| V4 | It is above the hit window at the point now, so it lets the click through | Next window in this view | Next window in this view |
| V5 | Anything else, or this view has no more windows at the point | Refuse, reason `otherWindow` | Next older view |

| # | No row has decided | Without `handle` | With `handle` |
|---|---|---|---|
| E1 | No view contains the point | Send, as today | Send, as today |
| E2 | Views contain the point, but V3 or V5 left all of them | Refuse, reason `closed` | Send, as today |

The two columns differ in V5 and E2 because a `handle` says which window the agent means. A view that shows another window there says nothing about it. Without `handle` it is the only sign that the agent means that other window.

### 4.4 What this means in practice

Without `handle`, unless it says otherwise:

| Sequence | Row | Result |
|---|---|---|
| Screenshot, type into a field, click the next field | V1 | Sent |
| Screenshot, a dialog or an autocomplete list opens over the point, click | V5 | Refused |
| The same, but with a screenshot of another part of the screen before the click | V5 in the older view | Refused |
| Screenshot of the main window, screenshot with the dialog, OK, click in the main window where the dialog was | V3, then V1 | Sent, with `handle` screenshots and with full-screen ones |
| Screenshot with a dialog, the dialog closes, click on its button | V3, then E2 | Refused, unless an earlier view shows the window behind it at that point |
| Screenshot, the window moves away or is minimised, click where it was | V5, or V3 for a window that is also cloaked | Refused. Only for a cloaked window: sent when an earlier view shows the window behind it at that point |
| Screenshot, the window moves a little, click, with or without `handle` | V2 | Refused, `moved` |

### 4.5 When a read fails during the comparison

The server sends the input as today, because the check must not block an action that nothing speaks against. This does not apply to the check for protected windows.

### 4.6 The error

```json
{
  "ok": false,
  "code": "VisibilityMismatch",
  "message": "Window 264532 has moved or changed its size since the screenshot that showed this point, so no mouse input was sent. Take a new screenshot and read the position again.",
  "details": {
    "stale": true,
    "reason": "moved",
    "handle": 264532,
    "seenRect": { "x": 100, "y": 80, "width": 800, "height": 600 },
    "currentRect": { "x": 340, "y": 80, "width": 800, "height": 600 },
    "relatedWindows": []
  }
}
```

| Reason | `handle` and `relatedWindows` are about | `seenRect`, `currentRect` | What the message advises |
|---|---|---|---|
| `moved` | The window whose position differs | Both | A new screenshot |
| `otherWindow` | The hit window | Left out | `handle` for the window the agent means, or a new screenshot that shows the hit window |
| `closed` | The hit window | Left out | A new screenshot |

- `stale: true` tells it apart from the other causes of `VisibilityMismatch`.
- Nothing was sent, so there is no `outcomeUnknown`. With `handle`, the window may have come to the front, as today.

## 5. Cost

Two reads of the window list per desktop copy, two of one position per window capture, and a few window calls per checked action. No UI Automation call, so it also answers when an application hangs. No input schema changes.

**Clicks that are refused although the agent is right:**

| Case | What helps |
|---|---|
| The agent moves, resizes, minimises or launches a window and works out the position without a screenshot, for example from `list_windows`. That tool makes no view, because it does not show what is inside the window | A new screenshot |
| A window grows by itself, such as a notification | A new screenshot |
| An overlay that lets clicks through was above the point in a full-screen screenshot, and is hidden or lower now | A new screenshot |
| The newest view shows a window at the point that is now behind the one the agent clicks, for example after `focus_window`, or because the agent took a `handle` screenshot of a window in the background | `handle` |
| The newest view shows a window that the agent has moved away since, and the agent clicks what was behind it | `handle` |
| A menu, list or tooltip is open and the agent takes a screenshot with `handle`. Such an image does not contain it | `handle`. On the primary monitor also a full-screen screenshot |
| A window opens, closes or moves while a full-screen screenshot is taken, also one that has nothing to do with the click. Then this screenshot makes no view, and an older one decides | A new screenshot, or one with `handle` |
| A window that keeps moving | A `ref` |

## 6. Non-goals

- **Changed content in a window that has not moved:** scrolling, another tab, a page that finished loading. A second stage could compare the image around the point. That needs measurements first: a caret, a hover effect or the text typed in between must not refuse a click. `frameHash` cannot do it, because in a large image it misses small changes.
- **Clicks that are still sent although they may be wrong,** all as today: into the Start menu, Search or a notification that opened over the point, or into the window behind one of them after it closed; into a new or moved popup of the `handle` window; into the main window where a closed dialog had its button, when an older view shows the main window there.
- The end point of a drag, and scenario steps.
- An age limit for screenshots.
- Returning a new screenshot with the error, as Hybrid Computer Use does. It would add an image to an error result.

## 7. Acceptance criteria

The comparison is a function of the views, the point, `handle`, the hit window and what is read about windows now: existence, visibility, process id, position and order. These reads and the clock are replaceable, so AC-1 to AC-10 need no real windows. AC-11 and AC-12 run with real windows in CI.

| # | Criterion |
|---|---|
| AC-1 | WHEN no view contains the point (E1), no window is at the point, or the hit window is not in the window list THEN the call behaves as before |
| AC-2 | WHEN the wanted window was at the point in the newest view that decides and is still at that position (V1) THEN the input is sent, also after other actions, and with `handle` also in a popup; WHEN an older view shows the `handle` window at the point, it has moved since, and a later desktop copy shows its open menu there THEN a click there with `handle` is sent |
| AC-3 | WHEN left, top, width or height differs from that view (V2) THEN the reason is `moved`, with and without `handle`, also when a newer view has the window at its new position but does not contain the point |
| AC-4 | WHEN another window was at the point (V5) THEN without `handle` the reason is `otherWindow`. One test each for a new dialog, a new list without a title bar, a covering window, a window that was minimised or moved away, and a view with no more windows at the point. With `handle` the next older view decides |
| AC-5 | WHEN the window seen at the point is closed, hidden or cloaked, or its handle has another process id, THEN the next older view decides (V3). Without one the reason is `closed` without `handle`, also after a screenshot of an unrelated window, and the input is sent with `handle` (E2), also when V5 left the views |
| AC-6 | WHEN the sequence is main window, dialog, OK, main window THEN the click is sent, with window captures, with desktop copies and with one of each |
| AC-7 | WHEN a window above lets the click through (V4), or the cursor overlay was in the image and is hidden now, THEN the input is sent |
| AC-8 | WHEN a dialog has opened over the point and a later screenshot was cropped to another place THEN the click is refused; WHEN a window has moved and a later desktop copy shows it fully covered THEN a click with `handle` at the old point is refused with `moved` |
| AC-9 | WHEN the 21st view is stored THEN the oldest is forgotten; WHEN the position or the list differs before and after the capture, a read fails, or the window is minimised THEN the screenshot succeeds without a view; WHEN the screenshot fails or times out THEN there is no view; WHEN it was written to `outputPath` THEN there is one |
| AC-10 | WHEN a read during the comparison fails, except for a window that no longer exists, THEN the input is sent; WHEN the state fits again within 200 ms THEN it is sent; WHEN a protected window comes to the point during these 200 ms THEN nothing is sent and the error is `TargetNotAllowed`; WHEN with `handle` it leaves the point within them THEN the input is sent. A refusal is as in 4.6 without `outcomeUnknown`. Tested with a fake clock |
| AC-11 | WHEN a real window moves a little between a `screenshot` and a `click`, `scroll` or `drag` by coordinates, also a drag to a ref, so that the point is still inside it, THEN the error has `stale: true` and `moved`, and the window gets no mouse input; after a new screenshot it does. Also through `execute_tool`. A point given by a ref and the end point of a drag are not checked. An incomplete drag stays `InvalidArgument`, and a protected end point is reported before an outdated start |
| AC-12 | WHEN a scenario takes a screenshot, moves the window and clicks a point THEN the click is sent; WHEN the agent took a screenshot before the run THEN the result is the same |
| AC-13 | WHEN the feature is merged THEN tools.md, errors.md, scenarios.md and the server instructions describe it, no input schema has changed, and the pull request states the measured time per screenshot and per click |

## 8. Decisions of the owner

| # | Question | Decision, 2026-12-25 |
|---|---|---|
| 1 | Check always, or only when the agent passes the id of a screenshot? | Always. 56 of 65 calls did not even pass `handle` (section 2), so agents would rarely send an id |
| 2 | Use `VisibilityMismatch` with `stale: true`, or a new error code? | The existing code. It already means that the input would not reach the intended window |
| 3 | Leave changed content for a second stage? | Yes. Comparing windows needs no threshold. Comparing pixels does, and a wrong one refuses good clicks |
