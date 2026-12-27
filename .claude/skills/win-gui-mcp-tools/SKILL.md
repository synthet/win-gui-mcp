---
name: win-gui-mcp-tools
description: Implement and verify WinGuiMcp MCP tools from docs/tools.md — UIA-patterns-first, snapshot+ref workflow, typed errors.
---

# WinGuiMcp tools

## Use this skill when

- Implementing or changing an MCP tool handler
- User runs `/implement-tool` or `/phase-gate`
- Debugging tool behavior against the normative spec
- Changing which window may get input: protection, a scenario's `target`, restricted applications

## Authority

- Tool names, parameters, returns: [docs/tools.md](../../../docs/tools.md)
- Ref format and UEM: [docs/data-model.md](../../../docs/data-model.md)
- Error codes: [docs/errors.md](../../../docs/errors.md)
- Phase scope: [docs/phases.md](../../../docs/phases.md)

## Procedure

1. Read the tool entry in `docs/tools.md` before writing code.
2. Obtain element refs from `snapshot` or `find_element` — never invent refs.
3. Prefer UIA control patterns (`Invoke`, `Value`, `Toggle`, etc.) via FlaUI UIA3.
4. Use SendInput at bbox center only when patterns unavailable (document why).
5. Return structured errors with recovery hints from `docs/errors.md`.
6. Run `dotnet build WinGuiMcp.sln` after changes.

## Phase 1 tool catalog

Navigation: `list_windows`, `launch_app`, `focus_window`

Inspection: `snapshot`, `find_element`, `get_properties`

Action: `click`, `type_text`, `set_value`, `hotkey`

Utility: `screenshot`, `wait_for`

## Guardrails

- Do not add tools not listed in `docs/tools.md` without spec update.
- Do not expose raw pixel coordinates to agents as primary API.
- Bboxes stay server-side; agents receive text trees with refs.

## Input checks

A check that refuses a window (`ToolService.WithInputGuard`, `ProtectedWindows`, `TargetGuard`) must look at the
window that really gets the input, right before it is sent. That is often not the window the call names. Before you
call such a change complete, go through this list. Cover each case, or state it as a limit in the docs:

- **Window:** a child window of another process inside the named one; a dialog that it owns; the open list of a combo
  box, which is a top-level window of its own (`ClassicControl.BoxOf` finds its box, which can itself be embedded).
- **Receiver:** the mouse goes to the window under the pointer, keys to the one with the focus. Windows can be set to
  send the wheel to the focus instead.
- **Repeats:** the first click, press or character can bring up another window or move the focus. Look again before
  each further one. A step's own input can also change the title it was checked by.
- **Ways in:** by `ref`, by `handle`, by `x`/`y` and without a window; each fallback from a UIA pattern to SendInput;
  a direct call and a scenario step. List the callers (`git grep` for the `InputSimulator` method) and check each one.

Test through the tool (`ToolService`, or `WinGuiToolStepProvider` for a scenario), not only through `InputSimulator`.
A test that installs the check itself still passes when the tool never uses it. To prove a test, take the check out of
the tool once: the test must fail because the input arrived. Claim only the ways in that such a test covers.

## Desktop tests that send input

Gate tests send real clicks and keys, so a wrong target lands in a real window, often the agent's own terminal.

- Point the test at an app the test launched (Notepad, Calculator), and for guard tests inject that app as the
  protected window. Never aim a test at the host terminal, even one meant to be refused: in the red phase the
  refusal doesn't exist yet.
- Before key input without a target, assert that the launched window is in the foreground. Before point input,
  assert that it is the top-level window under the point (`GetAncestor(WindowFromPoint(p), GA_ROOT)`). Fail
  without sending anything otherwise.
- Gate tests (`*GateTests`) don't run in CI. Run them locally and name the ones that ran in the PR.
- For a test that needs only windows it opens itself, use `[BuildServerFact]` or `[BuildServerTheory]`. It uses the
  real mouse and keyboard in CI and is skipped on a desktop, where it could disturb the user.
- To show in CI that such a test fails without the fix, open a draft PR and push the test alone. Push the fix only
  when the run of the first commit exists; each commit then has its own run. Read both with
  `python scripts/wait_ci.py <sha> <sha>` from the repo root, and check that exactly the expected tests failed. This
  also works on a PC without the .NET 10 SDK.

## Done criteria

- Tool behavior matches `docs/tools.md` JSON schemas.
- Phase-gate flows pass without coordinate-first clicks where patterns exist.

## Related

- Command: `/implement-tool`, `/phase-gate`
- Skill: `win-gui-mcp-implementation`, `win-gui-mcp-server-design`
