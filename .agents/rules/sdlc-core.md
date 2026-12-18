---
trigger: always_on
description: "Core SDLC expectations for all agent work in this repo"
---

# SDLC core

Read root **AGENTS.md** first when present; it overrides generic guidance for commands, layout, and boundaries.

## Execution

- **Unclear requests first.** Name what is ambiguous, and the simpler option if there is one, before coding.
- **Change only what was asked.** Mention unrelated problems or dead code instead of fixing them.
- **Define the check first.** Turn the task into something you can verify, such as a failing test, before looping.
- **Run** `dotnet build WinGuiMcp.sln` before claiming work is complete; if tests exist, run `dotnet test` too. If they cannot run, say why.
- **Do not** commit secrets, API keys, or `.env` files with real credentials.

## Communication

- Use proper **code citations** when referencing existing code (line-range blocks with path).
- Keep explanations proportional to task complexity.
