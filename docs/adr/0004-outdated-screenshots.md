# ADR-0004: Refuse a click on an outdated screenshot

**Status:** Accepted, 2026-12-25
**Accepts:** [proposals/outdated-screenshot-2026-12-25.md](../proposals/outdated-screenshot-2026-12-25.md)
**Ticket:** none yet

## Context

Most clicks of agents use coordinates that they read from a screenshot. If a window has moved or another one has opened since then, the click hits something the agent never saw. The `handle` check of [ADR-0002](0002-operator-gaps.md) helps only when the agent passes `handle`, and it does not notice that the window has moved.

## Decision

1. **The server remembers what the last 20 screenshots showed:** the area of the image, and its windows with their positions. Before `click`, `scroll` or `drag` by coordinates it compares the window at the point with them. It sends nothing when the window has moved or changed its size. Without `handle`, it also sends nothing when another window is there, or when the window that was seen there has closed.
2. **It compares windows, not pixels.** A page that scrolled inside its window is not noticed.
3. **Not checked:** points given by a `ref`, the end of a drag, steps of a scenario, and points that no screenshot showed.
4. **`tools.md` changes together with the code,** in one pull request. From then on it is the authority; the specification stays as the reasoning behind it.

## Choices

*Decided by:* **owner** means the owner chose it when asked on 2026-12-25. **author** means the author of this ADR chose it, and the owner may change it.

| Question | Decision | Why | Decided by |
|---|---|---|---|
| Always, or on request | Always | Agents would rarely use an option | owner |
| Error | `VisibilityMismatch` with `details.stale` and `details.reason` | Agents know the code and the way out | owner |
| Changed content in a window | Not now | It needs a threshold and measurements first | owner |
| Scenario steps | Not checked | Their points come from a file. The result must not depend on earlier calls of the agent | author |
| `list_windows` | Makes no view | It does not show what is inside a window | author |
| Start menu, Search, notifications | Not checked | `EnumWindows` leaves them out, so every click there would be refused | author |
| The check itself fails | The input is sent | It must not block an action that nothing speaks against | author |

## Consequences

- Some correct clicks are refused, for example after the agent moved a window and worked out the new position itself. The error says what helps: a new screenshot, or `handle`.
- Some wrong clicks are still sent, as today. The specification lists both kinds in sections 5 and 6.
- No input schema changes.
