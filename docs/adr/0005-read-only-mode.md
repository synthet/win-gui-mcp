# ADR-0005: Read-only mode

**Status:** Accepted, 2026-12-25
**Accepts:** [proposals/read-only-mode-2026-12-25.md](../proposals/read-only-mode-2026-12-25.md)
**Ticket:** none yet

## Context

Some tasks only need to look at windows. Today only the client's permission rules can stop such a server from clicking, and a client that allows `execute_tool` or `run_scenario` allows every tool.

## Decision

1. **`WINGUI_READ_ONLY=1` makes the server read-only.** It is read once, at the start. An unknown value also turns the mode on.
2. **Every tool that is marked as writing in the tool catalog is refused** with `WritesNotAllowed`, also through `execute_tool` and in scenarios. `execute_tool` has that mark too, but stays usable for the tools that read. Write steps of other hosts in a scenario are refused as well.
3. **Refused tools are missing from `tools/list`.** The refusal is what protects; the shorter list is for convenience.
4. **`tools.md` changes together with the code,** in one pull request. From then on it is the authority; the specification stays as the reasoning behind it.

## Choices

*Decided by:* **owner** means the owner chose it when asked on 2026-12-25. **author** means the author of this ADR chose it, and the owner may change it.

| Question | Decision | Why | Decided by |
|---|---|---|---|
| Files | `screenshot` with `outputPath` and scenario receipts are still written | They stay in their own folders. The mode is about apps, not about the disk | owner |
| Tool list | Without the refused tools | The agent does not try them | owner |
| `focus_window`, `scroll`, `expand` | Count as writing | They change what the user sees and where the keys go | author |
| Error | The existing `WritesNotAllowed` with its own message | Scenarios already stop on it. The message must not advise `allowWrites` | author |
| Paused runs with `allowWrites` | Refused before the token is used | The user can still resume them on a normal server | author |
| New runs with `allowWrites` | Refused at once, except dry runs | Such a run could pause and then not be resumed | author |
| Dry runs | `execute_tool` refuses them for tools that write, scenarios allow them | The first should say what the real call does, the second checks a file | author |

## Consequences

- Minimised windows, and content that needs scrolling or expanding, may be out of reach.
- The mode is no boundary against an agent that has a shell.
- Other hosts of `WinGuiMcp.Core` have to check the mode in their own tools.
- Switching off single tools is not part of this.
