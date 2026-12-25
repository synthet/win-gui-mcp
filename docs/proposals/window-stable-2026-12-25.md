# Spec: wait until a window has stopped changing

**Status:** Draft. The questions in section 8 are for the owner. Do not implement it before it is accepted.
**Date:** 2026-12-25
**Phase:** 2
**Related:** [adoption proposal](computer-use-landscape-2026-12-24.md) section 3, feature 2; [`wait_for`](../tools.md#wait_for); [ADR-0002](../adr/0002-operator-gaps.md) (`region-stable`)
**Ticket:** none yet. Near `wgui-2x3n5` and `wgui-4mx5e`, which compare pixels

## 1. Summary

After a click, a window often needs a moment to load. Today an agent has to know what will appear (`element-exists`, `text-visible`) or guess a pause. This adds the `wait_for` condition `window-stable`: it succeeds when the elements of a window have stayed the same for `settleMs`, and says whether anything changed while it waited. The caller does not have to predict the next state.

`region-stable`, which ADR-0002 accepted and nobody has built yet, answers the same question with pixels. Section 8, question 1 is which of the two to build first.

## 2. Users

- **Agents** wait once after an action, then take a snapshot that does not show a half-loaded window.
- **Scenario authors** replace fixed pauses between steps.

As an agent, I want to wait until a list has finished filling, so that I do not act on half of it.

## 3. Interface

No new tool and no new parameter:

```json
{ "handle": 264532, "condition": "window-stable", "settleMs": 400, "timeoutMs": 5000 }
```

```json
{ "ok": true, "condition": "window-stable", "changed": true, "elapsedMs": 1240 }
```

| Field | Meaning |
|---|---|
| `changed` | `true`: a look saw something different from the look before it. `false`: every look saw the same. The change may have finished before the call, **may not have begun yet**, or the action had no effect |

`settleMs` keeps its default of 200 ms. The tool description recommends 400 for this condition, the value HCU uses. `target` is refused with `InvalidArgument`, and so is a `timeoutMs` that is not longer than `settleMs`. Other parameters that do not belong to the condition are ignored, as today.

## 4. Behaviour

### 4.1 What is compared

| Part | Compared | Left out |
|---|---|---|
| Windows of the same application | Which ones exist, their titles, and which of them is in front, or none | Windows of other applications, also when one takes the foreground. Classic tooltips, menu shadows and the cursor overlay. Tooltips of WPF and WinUI look like any other window, so they count |
| Elements of `handle` | Role, name, AutomationId, value, enabled, toggle, selection and expand state, number and order | Keyboard focus, position and size |

- The elements are those of a `snapshot` with `detail: "control"`, without offscreen ones. Scrolling, or a new window size, can bring other elements on screen. That is a change.
- An element that could not be read is compared as `incomplete`, like any other state. One that can never be read does not keep the wait from ending.
- A window that is only minimised or restored has neither opened nor closed, as in [`effect`](action-effects-2026-12-24.md).
- **Not seen:** pixels, so a canvas, a video or an application without a UIA tree looks stable at once. Text that an application gives only through TextPattern. The content of a password field, which is not read. The elements of a minimised window.
- **Dialogs:** a dialog that opens is a change, but its elements are not watched. To wait until it has loaded, pass its handle, which `effect.opened` and `get_active_modal` give.

### 4.2 When it ends

- Looks that show the same form a run. A look that shows something else starts a new run.
- It succeeds when a run has at least two looks, and at least `settleMs` lie between the end of its first look and the start of its last one.
- The pause between two looks is 150 ms, or as long as the last look took if that was longer. So a large window is not read without a break, and a wait needs at least three times the length of one look. The other conditions keep their pauses of 50 to 500 ms.
- A look that fails as a whole ends the run. The wait goes on.

### 4.3 Errors

| Situation | Result |
|---|---|
| No run was long enough by `timeoutMs`, for example because of a clock or a progress bar | `Timeout` with `details.changed`, `details.looks` (how many) and `details.lookMs` (length of the longest), so that the caller can tell a restless window from a slow one |
| The application blocks a look for 15 s | `Timeout` from the call limit, as for every tool, also when `timeoutMs` is shorter. All refs are stale then ([data-model.md](../data-model.md)) |
| The window closes | `WindowGone`, as for the other conditions |

### 4.4 Refs and cost

- Waiting must not cost the agent its refs. The looks give no refs and leave the current snapshot as it is, unlike `element-exists`, which takes a new snapshot when it succeeds.
- [LESSONS_LEARNED.md](../LESSONS_LEARNED.md) warns against full snapshots in wait loops. A look costs about as much as a snapshot. Reading children in one call ([#93](https://github.com/synthet/win-gui-mcp/pull/93)) makes that about three times cheaper, and the pause above limits the load to half of the time. AC-12 asks for the measured cost.

## 5. Differences from HCU

HCU's [`settle`](https://github.com/microsoft/Hybrid-Computer-Use/blob/3dce91a97018837ea4bf5522924e6851ec2cb4a0/computer-use/internal/core/ax_wait_settle.go#L15) compares with a look taken before the action, fails when nothing changed, and passes with a note when the window never stops changing.

- **Before the action:** HCU runs the action and the wait in one batch, so it knows when to look first. Here they are two calls. Looking before every action would slow down every action for the few that are followed by a wait. For windows that opened or closed, `effect` already answers what the action changed.
- **Nothing changed** is therefore no failure here: a quick change is over before the wait begins.
- **Never quiet** is a `Timeout` here, as with `file-stable` and `region-stable`, so one rule covers all of them.
- **Other windows:** HCU compares the windows of all applications, goes on in the window that gets the focus, and counts a pixel change that the action reported. This spec does none of the three.

## 6. Non-goals

- Comparing pixels (`region-stable`, `region-changed`, `frameHash`).
- Saying what changed in the elements. That belongs to snapshot diffs (feature 4).
- An option on the action tools that waits after the action.
- UI Automation events. [architecture.md](../architecture.md), [phases.md](../phases.md) and [events.md](../requirements/modules/events.md) plan them for waits in general. They could later replace the pause between looks; this condition does not need them.

## 7. Acceptance criteria

| # | Criterion |
|---|---|
| AC-1 | WHEN every look shows the same THEN the call succeeds with `changed: false` as soon as the rule in 4.2 is met |
| AC-2 | WHEN a look shows that an element appeared, disappeared or changed its name, value or state, and the following looks are the same, THEN it succeeds with `changed: true`, and the run that ends the wait starts at or after that look |
| AC-3 | WHEN one look shows a change and the next one shows the first state again THEN `changed` is `true` |
| AC-4 | WHEN the looks keep changing THEN the call fails with `Timeout` at `timeoutMs`, with `changed: true`, `looks` and `lookMs` |
| AC-5 | WHEN only the keyboard focus or the position of elements changes and the same elements are on screen, or another application opens a window or takes the foreground from a window that is not of this application, THEN that is not a change |
| AC-6 | WHEN looks fail THEN the call does not succeed before the rule in 4.2 is met by looks that did not fail |
| AC-7 | WHEN the application blocks a look THEN the call ends with `Timeout` after at most the call limit, never with success |
| AC-8 | WHEN the call ends in any way except AC-7 THEN refs from before are still valid and `find_element` still searches the same snapshot |
| AC-9 | WHEN the window closes THEN the call fails with `WindowGone`. WHEN it has a password field THEN its content is neither read nor compared |
| AC-10 | WHEN a look takes longer than 150 ms THEN the pause before the next is at least as long as that look |
| AC-11 | WHEN `target` is passed, or `timeoutMs` is not longer than `settleMs`, THEN the call fails with `InvalidArgument` and nothing is read. WHEN `settleMs` is 0 THEN two equal looks are enough |
| AC-12 | WHEN the feature is merged THEN tools.md, errors.md, the server instructions and the tool surface file describe it, including what it does not see, and the pull request states the measured time of one look for a small and a large window |
| AC-13 | WHEN it runs through `execute_tool` or in a scenario step THEN it behaves the same, and counts as read-only |

AC-1 to AC-6, AC-10 and AC-11 are tested with a fake clock and made-up looks. AC-7 needs a provider that blocks, as in `HungAppTests`. AC-5 also needs a real window, because made-up looks cannot show which elements are on screen. Those run in CI.

## 8. Questions for the owner

| # | Question | Recommendation |
|---|---|---|
| 1 | Build this first, or `region-stable` (`wgui-4mx5e`, `wgui-2x3n5`)? | `region-stable`. It is accepted, two of our own sessions needed it, and it also works where agents click by coordinates because there is no useful UIA tree (282 of 321 clicks in our transcripts used coordinates). Its weak spot is a small change in a large window, which the coarse hash may miss. Then decide whether this one is still needed |
| 2 | Is "nothing changed" a success with `changed: false`, or an error as in HCU? | Success. The server cannot know whether the change was over before the call, or has not begun |
| 3 | Is "never quiet" a `Timeout`, or a success with a note as in HCU? | `Timeout`, as with the other waits. The agent sees `changed: true` and can go on |
| 4 | Do windows of other applications count? | No. They say nothing about this window, and `effect` lists them after an action |
