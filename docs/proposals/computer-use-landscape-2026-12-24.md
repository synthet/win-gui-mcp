# Proposal: what to adopt from other computer-use projects

**Status:** Proposed. Nothing here is normative until an ADR accepts it.
**Date:** 2026-12-24
**Related:** [phases.md](../phases.md), [tools.md](../tools.md), [ADR-0002](../adr/0002-operator-gaps.md), [agent transcript findings](../research/agent-transcript-findings-2026-11.md)

## 1. Summary

Two landscape surveys of open-source computer-use servers and agents were taken as leads and checked against the projects' own repositories on 2026-12-24. Links below point to the commits that were read. The projects were read, not run, and their numbers are their own unless stated otherwise.

- **Reporting what an action changed** is the most useful idea. In our own transcripts, 282 of 321 clicks used coordinates and 164 of 167 `type_text` calls named no target. Both kinds of call say little about their result today.
- **New features wait for the Phase 1 gate** (`wgui-mkgfd`), as the owner decided on 2026-12-24. Section 3 lists them in order.
- **The comparison also exposed defects in our own code.** Their fixes are separate pull requests (section 2).

The two most useful sources are [Hybrid-Computer-Use](https://github.com/microsoft/Hybrid-Computer-Use) (HCU), whose Windows part is C# with FlaUI like ours, and [agent-desktop](https://github.com/vercel-labs/agent-desktop), which publishes measurements of Windows UI Automation.

## 2. Defects found on the way

The table describes `main` before the linked fixes.

| Defect | Lesson from | Pull request |
|---|---|---|
| `includeSnapshot` was ignored for keys, coordinates and text without a `ref` | HCU reports a result for every kind of action | [#64](https://github.com/synthet/win-gui-mcp/pull/64) |
| `element-gone` succeeded for a hung window | [agent-desktop](https://github.com/vercel-labs/agent-desktop/blob/433a9ca3624e44ebdd56827e9b5017fb19803a32/docs/solutions/runtime-errors/a-wait-for-closed-right-after-the-opener-is-satisfied-falsely.md#L28): "not visible yet" and "closed" are different states | [#63](https://github.com/synthet/win-gui-mcp/pull/63), `wgui-z02va` |
| Snapshots hid what they could not read, and a failed password check counted as "not a password" | [HCU](https://github.com/microsoft/Hybrid-Computer-Use/blob/3dce91a97018837ea4bf5522924e6851ec2cb4a0/docs/MCP.md#L513) marks incomplete reads | [#65](https://github.com/synthet/win-gui-mcp/pull/65) |
| Refs replaced by a newer snapshot were "not found" without `stale` | [agent-browser](https://github.com/vercel-labs/agent-browser/blob/335ab46ba904ae5f899f7024edbcd93d2464e705/skill-data/core/references/snapshot-refs.md#L104) never reuses an old ref and names the removed ones | [#66](https://github.com/synthet/win-gui-mcp/pull/66), `wgui-9c1tl` |
| `get_text` gave out the content of a password field, and `wait_for` with `value-equals` confirmed a guess | Our own rule for snapshots | [#68](https://github.com/synthet/win-gui-mcp/pull/68) |

Found at the same time, decided and fixed on 2026-12-25:

| Gap | Now | Pull request |
|---|---|---|
| Snapshots read the tree without a cache | The children of an element come with their properties in one call. Measured on a taskbar with 40 elements: 92 ms instead of 319 ms. Windows with one element take as long as before | [#93](https://github.com/synthet/win-gui-mcp/pull/93) |
| A coordinate click with `handle` did not check which window lies under the point | `VisibilityMismatch`, and nothing is sent. Popups of the window are allowed | [#89](https://github.com/synthet/win-gui-mcp/pull/89) |
| `find_element` returned the first of several matches without saying so | The result has `matchCount` | [#90](https://github.com/synthet/win-gui-mcp/pull/90) |
| Refs of a closed window were not dropped | Dropped at the start of the next call | [#91](https://github.com/synthet/win-gui-mcp/pull/91) |
| `close_window` could ask twice after an unclear error | It asks once | [#92](https://github.com/synthet/win-gui-mcp/pull/92), `wgui-4sbj9` |

Still open:

| Gap | What to decide |
|---|---|
| `element-gone` needs the exact name, while `element-exists` accepts a part of it. So `Loading` is "gone" while `Loading 45%` is on screen | The owner kept exact names on 2026-12-24, because partial ones cause false timeouts. An explicit match option could serve both |

**About the cache.** [agent-desktop](https://github.com/vercel-labs/agent-desktop/blob/433a9ca3624e44ebdd56827e9b5017fb19803a32/probes/windows/FINDINGS.md#L108) measured 2.69x for one Explorer window, but a slowdown for [classic Notepad](https://github.com/vercel-labs/agent-desktop/blob/433a9ca3624e44ebdd56827e9b5017fb19803a32/probes/windows/FINDINGS.md#L109). [HCU](https://github.com/microsoft/Hybrid-Computer-Use/blob/3dce91a97018837ea4bf5522924e6851ec2cb4a0/computer-use/native/windows/ComputerUse.Windows.Runtime/UiaSnapshotCache.cs#L98) reads node by node, because one request for a whole subtree kept LibreOffice Calc busy for a long time. So #93 also asks node by node. `IsPassword` and the text of a field are not cached, because a failed read could make a password field look like a plain one. A large window has not been measured yet.

## 3. Adopt after the gate

In this order. "Port" means the code can be reused with its licence notice, "idea" means write our own.

| # | Feature | Source | What it means here | Reuse | Ticket |
|---|---|---|---|---|---|
| 1 | Report what each action changed | HCU [`effect:` and `windows:` lines](https://github.com/microsoft/Hybrid-Computer-Use/blob/3dce91a97018837ea4bf5522924e6851ec2cb4a0/computer-use/internal/core/ax_act_report.go#L15) | First windows opened or closed and the foreground before and after, because that also works for coordinates, keys and apps without a UIA tree. Then the target's own state | idea (Go) | part of `wgui-ramlc` |
| 2 | Wait until the UI settles | HCU [`ax_wait_settle.go`](https://github.com/microsoft/Hybrid-Computer-Use/blob/3dce91a97018837ea4bf5522924e6851ec2cb4a0/computer-use/internal/core/ax_wait_settle.go#L30) | Something changed and then stayed the same for 0.4 s. If nothing changed, say so | idea (Go) | near `wgui-2x3n5`, `wgui-4mx5e` |
| 3 | Refuse a click on an outdated screenshot | HCU [`gui_frame_stale`](https://github.com/microsoft/Hybrid-Computer-Use/blob/3dce91a97018837ea4bf5522924e6851ec2cb4a0/docs/ARCHITECTURE.md#L318) | Send nothing when the window under the point changed since the capture | idea | builds on #61 |
| 4 | Refs that survive a new snapshot, then diffs | [agent-browser](https://github.com/vercel-labs/agent-browser/blob/335ab46ba904ae5f899f7024edbcd93d2464e705/skill-data/core/references/snapshot-refs.md#L104), HCU | Changes the ref contract in [data-model.md](../data-model.md), so it needs an ADR | idea | none |
| 5 | Text in pages, smaller snapshots | HCU [`WindowsTextRead.cs`](https://github.com/microsoft/Hybrid-Computer-Use/blob/3dce91a97018837ea4bf5522924e6851ec2cb4a0/computer-use/native/windows/ComputerUse.Windows.Runtime/WindowsTextRead.cs), Windows-MCP [500-element cap](https://github.com/CursorTouch/Windows-MCP/blob/0490ca950105391a52e158a189b4563be161d3d2/src/windows_mcp/tree/budget.py#L22) | `get_text` has no limit today. A cap must say that it cut something | idea | text: none; snapshots: `wgui-8f7yq` |
| 6 | Read-only mode and tool exclusion | Windows-MCP [`--exclude-tools`](https://github.com/CursorTouch/Windows-MCP/blob/0490ca950105391a52e158a189b4563be161d3d2/README.md#L528), Cua [permission modes](https://github.com/trycua/cua/blob/cf00a0a52681252531626477c242f5c0b77fdf66/libs/cua-driver/README.md#L91) | Must also cover `execute_tool` and scenario steps, or it can be bypassed | idea | none |
| 7 | Action log with secrets removed | agent-desktop [`trace_sanitize.rs`](https://github.com/vercel-labs/agent-desktop/blob/433a9ca3624e44ebdd56827e9b5017fb19803a32/crates/core/src/trace/trace_sanitize.rs) | Trajectory logging is already planned for Phase 2. Redact before writing | idea | none |
| 8 | Window identity: handle plus process start time | HCU [`WindowsProcessIdentity.cs`](https://github.com/microsoft/Hybrid-Computer-Use/blob/3dce91a97018837ea4bf5522924e6851ec2cb4a0/computer-use/native/windows/ComputerUse.Windows.Runtime/WindowsProcessIdentity.cs) | Detects a handle that another process has taken over. The same process can reuse a handle too, so this needs a second check, as in HCU's [`WindowsWindowIdentityPolicy.cs`](https://github.com/microsoft/Hybrid-Computer-Use/blob/3dce91a97018837ea4bf5522924e6851ec2cb4a0/computer-use/native/windows/ComputerUse.Windows.Runtime/WindowsWindowIdentityPolicy.cs) | port | near `wgui-ramlc` |
| 9 | Several steps in one call | HCU, [up to 64](https://github.com/microsoft/Hybrid-Computer-Use/blob/3dce91a97018837ea4bf5522924e6851ec2cb4a0/README.md#L37) | Last: it needs feature 1, and scenarios already cover part of it | idea | none |

**Built so far:** the first stage of feature 1, windows and foreground ([#82](https://github.com/synthet/win-gui-mcp/pull/82), [ADR-0003](../adr/0003-action-effects.md)), and feature 2 for images, without saying whether anything changed ([#97](https://github.com/synthet/win-gui-mcp/pull/97), `region-stable` and `region-changed` in [tools.md](../tools.md#wait_for)), and feature 3 ([#102](https://github.com/synthet/win-gui-mcp/pull/102), [ADR-0004](../adr/0004-outdated-screenshots.md)). The read-only mode of feature 6 is built too ([ADR-0005](../adr/0005-read-only-mode.md)); switching off single tools is not. The text part of feature 5 has a specification ([ADR-0006](../adr/0006-get-text-pages.md)). Feature 2 on the UI Automation tree is still a draft specification in an open pull request ([#95](https://github.com/synthet/win-gui-mcp/pull/95)).

Rules that go with them:

- **An unknown effect is not an error.** If the check after an action fails, return `ok: true` with the effect `unknown`. An error would invite the agent to repeat an action that already happened.
- **"No change" right after an action is not a failure.** The application may still be working.
- **Never find an element again by AutomationId alone.** In [agent-desktop's Explorer test](https://github.com/vercel-labs/agent-desktop/blob/433a9ca3624e44ebdd56827e9b5017fb19803a32/probes/windows/FINDINGS.md#L116), all 29 ids still resolved after files were added and removed, but 5 pointed to a different element. RuntimeId survived for only 73.2%. When a match is not certain, refuse.

Hover (`wgui-1uvlb`) and idempotent toggle (`wgui-ramlc`) are already filed.

## 4. Do not adopt

| Idea | Why |
|---|---|
| Shell, registry, file and web-scrape tools | Five of the six [published advisories of Windows-MCP](https://github.com/CursorTouch/Windows-MCP/security/advisories) are in its file, registry and scrape tools |
| HTTP transport now | The sixth advisory: control without authentication over HTTP. Our spec keeps it for Phase 4, with authentication |
| Typing through window messages | [tools.md](../tools.md) forbids `PostMessage` for keyboard input, and applications can ignore such messages |
| Telemetry that is on by default | [security.md](../security.md) allows opt-in only |
| AGPL detectors such as OmniParser's | Licence. Windows OCR stays the Phase 3 option |
| Blocking the user's mouse and keyboard | Needs input hooks, which [security.md](../security.md) defers |

## 5. Corrections to the surveys

- HCU has 117 stars. Its CI tests Windows input against stubs, not on a real desktop, and its benchmark results are its own.
- Terminator was last pushed on 2026-06-02, so "active" is doubtful.
- UFO and computer-use-linux are both under the MIT licence. One survey had left them unverified.

## 6. Licences

This repository is MIT. HCU, Cua's default driver and Windows-MCP are MIT: code copied from them keeps their copyright and licence notice. agent-desktop and agent-browser are Apache-2.0: reimplement the ideas instead of copying code.

## 7. Open questions for the owner

1. Which gaps from section 2 should be fixed before the gate rerun? *Settled: the gate passed on 2026-12-25, and section 2 says what was fixed and what is still open.*
2. Should the server pause while the user is using the mouse or keyboard? That is softer than blocking input, but needs a way to notice the user.
3. Do features 1 and 4 get one ADR each? This proposal recommends it, because both change what every tool returns or accepts.
