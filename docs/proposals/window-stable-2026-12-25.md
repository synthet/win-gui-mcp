# Spec: wait until a window has stopped changing

**Status:** Draft. The questions in section 8 are for the owner. Do not implement it before it is accepted.
**Date:** 2026-12-25
**Phase:** 2
**Related:** [adoption proposal](computer-use-landscape-2026-12-24.md) section 3, feature 2; [`wait_for`](../tools.md#wait_for); [ADR-0002](../adr/0002-operator-gaps.md) (`region-stable`)
**Ticket:** none yet. Near `wgui-2x3n5` and `wgui-4mx5e`, which compare pixels

## 1. Summary

After a click, a window often needs a moment to load. Today an agent has to know what will appear (`element-exists`, `text-visible`) or guess a pause. This adds the `wait_for` condition `window-stable`: it succeeds when the content of a window has stayed the same for `settleMs`, and says whether anything changed while it waited. The caller does not have to predict the next state.

## 2. Users

- **Agents** wait once after an action, then take a snapshot that does not show a half-loaded window.
- **Scenario authors** replace fixed pauses between steps.

As an agent, I want to wait until the dialog has finished loading, so that I do not act on a list that is still filling.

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
| `changed` | `true`: something was different from the first look. `false`: nothing changed during the call. The change may have finished before the call, or the action had no effect |

`settleMs` keeps its default of 200 ms. The tool description recommends 400 for this condition, the value HCU uses. `target` and the region parameters are refused with `InvalidArgument`.

## 4. Behaviour

### 4.1 What is compared

| Part | Compared | Left out |
|---|---|---|
| Windows of the same application, and the foreground window | Opened, closed, title, which one is in front | Windows of other applications, tooltips, menu shadows and the cursor overlay |
| Elements of `handle` | Role, name, AutomationId, value, enabled, toggle, selection and expand state, number and order | Keyboard focus, position and size: they change without new content |

- The elements are those of a `snapshot` with `detail: "control"`, without offscreen ones.
- The content of a password field is not read. A change in it is not seen.
- **Pixels are not compared.** A canvas, a video or an application without a UIA tree looks stable at once. `region-stable` is for those.

### 4.2 When it ends

- The first look is the reference. The next ones follow after 150 ms, or after as long as the last look took, whichever is longer, so that a large window is not read without pause.
- It succeeds when all looks of the last `settleMs` were the same, and there were at least two.
- A look that fails does not count as "the same": the quiet time starts again. A window that hangs is therefore never stable.
- A dialog that opens is a change. The call goes on watching `handle`, not the dialog.

### 4.3 Errors

| Situation | Result |
|---|---|
| Still changing at `timeoutMs`, for example a clock or a progress bar | `Timeout` with `details.changed: true` |
| Could not be read, or not twice, before `timeoutMs` | `Timeout` with `details.changed` as far as known, and `relatedWindows` as today |
| The window closes | `WindowGone`, as for the other conditions |

### 4.4 Refs

Waiting must not cost the agent its refs. The looks give no refs and leave the current snapshot as it is, unlike `element-exists`, which takes a new snapshot today.

## 5. Differences from HCU

HCU's [`settle`](https://github.com/microsoft/Hybrid-Computer-Use/blob/3dce91a97018837ea4bf5522924e6851ec2cb4a0/computer-use/internal/core/ax_wait_settle.go#L15) compares with a look taken before the action, fails when nothing changed, and passes with a note when the window never stops changing.

- **Before the action:** HCU runs the action and the wait in one batch, so it knows when to look first. Here they are two calls. Looking before every action would slow down every action for the few that are followed by a wait. For windows that opened or closed, `effect` already answers what the action changed.
- **Nothing changed** is therefore no failure here: a quick change is over before the wait begins.
- **Never quiet** is a `Timeout` here, as with `file-stable` and `region-stable`, so one rule covers all of them.

## 6. Non-goals

- Comparing pixels (`region-stable`, `region-changed`, `frameHash`).
- Saying what changed in the elements. That belongs to snapshot diffs (feature 4).
- An option on the action tools that waits after the action.
- UI Automation events. Applications send them unreliably; polling gives the same answer for all of them.

## 7. Acceptance criteria

| # | Criterion |
|---|---|
| AC-1 | WHEN nothing changes THEN the call succeeds with `changed: false` at the first look at or after `settleMs` |
| AC-2 | WHEN an element appears, disappears or changes its name, value or state during the wait, and then nothing changes for `settleMs`, THEN it succeeds with `changed: true`, not earlier than `settleMs` after the last change was seen |
| AC-3 | WHEN the content changes and returns to what it was THEN `changed` is `true` |
| AC-4 | WHEN the content keeps changing THEN the call fails with `Timeout` at `timeoutMs` and `details.changed: true` |
| AC-5 | WHEN only the keyboard focus, the position or the size changes, or another application opens a window, THEN that is not a change |
| AC-6 | WHEN the application hangs THEN the call ends with `Timeout`, never with success |
| AC-7 | WHEN the window closes THEN the call fails with `WindowGone` |
| AC-8 | WHEN the call ends, in any way, THEN refs from before are still valid and `find_element` still searches the same snapshot |
| AC-9 | WHEN the window has a password field THEN its content is neither read nor compared |
| AC-10 | WHEN one look takes longer than 150 ms THEN the pause before the next is at least as long as that look |
| AC-11 | WHEN `target` or a region parameter is passed THEN the call fails with `InvalidArgument` |
| AC-12 | WHEN it runs through `execute_tool` or in a scenario step THEN it behaves the same, and counts as read-only |
| AC-13 | WHEN the feature is merged THEN tools.md, errors.md and the server instructions describe it, including that it does not see pixels, and the pull request states the measured time of one look for a small and a large window |

AC-1 to AC-6 and AC-10 are tested with a fake clock and made-up looks. Real windows run in CI.

## 8. Questions for the owner

| # | Question | Recommendation |
|---|---|---|
| 1 | Is "nothing changed" a success with `changed: false`, or an error as in HCU? | Success. The server cannot know whether the change was over before the call |
| 2 | Is "never quiet" a `Timeout`, or a success with a note as in HCU? | `Timeout`, as with the other waits. The agent sees `changed: true` and can go on |
| 3 | Do windows of other applications count? | No. A notification of another program would keep the wait from ending. `effect` lists them after an action |
| 4 | Build this before `region-stable` (`wgui-2x3n5`)? | Yes. It needs no screenshot hash and covers most applications. `region-stable` stays accepted for the rest |
