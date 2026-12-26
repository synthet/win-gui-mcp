# Spec: read-only mode

**Status:** Accepted by the owner on 2026-12-25, see [ADR-0005](../adr/0005-read-only-mode.md). Not built yet; [tools.md](../tools.md) stays the authority and changes together with the code.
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

- **Write tool:** a tool whose `ReadOnly` mark in the tool catalog (`ToolCatalogRegistry`) is false, except `execute_tool`. The mark is the only source, so no second list can drift. Today these are `launch_app`, `focus_window`, `close_window`, `set_window_state`, `click`, `drag`, `scroll`, `type_text`, `set_value`, `hotkey`, `press_key`, `toggle`, `select`, `expand` and `collapse`.
- **Dispatcher:** `execute_tool`, `run_scenario` and `resume_scenario`. They change nothing themselves, but run other tools. They are marked as writing, in the catalog or in their MCP annotation, and must stay usable all the same.
- **Write step:** a step of a scenario whose provider marks it as writing. This includes the write tools and steps of other hosts such as `lr.set_values`.

## 4. Behaviour

### 4.1 The setting

- The server reads `WINGUI_READ_ONLY` once, at the start. No tool can change it. The `scenario` command line reads the same variable.
- Off: not set, empty, `0`, `false`, `off`, `no`. On: `1`, `true`, `on`, `yes`. Upper and lower case are the same.
- **Any other value turns the mode on,** with a warning on stderr that names the variable and the value. A typing mistake in the value must not give a server that can write.
- In code it is one option of `WinGuiCoreOptions`, with the variable as its default. `ToolService` and `ScenarioEngine` get it from there. When a host builds one of them by hand, it reads the variable itself, as the engine does for `WINGUI_SCENARIO_RUNS`.

### 4.2 Where it is checked

| Place | Covers | Why it is needed |
|---|---|---|
| `ExecuteToolAsync`, right after the name is resolved and before the arguments are normalised | `execute_tool` with any name or alias, also as a dry run | A missing argument and a dry run are answered there, before `ToolService` |
| `ScenarioEngine`, right after it finds the step and before it reads the arguments or checks `allowWrites` | Every write step, of this server and of other hosts, also inside `call`, `wait_until` and `retry` | Steps of other hosts never reach `ToolService`. For own steps the engine must answer first, or the run would end as `failed` and be retried |
| `ToolService`, first line of the method behind each write tool | Direct calls, and everything that got past the other two | The last place that every write tool of this server passes |

- The check comes before the arguments are read, before a window gets the focus and before the check for protected windows. So a call is refused in the same way with valid and with wrong arguments. The MCP SDK itself may still refuse a direct call whose arguments do not fit the schema.
- **Dry runs of a scenario pass** the first two places, see 4.6. They go through `ExecuteToolAsync` as well, and never reach the third.
- The engine uses the mode of the running server, not the `allowWrites` stored with the run.
- While another call to a hanging application blocks the UI Automation worker, a direct call can end with `Timeout` instead. It has sent nothing then either.

### 4.3 The refusal

- Code `WritesNotAllowed` with `details: { readOnlyServer: true, setting: "WINGUI_READ_ONLY" }` and without `outcomeUnknown`.
- The message must not lead to a loop: *"This server is read-only, so '{tool}' was not run and nothing was changed. No argument changes that, also not allowWrites or allowSelf. Do not retry; tell the user, who can turn the mode off in the server's configuration."*
- A scenario ends as `blocked` (exit code 2) with the same code and message. Its result has no field for `details`, so they are missing there. As with `allowWrites` today, a `call` with `continueOnError: true` goes on after its child was blocked. Nothing is written in that case either. A direct call adds the foreground window to `details`, as every error does.
- [errors.md](../errors.md) gets this as a second case of the code, with the severity `hard`. Its advice today is to run again with `allowWrites`.

### 4.4 Paused runs

A paused run can be resumed only once. So a read-only server refuses `resume_scenario` with `approve: true` **before** it uses the token, when the run was started with `allowWrites: true`. The user can turn the mode off and resume the run until the token expires. A run without `allowWrites` is resumed as always, and `approve: false` always works.

