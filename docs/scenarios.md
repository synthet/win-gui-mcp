# Scenarios

A scenario is a declarative step file that WinGuiMcp runs as one call, like a Playwright test. The point is semi-automation: routine steps run unattended with guards and read-backs, and `checkpoint` steps hand control back to the agent or the user wherever judgement is needed. Design record: [ADR-0001](adr/0001-core-library-and-scenarios.md). Schema for editors: [`schemas/scenario.schema.json`](../schemas/scenario.schema.json).

## Running

| Surface | Command |
|---|---|
| MCP | `run_scenario { scenario, params?, dryRun?, allowWrites? }`, `resume_scenario { resumeToken, approve?, secretParams? }`, `validate_scenario`, `list_scenarios` |
| CLI | `WinGuiMcp scenario run <file\|name> [--param k=v]... [--dry-run] [--allow-writes]` |
| | `WinGuiMcp scenario resume <token> [--reject] [--param secret=v]` |
| | `WinGuiMcp scenario validate <file> [--param k=v]...` |
| | `WinGuiMcp scenario list` |

Names resolve under the scenario roots: `./scenarios` and `<exe>/scenarios`. `--param` values parse as JSON when they look like JSON (`{...}`, `[...]`, numbers, `true`/`false`).

| Exit code / status | Meaning |
|---|---|
| 0 `passed` | Every step ran and every assertion held |
| 1 `failed` / `aborted` | A step failed, an assertion or `expect` was false, or a checkpoint was rejected |
| 2 `blocked` | A guard stopped the run before the next input: `WritesNotAllowed`, `TargetNotAllowed`, `GuardFailed`. A step that needs several inputs, such as `press_key` with `count`, `click` with `clickCount`, `type_text` or `scroll` by `ref`, can have sent some of them by then; `outcomeUnknown` in the step's output says so, and `sentCount`, when present, how many. A [protected window](tools.md#protected-windows-and-allowself) also gives `TargetNotAllowed`, and `retry` does not repeat such a step |
| 3 `paused` | Stopped at a `checkpoint`; resume with the returned `resumeToken` |
| 4 `invalid` | Structure, param or unknown-step error; nothing ran |

Every run writes `receipt.json`, plus any captures, to `%LOCALAPPDATA%\WinGuiMcp\runs\<runId>\` (override with `WINGUI_SCENARIO_RUNS`). The receipt records each step's interpolated arguments, outputs (cut at 4,000 characters, with inline images stripped), timing and status.

**Secrets** are replaced with `***` in the receipt, the returned variables and the checkpoint message: in every text that contains one, and in place of a number that is equal to one. In a secret `object` or `array`, each text and number counts as a secret; the property names do not. The secrets of called scenarios count too, also after a checkpoint. If another value is passed for a secret on resume, the earlier value is no longer known: a variable that holds it shows it. A secret of fewer than 3 characters is not replaced, and neither is a JSON `true` or `false`. When a part of a long text from `get_text` begins or ends inside a secret, or a name or value that a result shortened ([`fullLength`](tools.md#snapshot)) ends inside one, the piece in it is replaced as well, everywhere in the report, if it has 3 characters or more. As with a short secret, the same characters are then replaced wherever else they turn up: inside words, in the names of variables and fields, and in place of an equal number. Not covered: a `limit` of 1 or 2, and a secret that only a scenario called later declares. Read the whole text with a high `limit` when it may contain a secret.

**Nesting:** JSON readers stop at 64 levels, so deeper parts of the receipt and of the returned variables are replaced with `(left out: nested too deep)`. The run itself keeps the whole value.

## File format

```yaml
scenario: notepad-roundtrip         # required name
version: 1
description: ...
target: { processes: [notepad.exe] }  # required for any step that actuates a window
params:
  file: { type: string, required: true, description: ... }
  ev:   { type: number, default: 0.2, min: -4, max: 4 }
  token: { type: string, secret: true }   # the param itself is never written to receipts or pause state
writes: ["notepad:${params.file}"]  # documentation of what the run changes
on_error: { screenshot: true }      # PNG of the screen into the run folder on failure
steps:
  - id: launch                      # optional; outputs are reachable as steps.launch.output
    launch_app: { path: notepad.exe, args: "\"${params.file}\"" }
    save: { hwnd: $.handle }        # variable ← JSON path into the step result
  - type_text: { ref: "${doc}", text: "${params.text}" }
    guard: { process: notepad.exe, titleLike: "wingui-scenario", waitMs: 2000 }
    retry: { attempts: 3, backoffMs: [200, 500] }
  - checkpoint: { message: "Close without saving?" }
