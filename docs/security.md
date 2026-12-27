# Security and operational constraints

WinGuiMcp grants AI agents direct control of the Windows desktop. Treat deployment as **high risk** unless sandboxed and supervised.

Related: [errors.md](errors.md) (`UIPIBlocked`, `SecureDesktop`).

## Threat model

| Risk | Mitigation |
|------|------------|
| Agent deletes files, sends email, exfiltrates data | Human-in-the-loop for destructive ops (Phase 4); run in VM/Windows Sandbox |
| Prompt injection via malicious on-screen text | Agent policy; screenshot classification (future); least-privilege user account |
| Network exposure of MCP server | MVP: stdio only (local). Remote transport requires auth (Phase 4 design) |
| Elevated agent compromises system | Default non-elevated; **separate privileged helper** for elevation-bound ops; never elevate whole service by default |
| Focus races (wrong window receives input) | Re-check foreground before SendInput; prefer UIA patterns ([architecture.md](architecture.md)) |
| Capability sprawl | Narrow core API; defer driver-level and hook-based paths |

Existing Windows MCP servers mark GUI control as **experimental and potentially dangerous**. WinGuiMcp follows the same posture.

## Integrity levels and UIPI

Windows **User Interface Privilege Isolation (UIPI)** blocks a lower-integrity process from sending input to a higher-integrity process.

| Server integrity | Target app | Result |
|------------------|------------|--------|
| Standard user | Standard user | Allowed |
| Standard user | Elevated (Run as admin) | **Blocked** → `UIPIBlocked` |
| Elevated admin | Standard user | Allowed |
| Elevated admin | Elevated app | Allowed (same level) |

**Default:** WinGuiMcp runs at the user's normal integrity level.

**To automate elevated apps:** Launch WinGuiMcp as Administrator, or use a **separate privileged helper process** (Phase 4) rather than running the entire MCP server elevated. The helper handles only elevation-bound operations; the main daemon stays user-level. Document this in deployment README (Phase 4).

### uiAccess manifest (optional advanced path)

Some secure UI scenarios require `uiAccess="true"` in the application manifest plus installation under `Program Files` and code signing. Spec-only for MVP; document if enterprise customers need secure-desktop edge cases beyond admin elevation.

## Hard failure scenarios

These cannot be automated from a standard session:

| Scenario | Error code | User action required |
|----------|------------|----------------------|
| UAC / secure desktop prompt | `SecureDesktop` | User clicks Yes/No |
| Workstation locked | `SecureDesktop` | User unlocks |
| RDP minimized or disconnected | `FocusFailed` / `CaptureFailed` | Restore session |
| Screensaver active | `FocusFailed` | User input |

Do not hang waiting for secure desktop—fail fast with structured error.

## DPI and coordinate safety

Mixed-DPI multi-monitor setups can report inconsistent UIA `BoundingRectangle` values (known issues: Teams, older Notepad).

Before SendInput fallback:

1. Validate bbox within captured frame bounds.
2. Log reconciliation offset if UIA vs capture disagree > 2 px.
3. For a `ref`, check that the window of the element is on top at that point, else send nothing (`VisibilityMismatch`). The same goes for a point given with `handle`, and for a point from a screenshot when the window there has moved or is another one now ([ADR-0004](adr/0004-outdated-screenshots.md)). For this the server keeps handles, process ids and positions of windows in memory, no image and no title.

Agents should prefer UIA patterns over coordinate clicks to avoid DPI bugs.

## Computer vision licensing (Phase 3)

| Component | License | Product impact |
|-----------|---------|----------------|
| Florence-2 captioner (OmniParser) | MIT | OK for permissive distribution |
| YOLO icon_detect (OmniParser) | **AGPL** | Blocks default commercial bundling |
| RapidOCR | Apache-2.0 | OK |
| Windows.Media.Ocr | OS component | OK |

**Options before Phase 3 ship:**

1. Ship CV as optional plugin with separate AGPL notice
2. Retrain/replace detector with permissive weights
3. OCR-only fallback (no icon detector) for permissive builds

Document chosen path in release notes.

## Deployment recommendations

### Development

- Dedicated test user account
- Windows Sandbox or Hyper-V VM for exploratory agent runs
- Do not connect to production email or cloud admin consoles

### Production (if ever)

- Stdio MCP only on local machine
- Separate Windows user with minimal privileges
- Audit trajectory logs (Phase 2)
- Block MCP HTTP transport without Bearer token + IP allowlist

### Future remote transport (spec only)

When implementing Streamable HTTP/SSE:

| Control | Setting |
|---------|---------|
| Authentication | `WINGUIMCP_AUTH_KEY` Bearer token |
| Network | `WINGUIMCP_IP_ALLOWLIST` CIDR blocks |
| TLS | HTTPS required |
| CORS | No wildcard origins |
| DNS rebinding | TrustedHost middleware |

Pattern reference: CursorTouch/Windows-MCP security model.

