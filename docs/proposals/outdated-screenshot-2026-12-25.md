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
| Point | The `x,y` of `click` and `scroll`, and the start point of `drag`. Not the end of a drag, as for the `handle` check today |
| Hit window | The top-level window that would get the input at the point (`WindowFromPoint`, then its root) |
| Popup | A menu, drop-down list or tooltip that counts as part of a window by the existing rule for `handle` in tools.md |
| Position | Left, top, width and height of `GetWindowRect`, in physical pixels. When a `handle` names a child window, its top-level window counts |
| Window view | What a `screenshot` with `handle` showed, when Windows could capture the window itself (`wgc`, `printWindow`): this window and its position |
| Area view | What a screenshot copied from the desktop showed (`captureMethod: desktop`, with or without `handle`): the copied area and the visible top-level windows that overlap it, topmost first, with their positions. Left out are cloaked and minimised windows, and windows that Windows never sends a click to (`WS_EX_LAYERED` with `WS_EX_TRANSPARENT`), such as the cursor overlay of the server |

## 4. Behaviour

### 4.1 What the server remembers

- **Only `screenshot` makes a view,** also with `outputPath`, with a region, through `execute_tool` and in a scenario step. No other tool result gives a position inside a window. A region does not matter: the view covers the whole window or the whole copied area.
- **One view per window, and one area view.** A newer one replaces the older one of the same kind.
- **A view needs a clear position.** The server reads positions and order before and after the capture. If they differ, if a read fails, or if the window is minimised, it stores no view and forgets the one that this screenshot would have replaced. The screenshot itself still succeeds.
- **Handles, process ids and numbers only.** No image, no title, nothing on disk. All views end with the session, and a view of a closed window is dropped when the next one is stored.
- A handle that now belongs to another process counts as a closed window.

### 4.2 When it checks

The check runs where the `handle` check runs today: after the focus change and before the input. When it would refuse, it tries again for up to 200 ms, because windows may still be settling. The checks for protected windows and for `handle` come first and keep their errors. Calls with a `ref` are not checked, because a ref has its own rules.

### 4.3 With `handle`

The existing check has already made sure that the hit window is the `handle` window or its popup. Take the newest view that contains the `handle` window:

| # | Situation | Result |
|---|---|---|
| H1 | No view contains it | Send, as today |
| H2 | Its position is the same as in the view | Send. Also when the hit window is a popup, or another window was in front at the time of the screenshot |
| H3 | Its position is different | Refuse, reason `moved` |

### 4.4 Without `handle`

Only views that cover the point count: a window view whose stored position contains it, or the area view when its area contains it. Take the newest one and use the first row that fits:

| # | Situation | Result |
|---|---|---|
| P1 | No view covers the point | Send, as today |
| P2 | Window view, and that window is closed | Go on with the next older view that covers the point. If there is none, refuse, reason `closed` |
| P3 | Window view, and the hit window is that window or its popup | Compare the position, see below |
| P4 | Window view, and the hit window is another one | Refuse, reason `otherWindow`. This includes a new dialog, a window that covers the point, and a window that was minimised, moved away or is on another virtual desktop |
| P5 | Area view, and the hit window is in it. Every window that was above it at the point is still above it at the point | Compare the position |
| P6 | Area view, and the hit window is not in it, but is a popup of a window that is | Compare the position of that window |
| P7 | Area view, anything else | Refuse, reason `otherWindow` |

**Compare the position:** take the newest view that contains the window to compare, also one that does not cover the point. If the position is the same, send. If not, refuse with reason `moved`.

Notes:

- **P2** allows a normal sequence: screenshot of the main window, screenshot of its dialog, OK in the dialog, then a click in the main window where the dialog was.
- **P5** also allows overlays that are transparent only in places. They are above the hit window in the view and also now. A window that was above and is now gone was what the agent saw, so P7 refuses.
- **P7, not P2, applies to a closed window in an area view.** The image did not show what was behind it.

### 4.5 When the check itself fails

If the server cannot read a window or its position during the check, it sends the input as today. The check must not block an action that nothing speaks against.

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

