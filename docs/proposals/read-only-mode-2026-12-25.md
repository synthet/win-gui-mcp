# Spec: read-only mode

**Status:** Draft. Two questions for the owner are in section 8. Nothing here is built yet, and [tools.md](../tools.md) stays the authority until it changes.
**Date:** 2026-12-25
**Phase:** 2
**Related:** [adoption proposal](computer-use-landscape-2026-12-24.md) section 3, feature 6; [scenarios](../scenarios.md); [security.md](../security.md)
**Ticket:** none yet

## 1. Summary

With `WINGUI_READ_ONLY=1` the server reads windows but never changes them. Tools that click, type, focus, move, open or close something are refused with `WritesNotAllowed`, on every path: a direct call, `execute_tool`, a scenario step and the `scenario` command line. Without the variable nothing changes.

The idea comes from Windows-MCP ([`--exclude-tools`](https://github.com/CursorTouch/Windows-MCP/blob/0490ca950105391a52e158a189b4563be161d3d2/README.md#L528)) and Cua ([permission modes](https://github.com/trycua/cua/blob/cf00a0a52681252531626477c242f5c0b77fdf66/libs/cua-driver/README.md#L91)).

## 2. Why

- **Some tasks only look.** Checking what a window shows needs no click. Today the same server can also close the window, and only the client's own permission rules stop it.
- **A rule for tool names in the client is not enough.** `execute_tool` runs every tool, also by an alias, and `run_scenario` runs whole files. A client that allows these two allows everything.
- **It fits one entry per project.** The variable is in the `env` block of the MCP configuration, so one project can have a server that reads and another one a server that acts.

## 3. Terms

- **Write tool:** a tool whose `ReadOnly` mark in the tool catalog (`ToolCatalogRegistry`) is false. This mark is the only source. Today these are `launch_app`, `focus_window`, `close_window`, `set_window_state`, `click`, `drag`, `scroll`, `type_text`, `set_value`, `hotkey`, `press_key`, `toggle`, `select`, `expand` and `collapse`.
- **Dispatcher:** `execute_tool`, `run_scenario` and `resume_scenario`. They change nothing themselves, but run other tools. The MCP annotation `readOnlyHint` is false for them, so it must not decide what is refused.

## 4. Behaviour

### 4.1 The setting

- The server reads `WINGUI_READ_ONLY` once, at the start. No tool can read it as an argument or change it. The `scenario` command line reads the same variable.
- Off: not set, empty, `0`, `false`, `off`, `no`. On: `1`, `true`, `on`, `yes`. Upper and lower case are the same.
- **Any other value turns the mode on,** with a warning on stderr that names the variable and the value. A typing mistake must not give a server that can write.

### 4.2 Where it is checked

Two places, because neither sees every call:

| Place | Covers |
|---|---|
| `ToolService`, first line of the method behind each write tool | Direct calls, `execute_tool` with any alias, own steps of a scenario |
| `ScenarioEngine`, where it checks `allowWrites` today | Steps of other hosts such as `lr.*`, which never reach `ToolService` |

- In `ToolService` it comes before everything else: before the ref is looked up, before a window gets the focus and before the check for protected windows. So the answer is the same for a valid and an invalid call.
- In the engine it uses the mode of the running server, not the `allowWrites` stored with the run. A run that was started with `allowWrites: true` and paused is refused at its next write step when a read-only server resumes it. `call`, `wait_until` and `retry` go through the same place.

### 4.3 The refusal

- Code `WritesNotAllowed` with `details: { readOnlyServer: true, setting: "WINGUI_READ_ONLY" }` and without `outcomeUnknown`. A scenario ends as `blocked` (exit code 2), as for `allowWrites` today.
- The message must not lead to a loop: *"This server is read-only, so '{tool}' was not run and nothing was changed. No argument changes that, also not allowWrites or allowSelf. Do not retry; tell the user, who can turn the mode off in the server's configuration."*
- The entry in [errors.md](../errors.md) gets this second case, because its advice today is to run again with `allowWrites`.

### 4.4 What the agent sees

- **`tools/list`** leaves out the write tools. The three dispatchers stay: compact mode needs `execute_tool`, and scenarios can consist of reading steps. This is only convenience. A client with an old list can still call a write tool and gets the refusal of 4.3. The MCP SDK in use (1.4.0) has a filter for the list that leaves the tools registered.
- **`search_tools`** returns only tools that can run. **`describe_tool`** still describes a write tool, with `available: false`.
- **Server instructions:** one paragraph first says that the server is read-only and that changes are for the user. The parts about keyboard input and acting by ref are left out, and so is the advice to call missing tools through `execute_tool`.

### 4.5 Dry runs

- `execute_tool` with `dryRun: true` for a write tool is refused as well. A dry run should say what the real call would do.
- A scenario with `dryRun: true` stays allowed for every step. It is how one checks a file, and it never acts. `validate_scenario` and `list_scenarios` do not change.

### 4.6 Files

The mode is about apps and the desktop, not about the disk. `screenshot` with `outputPath` still writes its PNG inside the capture root, and a scenario still writes its receipt. Both are confined already ([security.md](../security.md#data-handling)). See question 1.

## 5. What it costs

- A minimised window cannot be restored, so it has no screenshot. Its tree may be incomplete as well.
- Content outside the visible part of a list or page stays there, because `scroll` and `expand` are write tools. `get_text` and `snapshot` with `includeOffscreen` help with some apps.
- An app must already be open.

## 6. Limits

- **It is no boundary against an agent with a shell.** Such an agent can start the server without the variable, change the configuration or use another program. The mode prevents mistakes and narrows a client that has no shell.
- **Reading is not free of effects in every app.** Some apps build their accessibility tree only when something asks for it, and may become slower. That is the same today.
- **Code of another host** that uses classes of `WinGuiMcp.Core` below `ToolService`, such as `InputSimulator`, is stopped only when it runs as a scenario step that is marked as writing.
- Everything that can be read stays readable, including secrets on the screen.

**Not part of this spec:** switching off single tools, a mode that asks before each action (the [confirmation gate](../security.md#confirmation-gate-phase-4) of Phase 4), and a list of allowed windows.

## 7. Acceptance criteria

| # | Criterion |
|---|---|
| AC-1 | WHEN the mode is on THEN each write tool of the catalog is refused as in 4.3, with a valid and with an unknown ref or handle: as a direct call, through `execute_tool` by name and by one alias, and as a scenario step with `allowWrites: true`. No input is sent, no window gets the focus, no program starts. The test takes the tools from the catalog, so a new write tool is covered without a change |
| AC-2 | WHEN the mode is on THEN each other tool behaves as with the mode off, and `screenshot` with `outputPath` writes its file |
| AC-3 | WHEN a step of another provider is marked as writing THEN the run is `blocked` before the provider is called, also inside `call` and `wait_until`, and is not retried; WHEN it is marked as reading THEN it runs |
| AC-4 | WHEN a run was started with `allowWrites: true` on a normal server, paused, and is resumed on a read-only one THEN reading steps run and the first write step ends it as `blocked` |
| AC-5 | WHEN `WINGUI_READ_ONLY` has a value from 4.1 THEN the mode is off or on as listed there; WHEN it has any other value THEN it is on, with a warning. The `scenario` command line does the same, also with `--allow-writes` |
| AC-6 | WHEN the mode is on THEN `tools/list` has every tool except the write tools, in the normal and in compact mode; in the normal mode a call to a tool that is left out still gives the refusal of 4.3 |
| AC-7 | WHEN the mode is on THEN `search_tools` returns no write tool, `describe_tool` marks one with `available: false`, and the server instructions name no write tool as a way to act |
| AC-8 | WHEN the mode is on THEN `execute_tool` with `dryRun` is refused for a write tool, and a scenario with `dryRun` passes as with the mode off |
| AC-9 | WHEN the catalog and the MCP annotations are compared THEN their read-only marks agree for each tool that both have, except for `execute_tool`, `run_scenario` and `resume_scenario` |
| AC-10 | WHEN the mode is off THEN the tool list, the server instructions and all results are the same as before |
| AC-11 | [tools.md](../tools.md), [errors.md](../errors.md), [scenarios.md](../scenarios.md), [security.md](../security.md) and the README describe the mode, including the limits of section 6 |

All of them can be tested without a real window.

## 8. Questions for the owner

| # | Question | Recommendation |
|---|---|---|
| 1 | May a read-only server still write files: PNGs of `screenshot` with `outputPath`, and scenario receipts? | **Yes.** Both stay in their own folders, and without receipts scenarios would not work at all. The mode then means "does not change apps", not "leaves no trace" |
| 2 | Should `tools/list` leave out the tools that are refused? | **Yes.** The agent does not try them, and the list costs fewer tokens. The other way is to show all tools and only refuse |

Chosen by the author, and the owner may change them:

| Choice | Why |
|---|---|
| The `ReadOnly` mark of the catalog decides | It exists, scenarios use it already, and a second list would drift |
| `focus_window`, `scroll` and `expand` count as writing | They change what the user sees and where the user's keys go |
| Existing error code | Scenarios already treat it as a stop, and agents know it |
| A variable, no command-line switch | One place to look, and every MCP client can set `env` |
| An unknown value turns the mode on | The safe side |