```

Each step has exactly one **action key** plus optional modifiers.

Only the first document of a YAML file is read.

Limits; a file beyond them is `ScenarioInvalid`:

- Lists and mappings nest at most 64 levels deep, and so do expressions. A YAML value that contains itself (`&x [*x]`) is refused as well.
- A YAML file holds at most 100,000 values. Each use of an alias counts as a full copy.
- Keys are plain text, not lists, mappings or aliases, and appear once in their mapping.
- `call` nests at most 16 levels, and a run makes at most 10,000 calls, those before a checkpoint included. Beyond that the whole run stops, also with `continueOnError`. So scenarios that call each other in a circle end with an error.

### Actions

| Action | Meaning |
|---|---|
| any win-gui tool | `click`, `find_element`, `wait_for`, `screenshot`, ... ([tools.md](tools.md)). `screenshot` with `outputPath` writes a PNG (relative paths go in the run folder and may not escape it; `.png` only, and an absolute path must lie inside the capture root, `WINGUI_CAPTURE_ROOT`; otherwise `InvalidArgument` and nothing is written) instead of base64. The check for [outdated screenshots](tools.md#click) does not apply: points in a scenario come from its file, and its screenshots do not count for later clicks of the agent |
| `ns.step` | A sibling provider's step, e.g. `lr.set_values` in lightroom-mcp |
| `set` | `{ name: value-or-${expr} }` assigns variables |
| `assert` | `"expr"` or `{ expression, message }`. Not evaluated in a dry run |
| `wait_until` | `{ do: { <one step> }, until: "expr", timeoutMs?, intervalMs? }` repeats the step until the expression holds; the outer `save` applies on each try |
| `checkpoint` | `"message"` or `{ message }`. Pauses with a single-use resume token. Only allowed in the top-level scenario |
| `call` | `{ scenario: relative/path, params: {...} }` runs a sub-scenario inline; `save` reads its variables |
| `log` / `fail` | Write a message to the receipt, or fail the run with one |

### Modifiers

| Modifier | Meaning |
|---|---|
| `id` | Names the step for `steps.<id>.output` |
| `save` | `{ var: $.path }`. Paths: `$`, `$.a.b`, `$.list[0]`, `$.list[-1]`. **Quote paths that contain `[` inside flow mappings**: `save: { first: '$.items[0]' }` |
| `expect` | Expression checked against `result` (the step output), e.g. `"result.text == 'ok'"` |
| `retry` | `{ attempts, backoffMs: n \| [n, ...] }`. Guard violations are never retried, and neither is a step that failed with `outcomeUnknown: true` (also inside `wait_until`). If a scenario that `wait_until` calls went on after such a step (`continueOnError`), `wait_until` still passes when its condition holds; otherwise it fails and does not call the scenario again |
| `when` | Expression; the step is skipped when false |
| `guard` | Foreground check before acting: `{ process?, class?, titleLike? (regex), handle?, waitMs? }`. Fails with `GuardFailed`, and nothing is sent |
| `continueOnError` | `true` records a failure and keeps going |

### Long texts

[`get_text`](tools.md#get_text-implemented) returns the first 10,000 characters by default, in a step too.

- To get everything, pass a high `limit`: `get_text: { ref: "${doc}", limit: 1000000 }`.
- Do so above all before you assert that a text is **absent**. Otherwise the assertion passes when the text comes later. `result.truncated` says that something was left out.
- The last part has no `nextStart`, so `save: { next: $.nextStart }` gives `null` there, and `start: "${next}"` would begin again with the first part. A `wait_until` that reads on must also stop at `next == null`.

A `snapshot`, a `snapshotDelta` and `find_element` return only the first 1,000 characters of a name or value, and `get_properties` the first 10,000 of a value ([`fullLength`](tools.md#snapshot) marks it). So do not assert on them that a text is absent from a long field: read it with `get_text` and a high `limit`.

### Expressions and interpolation

Inside `${...}`, `when`, `assert`, `expect` and `until`, you can use:

- **Literals:** numbers, `'text'` or `"text"`, `true`, `false`, `null`.
- **Paths:** `name`, `a.b`, `a[0]`, `params.x`, `steps.id.output.y`, `steps['my-id']`.
- **Operators:** `|| && ! == != < <= > >= + - * /` and parentheses.
- **Functions:** `abs`, `round(x[, n])`, `min`, `max`, `len`, `contains`, `startsWith`, `number`, `string`.

There is no other code execution. A string that is exactly one `${expr}` keeps the value's type (number, object), while text with embedded placeholders becomes a string.

## Safety

- **Writes need `allowWrites`.** Any step whose tool isn't read-only stops the run with `WritesNotAllowed` (exit 2) unless the run was started with `allowWrites` / `--allow-writes`.
- **Read-only server.** With [`WINGUI_READ_ONLY`](tools.md#read-only-mode) every step that writes stops the run with `WritesNotAllowed` (exit 2), also steps of other providers, whatever the arguments, `target` or `retry` say. After a `call` with `continueOnError: true` the run goes on, as with other blocked calls. A new run with `allowWrites` is refused at once (exit 2, no receipt), because it could pause and then not be resumed. Resuming a run that was started with `allowWrites` is refused too, and the token stays valid for a normal server; rejecting it always works. Dry runs work as usual.
- **Dry run never actuates.** Write steps run with the provider's dry-run path, assertions and checkpoints are skipped, and saved variables become `<dry-run:name>` placeholders so later steps still get schema-checked. The catalog dry run checks required arguments, not enum values. For `screenshot` it also checks `handle` and the region, and for `wait_for` that the region is complete and numeric; it accepts placeholders and values read from them.
- **Target guard.** An actuating step resolves its window from `handle`, from `ref`, or by hit-testing `x`/`y`, otherwise from the foreground window. Other names for these arguments (such as `window_handle` or `elementRef`) and for the tool (such as `open_app`) are resolved first, as `execute_tool` does, so they are checked too. `hotkey`, `press_key` and `type_text` send their keys to the foreground window when they get no argument that they read (`handle`, or `ref` for `type_text`). Then that window is checked as well, whatever other window the step names. The step may have to wait for its turn, so the window that is really about to get the click, the wheel, the keys or the text is checked once more right before the input, before every press of `press_key`, before every click of a double or triple click, and in `type_text` when the focus moves to another window. The wheel is checked at the pointer: when Windows is set to send it to the window with the focus instead, that window is not checked. An element can be in another window than the one its `ref` was read from, such as a dialog that this window owns. Then a step with `ref` checks both windows; when the application does not tell which window the element is in, only the one that was read. Two steps differ: `focus_window` is checked only before it starts, and `type_text` with `ref` types into the field only if that has the focus. For a window inside another one, both the check of a window that the step names by `handle` or `ref` and the one right before the input accept either of the two, unless one is a restricted system app; the open list of a classic drop-down list counts as inside the window of its box. With only a `titlePattern` they use the outer window when the inner one has no title; right before the input, that is the title which the outer window had when the step first reached it. A separate window without a title is refused with such a target, because there is nothing to compare: name the application in `target.processes` instead, and then titles are not compared at all. Menus, drop-down lists and tooltips are the exception. The server takes every window for one of them that has neither a title nor a title bar. It counts as the nearest visible window with a title that owns it, also through the menus in between, and only that window has to match. When there is no such owner, it is enough that some visible window of the same application matches. That window's process must be in `target.processes`. A scenario without `target` can't actuate. Restricted system apps (`control.exe`, `SystemSettings.exe`, `mmc.exe`, `regedit.exe`, `ms-settings:` and others; see [.agent/SAFETY.md](../.agent/SAFETY.md)) are always refused. Stale handles are refused.
- **Foreground guard.** `guard:` blocks typing unless the expected window is in front. The Lightroom value popup case is `guard: { process: lightroom.exe, class: NonActivateWindow, waitMs: 2000 }`.
- **Pause state.** `state.json` in the run folder holds the saved variables, the step outputs, the secrets of called scenarios and the pieces of secrets from cut texts, encrypted for the current Windows account (DPAPI). So only the account that paused a run can resume it, normally on the same PC. This protects the file from other accounts and in copies and backups, not from other programs of the same account. The file is deleted when a valid resume token is used, for a yes or a no. If the token expires or is never used, the file stays. If the state cannot be encrypted, the run fails at the checkpoint and saves none. A file that an older version left unencrypted can still be resumed; an older version cannot resume an encrypted one.
- **Resume.** A resume token is single-use and expires after 12 hours. Resuming refuses if the scenario file changed, and secret params must be passed again. Recursion is blocked: `run_scenario` can't be called from inside a step; use `call:` instead.

## Lessons from the first live runs (2026-11-07)

- `wait_for` `window-active` / `window-closed` used to fail immediately instead of waiting (fixed; `WaitForRegressionTests`).
- Windows 11 Notepad restores previous tabs, so a bare `launch_app notepad.exe` may show one of your files. Open a named scratch file and guard on its title before typing (see the sample).