| Reason | `handle` | `seenRect` and `currentRect` | What the message advises |
|---|---|---|---|
| `moved` | The window whose position differs | Both | A new screenshot |
| `otherWindow` | The hit window | Left out | A new screenshot, or `handle` if the agent means the window that is there |
| `closed` | The hit window | Left out | A new screenshot |

- `stale: true` tells it apart from the other causes of `VisibilityMismatch`. `details.relatedWindows` is added as for them.
- Nothing was sent, so there is no `outcomeUnknown`. With `handle`, the window may have come to the front, as today.
- In a scenario the step fails. `retry` may repeat it, which sends nothing either.

## 5. Cost

One read of the window list per area view, one position per window view, and a few window calls per checked action. No UI Automation call, so it also answers when an application hangs. No input schema changes.

**Clicks that are refused although the agent is right:**

- The agent moves or resizes a window and works out the new position without a screenshot, for example from `list_windows`. That tool does not count as a view, because it does not show what is inside the window.
- A window grows by itself, such as a notification.
- The newest view shows a window in the background, and the agent clicks in the window in front of it from an older view. Passing `handle` avoids this.

One new screenshot is enough in the first two cases.

## 6. Non-goals

- **Changed content in a window that has not moved:** scrolling, another tab, a page that finished loading. A second stage could compare the image around the point. That needs measurements first: a caret, a hover effect or the text typed in between must not refuse a click. `frameHash` cannot do it, because in a large image it misses small changes.
- The end point of a drag.
- An age limit for screenshots.
- Returning a new screenshot with the error, as Hybrid Computer Use does. It would add an image to an error result.

## 7. Acceptance criteria

The decision is a function of views, the hit window and current positions, so AC-1 to AC-9 are tested without real windows. AC-10 runs with real windows in CI.

| # | Criterion |
|---|---|
| AC-1 | WHEN there is no matching view (H1, P1) THEN the input is sent as before |
| AC-2 | WHEN the window to compare is unchanged (H2, P3, P5, P6) THEN the input is sent, also after other actions and also in its popup |
| AC-3 | WHEN its left, top, width or height differs (H3, and after P3, P5, P6) THEN nothing is sent and the reason is `moved` |
| AC-4 | WHEN another window is at the point (P4, P7) THEN nothing is sent and the reason is `otherWindow`. One test each for a new dialog, a covering window, a minimised window, and a window from an area view that has closed |
| AC-5 | WHEN the window of the newest view is closed or its handle belongs to another process THEN the next older view decides (P2), and without one the reason is `closed` |
| AC-6 | WHEN an overlay that lets the click through is above the hit window in the view and now THEN the input is sent (P5); WHEN the cursor overlay of the server was visible in the view and is hidden now THEN the input is sent too |
| AC-7 | WHEN a position or the order changes during a capture, a read fails, or the window is minimised THEN the screenshot succeeds, no view is stored and the older one of the same kind is forgotten |
| AC-8 | WHEN a read during the check fails THEN the input is sent; WHEN the state fits again within 200 ms THEN it is sent too |
| AC-9 | WHEN a call is refused THEN the error is as in 4.6 without `outcomeUnknown`; WHEN the point is in a protected window THEN it is still `TargetNotAllowed` |
| AC-10 | WHEN a real window moves between a `screenshot` and a `click`, `scroll` or `drag` by coordinates THEN the window gets no mouse input; after a new screenshot it does. Also through `execute_tool` and in a scenario |
| AC-11 | WHEN the feature is merged THEN tools.md, errors.md, scenarios.md and the server instructions describe it, no input schema has changed, and the pull request states the measured time per screenshot and per click |

## 8. Questions for the owner

| # | Question | Recommendation |
|---|---|---|
| 1 | Check always, or only when the agent passes the id of a screenshot? | **Always.** 56 of 65 calls did not even pass `handle` (section 2). An id would be exact, but agents would rarely send it |
| 2 | Use `VisibilityMismatch` with `stale: true`, or a new error code? | **The existing code.** It already means that the input would not reach the intended window, and agents know the way out |
| 3 | Leave changed content for a second stage? | **Yes.** Comparing windows needs no threshold. Comparing pixels does, and a wrong one refuses good clicks |
