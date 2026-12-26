# ADR-0007: Long names and values are shortened

**Status:** Accepted, 2026-12-26
**Accepts:** task T-1 of [proposals/adoption-next-2026-12-26.md](../proposals/adoption-next-2026-12-26.md)
**Ticket:** none yet

## Context

`get_text` returns long text in parts ([ADR-0006](0006-get-text-pages.md)), but `snapshot`, `snapshotDelta`, `find_element` and `get_properties` returned every name and value whole. One text box with a long document, or a label with a whole article as its name, filled the agent's context with a call that only asked what is in the window.

## Decision

1. **A name or value in a `snapshot` or `snapshotDelta`, and the name in a `find_element` result, has at most 1,000 characters.** `get_properties` returns at most 10,000 characters of the value, as `get_text` does.
2. **`fullLength` names each shortened field and says how long it is.** It is missing when nothing was shortened, so other results stay as they were.
3. **Only results are shortened.** The server keeps the whole texts, and `find_element` and `wait_for` compare with them.
4. **`tools.md` changes together with the code,** in one pull request. From then on it is the authority.

## Choices

*Decided by:* **owner** means the owner accepted it on 2026-12-26. **author** means the author of this ADR chose it, and the owner may change it.

| Question | Decision | Why | Decided by |
|---|---|---|---|
| Limits | 1,000 characters in a tree, 10,000 for the value in `get_properties` | A tree has many elements. `get_properties` asks for one | owner |
| Mark | A field of its own, `fullLength` | `states: ["truncated"]` already means that children were left out | author |
| Name in `get_properties` | Stays whole | `get_text` gives the text or the value first, so a long name could not be read otherwise | author |
| Position to read on from | None | `get_text` may read another source than `value`, so the caller starts there at 0 | author |
| Argument for another limit | None | `get_text` and `get_properties` give the rest | author |
| Scenario secrets | The piece of a secret that is left at the end of a shortened field is hidden too | As in ADR-0006 | author |

## Consequences

- An agent, a scenario or another host of `WinGuiMcp.Core` that read a long value from a tree gets its first part now. It has to use `get_text`.
- Text typed at the end of a long field is not in the snapshot after it. The server instructions say so, because an agent could type it again.
- A shortened name is not the name of the element. `element-gone` and an `exact` search with it do not find the element.
- `inspect_at` still returns the whole name, and window titles are not shortened.
