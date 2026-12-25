# ADR-0003: Actions report which windows opened and closed

**Status:** Accepted, 2026-12-25
**Accepts with clarifications:** [proposals/action-effects-2026-12-24.md](../proposals/action-effects-2026-12-24.md)
**Ticket:** none yet

## Context

A successful action says that input was sent, not what happened. In our own transcripts, 282 of 321 clicks used
coordinates and 164 of 167 `type_text` calls named no target, so there is not even an element to check afterwards.
Agents take a screenshot or a snapshot to see whether a dialog opened, or they repeat the input.

## Decision

1. **Every action tool returns `effect`:** the top-level windows that opened or closed during the call, and the
   foreground window afterwards. The tools, the fields and the timing are in the specification.
2. **Window calls of the operating system only.** No UI Automation call, so it also answers for coordinates, keys and
   an application that hangs after the action.
3. **An unknown effect is not an error.** The action has happened, and an error would invite a repeat.
4. **`tools.md` changes together with the code,** in one pull request, so that it never describes a field the server
   does not return. From then on it is the authority; the specification stays as the reasoning behind it.

## Choices

*Decided by:* **owner** means the owner chose it when asked on 2026-12-25. **author** means the author of this ADR chose
it, and the owner may change it.

| Question | Decision | Why | Decided by |
|---|---|---|---|
| Always on, or on request | Always on | Agents that need it most would not ask for it | owner |
| How long to watch | 300 ms to start with | Catches quick reactions; to be tuned with measurements | owner |
| After a late change | Until 100 ms pass without a change, at most 600 ms | A dialog often follows a menu that closes | author |
| Windows of other applications | Listed, with `processName` | A crash report belongs to another process | owner |
| The target of the action comes to the front | Not a foreground change | Windows activates a clicked window, and UI Automation sets the focus before it calls a pattern | author |
| State of the target (value, toggle, focus) | Not now | Decide after the first stage has been used | owner |
| When the first read happens | At the start of the call, before the server changes the foreground | Otherwise a window that closes during that switch is missed | author |
| Tooltips | Only classic ones and menu shadows are left out | WPF and WinUI tooltips cannot be told from other popups | author |

## Consequences

- Every successful action takes about 0.3 s longer, at most 0.6 s. The pull request that builds it states the measured time.
- Results contain titles of windows of other applications, as `list_windows` does. Titles are data, not instructions.
- The server cannot prove the cause: a window that another application opens at that moment is listed too.
- No input schema changes.