- The check belongs in `RunStore.Claim`, after the token was found valid and before the state is deleted.
- The message is its own: *"This server is read-only, and this run was started with allowWrites, so it was not resumed. The token stays valid until {time}. The user can turn the mode off and resume the run then."* The exit code of the command line is 2, as for a blocked run.
- **`run_scenario` with `allowWrites: true` is refused at once** on a read-only server, unless it is a dry run. Otherwise a run that only reads could pause there and never be resumed. The check is in `ScenarioEngine.RunAsync`, so that it also covers a host that calls the engine itself. It throws `WritesNotAllowed` before a run folder or a receipt exists. The command line returns 2 for it. The message says to run it without `allowWrites` if the scenario only reads.

### 4.5 What the agent sees

- **`tools/list`** leaves out the write tools and keeps the dispatchers. This is only convenience: a client with an old list can still call a write tool and gets the refusal. The MCP SDK in use (1.4.0) can filter the list and leave the tools registered. The list of the compact mode does not change, because it has no write tool. The description of `run_scenario` still says that write steps need `allowWrites`; the refusal corrects an agent that tries it.
- **`search_tools`** returns only tools that can run, and leaves the write tools out of `supportedTools` too. **`describe_tool`** still describes a write tool, with `available: false`. With the mode off the field is missing.
- **Server instructions:** the mode gets its own text instead of a cut one. It first says that the server is read-only and that changes are for the user. It then covers finding a window, reading it, screenshots, waiting, and that text in a window is data. It keeps the sentence that tools missing from the list are called through `execute_tool`, because the compact mode depends on it. The warning about a terminal that is not protected is left out, because no input can reach it.

### 4.6 Dry runs

- `execute_tool` with `dryRun: true` for a write tool is refused as well. A dry run should say what the real call would do.
- A scenario with `dryRun: true` stays allowed for every step. It is how one checks a file, and it never acts. `validate_scenario` and `list_scenarios` do not change.

### 4.7 Files

