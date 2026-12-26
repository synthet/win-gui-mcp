# ADR-0006: Long text in parts

**Status:** Accepted, 2026-12-26
**Accepts:** [proposals/get-text-pages-2026-12-26.md](../proposals/get-text-pages-2026-12-26.md)
**Ticket:** none yet

## Context

`get_text` returns the whole text of an element. One call on a long document fills the agent's context, and the agent cannot ask for less.

## Decision

1. **`get_text` returns the first 10,000 characters by default** and marks a cut text with `truncated: true`, `total` and `nextStart`.
2. **`start` and `limit` read any other part.** `limit` has no upper bound.
3. **Short texts keep their result.** Without the new arguments nothing is added to it.
4. **`tools.md` changes together with the code,** in one pull request. From then on it is the authority; the specification stays as the reasoning behind it.

## Choices

*Decided by:* **owner** means the owner chose it when asked on 2026-12-26. **author** means the author of this ADR chose it, and the owner may change it.

| Question | Decision | Why | Decided by |
|---|---|---|---|
| Default for long text | First part, then more on request | A long document does not fill the context by surprise | owner |
| Size of a part | 10,000 characters | About 2,500 tokens of English text | author |
| Where to cut | In the server, after a full read | Gives `total`, and treats all sources alike | author |
| Copy between calls | None | A stored copy can be outdated. A changed `total` shows most changes | author |
| Unreadable `start` or `limit` | `InvalidArgument` through `execute_tool` and in scenarios. In a direct call the MCP SDK reads or refuses it | Ignoring it would repeat the first part without a sign | author |
| Scenario secrets | The piece of a secret that a cut leaves in a part is hidden too | Otherwise the new default would weaken what scenarios promise | author |

## Consequences

- Agents, scenarios and other hosts that need a whole long text must ask for it. An assertion that a text is absent can pass wrongly on a cut text.
- Each part takes as long as a full read.
- Parts of a text that keeps changing may not fit together. One call with a high `limit` gives a consistent text.
- `snapshot` and `get_properties` still return long values whole. *Changed on 2026-12-26 by [ADR-0007](0007-long-fields.md).*