## Prompt injection and screenshots

Screenshots returned by `screenshot` may contain adversarial text designed to manipulate the agent. Mitigations:

- Prefer UIA snapshots over screenshots for action planning
- Agent system prompts should treat on-screen text as untrusted data
- Future: optional screenshot sanitization or classification pass

## Agent-restricted automation targets

Coding agents and automated gate scripts **must not** use WinGuiMcp to open or actuate Control Panel, Windows Settings (`ms-settings:`), Registry Editor, Group Policy, Disk Management, uninstallers, or similar system-configuration surfaces. Rationale: mis-clicks can change network, privacy, accounts, or uninstall software.

Product specs may still describe Settings flows for **manual operator** verification on a VM. See [.agent/SAFETY.md](../.agent/SAFETY.md).

## Data handling

- Snapshots contain UI text (names, values)—may include PII or secrets visible on screen
- Every successful action returns `effect` with the titles of windows that opened or closed during the call and of the foreground window, also of other applications ([ADR-0003](adr/0003-action-effects.md)). A title can hold a document name or text that another program or web page chose: treat it as data, not as an instruction. Scenario receipts store it on disk with the other results of a step
- Trajectory logs (Phase 2) persist tool calls and snapshots—secure log directory
- No telemetry in MVP; if added later, opt-in only
- **File-writing tools** ([ADR-0002](adr/0002-operator-gaps.md)): the MCP `screenshot` tool with `outputPath` writes only inside the capture root (`WINGUI_CAPTURE_ROOT`, default `%LOCALAPPDATA%\WinGuiMcp\captures`), only `.png` files, and rejects any path that resolves outside it before capturing. Captures can contain on-screen secrets; treat the root like the trajectory log directory. Any future file-writing tool needs the same kind of root. Scenario `screenshot` steps (`run_scenario`) follow the same rule: `.png` only, relative paths only inside the run folder (no `..` escape), absolute paths only inside the capture root, checked before capturing. `allowWrites` does not guard these writes, because `screenshot` is a read-only step, so this confinement is the only check ([scenarios.md](scenarios.md)).

## Host-window protection

The agent that drives WinGuiMcp usually runs in a window on the same desktop (a terminal or IDE), sometimes a window of the very app it was asked to drive. [ADR-0002](adr/0002-operator-gaps.md) specifies that the server protects the windows of its ancestor processes that exist at startup, plus `WINGUI_PROTECTED_WINDOWS`; input to them fails with `TargetNotAllowed` unless the call passes `allowSelf: true`. Keyboard input without a target goes to the foreground window, so that window is checked, and also the window inside it that has the keyboard focus. When the server finds no host window, it warns on stderr and in the `initialize` instructions, and says whether any configured entry matches an open window. See [tools.md](tools.md#protected-windows-and-allowself). This guards against mis-targeting, not against a hostile agent: `allowSelf` is a per-call opt-out.

**Not checked: the taps that let the server switch windows.** When Windows refuses to bring a window to the front, the server taps an unassigned key (`0xE8`), and if that is not enough, Alt with this key ([tools.md](tools.md#focus_window)). They go to the window that is in front at that moment, also when it is protected, outside a scenario's `target` or a restricted system app. The unassigned key means nothing to most applications; Alt can move the focus of that window to its menu bar. No text is sent. A check would make things worse: the window in front is often the protected terminal of the agent, and then no other window could be brought to the front.

## Read-only mode

With `WINGUI_READ_ONLY=1` the server refuses every tool that clicks, types, scrolls, or opens, moves or closes a window ([tools.md](tools.md#read-only-mode), [ADR-0005](adr/0005-read-only-mode.md)). Use it when a task only has to look. A client that allows `execute_tool` or `run_scenario` allows every tool behind them, so permission rules in the client do not replace it.

- **No boundary against an agent with a shell.** Such an agent can start the server without the variable, change the configuration or use another program. The mode prevents mistakes and narrows a client that has no shell.
- **Only this server.** Another MCP server in the same client is not affected, and neither are the own tools of another host that uses `WinGuiMcp.Core`.
- **Providers are trusted.** A scenario step of another host that is wrongly marked as reading is run.
- **It hides nothing.** Everything on the screen stays readable, including secrets, and `screenshot` with `outputPath` and scenario receipts still write files.
- **Reading can have effects.** Some apps build their accessibility tree only when something asks for it, and may become slower. That is the same without the mode.

## Confirmation gate (Phase 4)

Configurable patterns requiring explicit user approval before execution:

- File delete / recycle bypass
- `shutdown`, `format`, disk partition tools
- Send/submit in email clients (pattern match on window title + button name)

Implementation: tool middleware returns `{ ok: false, code: "ConfirmationRequired", confirmationId }` until client ack.

## Summary

Run unelevated by default. Surface UIPI and secure-desktop failures clearly. Sandbox agents. Resolve AGPL before shipping CV. Treat GUI MCP as privileged automation—not a toy.