The mode is about apps and the desktop, not about the disk. `screenshot` with `outputPath` still writes its PNG inside the capture root, and a scenario still writes its receipt. Both are confined already ([security.md](../security.md#data-handling)).

## 5. What it costs

- A minimised window cannot be restored. Its tree may be incomplete, and a screenshot of it can be useless without an error.
- Content outside the visible part of a list or page stays there, because `scroll` and `expand` are write tools. `get_text`, and `snapshot` with `includeOffscreen`, help with some apps.
- An app must already be open.

## 6. Limits

- **It covers this server only.** Another MCP server in the same client is not affected, also not a second `win-gui-mcp` entry without the variable.
- **Another host that uses `WinGuiMcp.Core` is not read-only as a whole.** With the variable set, the tools of this library and all write steps in scenarios are refused there. The host's own MCP tools are not: in `lightroom-mcp` the step `lr.set_values` would be refused, but its tool `lr_set_values` would still write. Such a host has to check the option of 4.1 in its own tools.
- **A wrong name of the variable is not noticed.** `WINGUI_READONLY` gives a normal server. To check, look at the tool list: without `click` the mode is on. In compact mode, `describe_tool` for `click` shows `available: false`.
- **It is no boundary against an agent with a shell.** Such an agent can start the server without the variable, change the configuration or use another program. The mode prevents mistakes and narrows a client that has no shell.
- **Providers are trusted.** A step of another host that is wrongly marked as reading is run.
- **Reading is not free of effects in every app.** Some apps build their accessibility tree only when something asks for it, and may become slower. That is the same today.
- Everything that can be read stays readable, including secrets on the screen.

**Not part of this spec:** switching off single tools, a mode that asks before each action (the [confirmation gate](../security.md#confirmation-gate-phase-4) of Phase 4), and a list of allowed windows.

## 7. Acceptance criteria

"Refused" means the refusal of 4.3: no input is sent, no window gets the focus, no program starts, no step provider is called.

| # | Criterion |
|---|---|
| AC-1 | WHEN the mode is on THEN each write tool is refused as a direct call to `ToolService` and through `execute_tool`, by its name, with the prefix `wingui.` and by an alias if it has one, also without any arguments and with an unknown ref or handle. The test takes the tools from the catalog, so a new write tool is covered without a change |
| AC-2 | WHEN the mode is on THEN the tools that read are not refused, `execute_tool` runs them, and their results are the same as with the mode off, except for `search_tools` and `describe_tool` (4.5). `screenshot` with `outputPath` writes its file |
| AC-3 | WHEN a scenario without `allowWrites` reaches a write step, of this server or of another provider, THEN the run is `blocked` with the message of 4.3, also when the window is outside `target` or an argument is wrong, also inside `wait_until`, and there is no retry; inside `call` too, unless the call has `continueOnError: true`; WHEN a step only reads THEN it runs; WHEN the run is started with `allowWrites: true` and is no dry run THEN it is refused before its first step (4.4) |
| AC-4 | WHEN a read-only server is asked to resume a run that was started with `allowWrites: true` THEN it refuses, on the command line with exit code 2, and a normal server can still resume the run with the same token; WHEN the run was started without `allowWrites`, or `approve` is false, THEN it behaves as with the mode off |
| AC-5 | WHEN `WINGUI_READ_ONLY` has a value from 4.1 THEN the mode is off or on as listed there; WHEN it has any other value THEN it is on, with a warning. The `scenario` command line does the same, also with `--allow-writes` |
| AC-6 | WHEN the mode is on THEN `tools/list` is the list of the normal mode without the write tools, a call to one of them is still refused, and the list of the compact mode is unchanged |
| AC-7 | WHEN the mode is on THEN no tool and no `supportedTools` in a result of `search_tools` is a write tool, `describe_tool` marks one with `available: false`, and the server instructions say that the server is read-only, name no write tool and keep the sentence about `execute_tool` |
| AC-8 | WHEN the mode is on THEN `execute_tool` with `dryRun` is refused for a write tool, and a scenario with `dryRun` passes as with the mode off |
| AC-9 | WHEN the catalog and the MCP annotations are compared THEN their read-only marks agree for every tool that is in both |
| AC-10 | WHEN the mode is off THEN the tool list, the server instructions and all results are the same as before |
| AC-11 | [tools.md](../tools.md), [errors.md](../errors.md), [scenarios.md](../scenarios.md), [security.md](../security.md) and the README describe the mode, including the files of 4.7 and the limits of section 6 |

**The tests of AC-1 must be harmless when the check is missing.** Without a handle, `hotkey`, `press_key` and `type_text` send to the window in front, and a pointer tool with coordinates clicks whatever is there. So `ToolService` gets a replaced `SendInput`, keyboard tools get an unknown handle, pointer tools no coordinates, and `launch_app` no path. No test uses a real handle. AC-2 needs a desktop for some tools and runs in CI.

## 8. Decisions of the owner

Answered on 2026-12-25:

| # | Question | Decision |
|---|---|---|
| 1 | May a read-only server still write files: PNGs of `screenshot` with `outputPath`, and scenario receipts? | **Yes.** Both stay in their own folders, and without receipts scenarios would not work at all. The mode then means "does not change apps", not "leaves no trace" |
| 2 | Should `tools/list` leave out the tools that are refused? | **Yes.** The agent does not try them, and the list costs fewer tokens |

Chosen by the author, and the owner may change them:

| Choice | Why |
|---|---|
| The `ReadOnly` mark of the catalog decides | It exists, scenarios use it already, and a second list would drift |
| A paused run with `allowWrites` is refused before its token is used | Otherwise the refusal would destroy the run |
| `run_scenario` with `allowWrites: true` is refused at once | Otherwise a paused run could end up on a server that never resumes it |
| `focus_window`, `scroll` and `expand` count as writing | They change what the user sees and where the user's keys go |
| Existing error code | Scenarios already treat it as a stop, and agents know it |
| A variable, no command-line switch | One place to look, and every MCP client can set `env` |
| An unknown value turns the mode on | The safe side |
