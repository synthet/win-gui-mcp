# Spec: refuse a click on an outdated screenshot

**Status:** Draft. Section 8 has three questions for the owner. Nothing here is normative until an ADR accepts it.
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
| Position | Left, top, width and height of `GetWindowRect`, in physical pixels. When a `handle` names a child window, its top-level window counts |
| View | What one `screenshot` showed: the screen area of its image, and its windows with their positions, topmost first |
| Gone | A window is gone when it is closed, hidden or cloaked, or its handle belongs to another process. It is also gone from a point when it is no longer there and the agent has seen it at its current position in a later view. A minimised window is not gone |

## 4. Behaviour

### 4.1 What the server remembers

- **Only `screenshot` makes a view,** also with `outputPath` and through `execute_tool`. No other tool result gives a position inside a window.
- **Captured from the window itself** (`wgc`, `printWindow`): the view has this one window, also when others covered it. A minimised window makes no view.
- **Copied from the desktop** (`captureMethod: desktop`, with or without `handle`): the view has all visible top-level windows that overlap the copied area, including the desktop and the taskbar. Left out are cloaked and minimised windows, and windows that never get a click (`WS_EX_LAYERED` with `WS_EX_TRANSPARENT`), such as the cursor overlay of the server.
- **The area** is that of the whole image, before the crop to a region. For `wgc` that is normally the visible frame of the window, without the invisible resize border.
- **The position** of a captured window is the one from which the `origin` of the result was calculated. So the agent's coordinates are right exactly as long as the window is still there. In a desktop copy, the windows are read right after the copy.
- **The last 20 views are kept,** also when their windows have closed. Older ones are forgotten. They hold handles, process ids and numbers, no image and no title. Nothing is written to disk, and they end with the session.
- If a read fails, the screenshot succeeds without a view.

**Scenario steps neither make views nor are checked.** Their coordinates come from the file and not from a screenshot that the agent looked at. Otherwise the result of a scenario would depend on what the agent did before it.

### 4.2 When it checks

After the focus change and before the input, where the `handle` check runs today. A refusal is final only after 200 ms, because windows may still be settling. **Each try starts from the beginning:** find the hit window, check that it is not protected, check `handle`, then compare with the views. The earlier checks keep their errors. A point given by a `ref` is not checked, because a ref has its own rules. When no window is at the point, nothing is compared, and the call behaves as today.

### 4.3 With `handle`

The existing check has made sure that the hit window is the `handle` window or its popup. Take the newest view that has the `handle` window:

| # | Situation | Result |
|---|---|---|
| H1 | No view has it | Send, as today |
| H2 | Its position is the same as in the view | Send |
| H3 | Its position is different | Refuse, reason `moved` |

### 4.4 Without `handle`

Go through the views whose area contains the point, newest first. In each view, go through the windows whose position contains the point, topmost first, and use the first row that fits:

| # | The window in the view | Result |
|---|---|---|
| V1 | It is the hit window | Compare its position with the newest view that has it, also one that does not contain the point. Same: send. Different: refuse, reason `moved` |
| V2 | It is gone | Leave this view and go on with the next older one |
| V3 | It is above the hit window at the point now | Go on with the next window in this view. It lets the click through |
| V4 | Anything else | Refuse, reason `otherWindow` |
| V5 | This view has no more windows at the point | Refuse, reason `otherWindow` |

| # | Views | Result |
|---|---|---|
| E1 | No view contains the point | Send, as today |
| E2 | Every view that contains the point was left by V2 | Refuse, reason `closed` |

What this means in practice:

| Sequence | Row | Result |
|---|---|---|
| Screenshot, type into a field, click the next field | V1 | Sent |
| Screenshot, a dialog or an autocomplete list opens over the point, click | V4 | Refused |
| Screenshot of the main window, screenshot with the dialog, OK, click in the main window where the dialog was | V2, then V1 | Sent, with `handle` screenshots and with full-screen ones |
| Screenshot with a dialog, the dialog closes, click on its button | V2, then E2 | Refused, unless an earlier view shows the window behind it at that point |
| Screenshot, the window moves or is minimised, click where it was | V4 | Refused |
| Screenshot, the window moves a little, click | V1 | Refused, `moved` |

### 4.5 When the check itself fails

If the server cannot read a window or its position during the comparison, it sends the input as today. The check must not block an action that nothing speaks against. This does not apply to the check for protected windows.

### 4.6 The error

```json
{
  "ok": false,
  "code": "VisibilityMismatch",
  "message": "Window 264532 has moved or changed its size since the last screenshot, so no mouse input was sent. Take a new screenshot and read the position again.",
  "details": {
    "stale": true,
    "reason": "moved",
    "handle": 264532,
    "seenRect": { "x": 100, "y": 80, "width": 800, "height": 600 },
    "currentRect": { "x": 340, "y": 80, "width": 800, "height": 600 }
  }
}
```

