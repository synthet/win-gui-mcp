---
trigger: always_on
description: "WinGuiMcp product overview, architecture, and Phase 1 scope"
---

# WinGuiMcp overview

## Product

WinGuiMcp is an MCP server for **Playwright-style Windows desktop automation**:

- Agents receive **accessibility snapshots** with stable element refs (`w1e42`).
- Actions use **UIA control patterns** first; SendInput at bbox center is fallback only.
- Primary perception is **structured text trees**, not screenshots.

## Stack

- .NET 10, FlaUI 5 (UIA3), `ModelContextProtocol` SDK, stdio transport
- Modules per [docs/architecture.md](../../docs/architecture.md): `Transport/`, `Tools/`, `Session/`, `Perception/`, `Action/`, `Capture/`, `Platform/`

## Status

The Phase 1 tools and many later ones are implemented; the Phase 1 gate passed on 2026-12-25. [docs/tools.md](../../docs/tools.md)
marks what exists, [docs/phases.md](../../docs/phases.md) holds the gates. Agents never run the Windows Settings
gate: it is a manual check by the operator.

## Agent entry points

- [AGENTS.md](../../AGENTS.md) — commands, build, MCP setup
- [docs/README.md](../../docs/README.md) — spec reading order
- `/implement-tool` — add one tool from [docs/tools.md](../../docs/tools.md)