| Reason | `handle` and `relatedWindows` are about | `seenRect`, `currentRect` | What the message advises |
|---|---|---|---|
| `moved` | The window whose position differs | Both | A new screenshot |
| `otherWindow` | The hit window | Left out | A full-screen screenshot, or `handle` for the window the agent means |
| `closed` | The hit window | Left out | A new screenshot |

- `stale: true` tells it apart from the other causes of `VisibilityMismatch`.
- Nothing was sent, so there is no `outcomeUnknown`. With `handle`, the window may have come to the front, as today.

## 5. Cost

One read of the window list per desktop copy, and a few window calls per checked action. No UI Automation call, so it also answers when an application hangs. No input schema changes.

**Clicks that are refused although the agent is right:**

| Case | What helps |
|---|---|
| The agent moves, resizes, minimises or launches a window and works out the position without a screenshot, for example from `list_windows`. That tool makes no view, because it does not show what is inside the window | A new screenshot |
| A window grows by itself, such as a notification | A new screenshot |
| The newest view shows a window in the background, and the agent clicks in the window in front of it from an older view | `handle` |
| A menu, list or tooltip is open and the agent takes a screenshot with `handle`. Such an image does not contain it | `handle`, or a full-screen screenshot |
| A window that keeps moving | A `ref` |

## 6. Non-goals

- **Changed content in a window that has not moved:** scrolling, another tab, a page that finished loading. A second stage could compare the image around the point. That needs measurements first: a caret, a hover effect or the text typed in between must not refuse a click. `frameHash` cannot do it, because in a large image it misses small changes.
- **With `handle`, a new popup of that window over the point.** The existing rule for `handle` counts it as part of the window.
- The end point of a drag, and scenario steps.
- An age limit for screenshots.
- Returning a new screenshot with the error, as Hybrid Computer Use does. It would add an image to an error result.

## 7. Acceptance criteria

The comparison is a function of the views, the point, the hit window and what is read about windows now: open, visible, process id, position and order. These reads and the clock are replaceable, so AC-1 to AC-9 need no real windows. AC-10 and AC-11 run with real windows in CI.

| # | Criterion |
|---|---|
| AC-1 | WHEN no view has the `handle` window (H1), no view contains the point (E1), or no window is at the point THEN the call behaves as before |
| AC-2 | WHEN the position is unchanged (H2, V1) THEN the input is sent, also after other actions, and with `handle` also in a popup |
| AC-3 | WHEN left, top, width or height differs from the newest view that has the window (H3, V1) THEN the reason is `moved`. One test where that view does not contain the point |
| AC-4 | WHEN another window is at the point (V4, V5) THEN the reason is `otherWindow`. One test each for a new dialog, a new list without a title bar, a covering window, and a window that was minimised or moved away |
| AC-5 | WHEN the window seen at the point is closed, hidden or cloaked, its handle belongs to another process, or it was seen elsewhere since THEN the next older view decides (V2). Without one the reason is `closed` (E2), also after a screenshot of an unrelated window |
| AC-6 | WHEN the sequence is main window, dialog, OK, main window THEN the click is sent, with window captures, with desktop copies and with one of each |
| AC-7 | WHEN a window above lets the click through (V3), or the cursor overlay was in the image and is hidden now, THEN the input is sent; WHEN a window from the view is still open but now below the hit window THEN it is refused (V4) |
| AC-8 | WHEN the 21st view is stored THEN the oldest is forgotten; WHEN the image was cropped to a region or written to `outputPath` THEN the view is that of the whole image; WHEN the window is minimised or a read fails THEN the screenshot succeeds without a view |
| AC-9 | WHEN a read during the comparison fails THEN the input is sent; WHEN the state fits again within 200 ms THEN it is sent; WHEN a protected window comes to the point during these 200 ms THEN the error is `TargetNotAllowed` and nothing is sent. A refusal is as in 4.6 without `outcomeUnknown` |
| AC-10 | WHEN a real window moves between a `screenshot` and a `click`, `scroll` or `drag` by coordinates, also a drag to a ref, THEN it gets no mouse input; after a new screenshot it does. Also through `execute_tool`. A point given by a ref and the end point of a drag are not checked |
| AC-11 | WHEN a scenario takes a screenshot, moves the window and clicks a point THEN the click is sent; WHEN the agent took a screenshot before the run THEN the result is the same |
| AC-12 | WHEN the feature is merged THEN tools.md, errors.md, scenarios.md and the server instructions describe it, no input schema has changed, and the pull request states the measured time per screenshot and per click |

## 8. Questions for the owner

| # | Question | Recommendation |
|---|---|---|
| 1 | Check always, or only when the agent passes the id of a screenshot? | **Always.** 56 of 65 calls did not even pass `handle` (section 2). An id would be exact, but agents would rarely send it |
| 2 | Use `VisibilityMismatch` with `stale: true`, or a new error code? | **The existing code.** It already means that the input would not reach the intended window, and agents know the way out |
| 3 | Leave changed content for a second stage? | **Yes.** Comparing windows needs no threshold. Comparing pixels does, and a wrong one refuses good clicks |
