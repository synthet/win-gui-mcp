# Phase 1 gate results

**Latest full run:** 2026-12-25 16:27 to 16:29 UTC, commit `1e05ed5`: **all 50 desktop tests passed**, see [Full run after the fixes](#full-run-after-the-fixes-2026-12-25-1627-to-1629-utc). **The gate has passed:** the owner did the [Settings check by hand](#settings-check-by-hand-2026-12-25-1758-to-1802-utc) and decided this on 2026-12-25. New Phase 2 features may start.

## Run of 2026-12-25 (`wgui-mkgfd`)

Desktop: Windows 11 build 26300, Russian user interface, display scale 125%, file extensions hidden in Explorer. Unlocked, and no Notepad, Calculator or folder window was open before the run.

Command: `dotnet test tests/WinGuiMcp.Tests/WinGuiMcp.Tests.csproj --filter "FullyQualifiedName~GateTests"`, once.

**The tests were changed for this run, the server was not.** Four tests can return early without a message and still count as passed. In a scratch copy, those five places threw an error with the text `EARLY-EXIT` instead. Three of the seven failures below are such early exits; the unchanged tests would have reported them as passed.

| | Tests | Passed | Failed |
|---|---|---|---|
| Gate apps (`Phase1*GateTests`) | 11 | 7 | 4 |
| Other desktop tests (`*GateTests`) | 39 | 36 | 3 |
| Total | 50 | 43 | 7 |

`WtLaunch_ReturnsTheNewWindowsTerminalWindow` counts as passed but did nothing, because Windows Terminal was already open.

### Gate apps

| App | Result | Details |
|---|---|---|
| Calculator | **Fail** | 2 + 3 = 5 did not run: button `2` was not found. The two passing tests (launch and snapshot, token budget) do not check that the app is inside the window |
| Notepad | **Fail** | The typing and screenshot tests pass, but the typing test does not check that the text arrived. Saving a file fails, and in the other save test no Save dialog was found |
| File Explorer | **Fail** | Opening a folder and its snapshot pass, but the flow was not completed: the rename did not run, because the file was not found in the list |
| WinForms sample | **Pass** | `WinFormsGate_LaunchClickAndFill` |
| WPF sample | **Pass** | `WpfGate_MenuDialogAndVerify` |
| Settings | **Not run** | Manual check by the operator, see [SAFETY.md](SAFETY.md#restricted-targets--agents-must-not-open-or-actuate) |

### Results by test class

Every test that is not listed under "The seven failures" passed.

| Class | Passed | Total |
|---|---|---|
| `Phase1GateTests` | 2 | 3 |
| `Phase1NotepadGateTests` | 2 | 4 |
| `Phase1ExplorerGateTests` | 1 | 2 |
| `Phase1SampleGateTests` | 2 | 2 |
| `ActiveModalGateTests` | 1 | 1 |
| `CaptureMetadataGateTests` | 5 | 7 |
| `FocusWindowGateTests` | 1 | 1 |
| `KeyboardTargetGateTests` | 3 | 3 |
| `LaunchAppNewWindowGateTests` | 2 | 3 |
| `ProtectedWindowsGateTests` | 20 | 20 |
| `TypeTextFocusGateTests` | 4 | 4 |

### The seven failures

| Test | What happened | Cause |
|---|---|---|
| `CalculatorGate_ArithmeticFlow2Plus3Equals5` | Early exit, button `2` not found | Very likely the snapshot is too early: `launch_app` returns Calculator's frame before the app is inside it, and `find_element` keeps searching that first snapshot. See the second session |
| `OpenCalculator_IsFoundByTheFallbackWithIsNewFalse` | The frame still held no app 1 s after the launch | Open, see above. Related: `wgui-1dtba`, `wgui-rdlye` |
| `Screenshot_DesktopFallbackFlagsACoveredWindow` | `occluded` was `false` | Open. Calculator, the covering window, crashed during this test (`CalculatorApp.exe` 11.2607.0.0 in `Windows.UI.Xaml.dll`, 0xc0000005); whether before the check or during cleanup is not known. It is the only Calculator crash in this run |
| `NotepadGate_SaveToFileOnDisk` | `WindowGone` in `TryClickSaveInDialog` | Most likely the test helper: Enter after the file name had already closed the dialog, and the helper then focuses it again. Known from `wgui-ga4ql` (cancelled). Whether the file was saved is not known |
| `NotepadGate_SaveDialogOpensOnCtrlS` | Early exit, no Save dialog found | Most likely the text typed just before the shortcut, see the third session; fixed since; it passed in the full run after the fixes. The test also looks for the dialog only once, after 800 ms, and its second check looks for `Save` in the Notepad window, not in a dialog |
| `ExplorerGate_RenameFileViaHotkey` | Early exit, file not in the list | Test: it looks for `gate-rename-me.txt`, but Explorer shows names without the extension on this PC |
| `Screenshot_OutputPathSavesTheWindowImage` | Window rectangle 96, 96, 727 x 487 instead of 120, 120, 909 x 609 | Test: at 125% scale, the capture runs on the server's worker thread, which is not DPI-aware in the test process. The real server is DPI-aware through its manifest |

### Screen capture

- **`wgc` was not used.** Every window capture that logged its method used `printWindow`.
- **Cause, confirmed after the run:** `GraphicsCaptureInterop.TryCreateItemForWindow` converted the COM object with `as GraphicsCaptureItem`. On .NET 5 and later that gives `null` for every window, and the fallback hid it. Fixed together with this note; `WgcCaptureWindowTests` covers it.
- `printWindow` captures were correct: an element's centre was off by at most 0.5 px at scales 1, 0.5, 0.3 and 0.1.

### Second session, 2026-12-25 02:24 to 02:29 UTC

A diagnosis with scratch tests, not a gate run: Calculator, Notepad and the WinForms sample only, on `dc7c633` with a first version of the `wgc` fix.

- **`type_text` garbled text in Notepad and still returned `ok: true`.** `WinGuiMcp save gate` typed at full speed became `WinGuiMcp eeeeeeeee` in all 7 launches where the text was recorded. With a pause of about 30 ms after each character it was correct in 2 of 2. In an eighth full-speed launch the text was not recorded.
- **A shortcut after such text arrived as plain text.** In the same 7 launches an extra `s` followed the text, most likely from Ctrl+Shift+S, and no Save dialog opened, although `hotkey` returned `ok: true`. In the eighth the dialog opened. In 1 of the 2 slow launches the dialog was not found either; why is not known.
- **Calculator:** in 3 launches the frame held the app 0.3 to 1 s after `launch_app` returned. `find_element` alone did not find the button within 9 s, because it searches the last snapshot. With a new snapshot before each search it was found as soon as the app was there.
- **Covered window:** with Calculator running and in front, `occluded` was correctly `true`.
- **`wgc`:** captures of the sample, Calculator and a covered Notepad had the size and origin of the visible window frame. The first capture took 7.2 s in one test process and 0.8 s in another, later ones 0.1 to 0.4 s. A minimized window delivered no image, which cost 3 s before the fallback; the fix no longer waits there.

### Third session, 2026-12-25 02:53 to 03:03 UTC

Scratch tests in Notepad only, to find a safe typing speed. A 38-character text with Latin and Cyrillic letters, 4 launches:

| Pause after each character | Correct |
|---|---|
| none, 2 ms, 5 ms | 0 of 4 each |
| 10, 15, 20, 30 ms | 4 of 4 each |

- **The shortcut itself works.** After slowly typed text, Ctrl+Shift+S opened the dialog in 20 of 20 tries.
- **With the fix** (`type_text` pauses after each character, commit `71ea9a2`): 29 of 30 checks correct in 5 launches, and Ctrl+Shift+S straight after the text opened the dialog in 5 of 5.
- **Still open:** in 1 of the 2 launches where typing began as soon as `launch_app` returned, the first letter was lost.

### Run of the repaired tests, 2026-12-25 04:16 to 04:17 UTC

21 tests, once, on `7bf1575` and the same desktop: the gate apps, `LaunchAppNewWindowGateTests` and `CaptureMetadataGateTests`. The other desktop tests were not run. **19 passed, 1 failed, 1 was skipped.**

| App | Result |
|---|---|
| Calculator | **Pass**, 3 of 3. The display showed 5 |
| Notepad | **Fail**, 3 of 4. Typed text, screenshot and Save dialog pass; saving to a file fails |
| File Explorer | **Pass**, 2 of 2, but with `select` instead of `click`, see item 5 below |
| WinForms and WPF samples | **Pass**, 2 of 2 |

- Of the other ten, nine passed. `WtLaunch_ReturnsTheNewWindowsTerminalWindow` was skipped, because Windows Terminal was open.
- **Why saving failed:** `set_value` put the full path into the file name field, and the field showed it. After a click on Save, the dialog closed and saved under the name it had suggested, in the folder it had opened with. That was a folder of the user, not of the test. The run of 01:46 most likely ended the same way: Windows recorded a file with the suggested name at that time.
- The test was changed after this run. It now goes to its own folder first, does not save until the dialog shows that folder, and types the name with the keyboard.

### Second run of the Notepad and Explorer tests, 2026-12-25 04:41 to 04:42 UTC

Six tests, once, on `d92b805`: **5 passed, 1 failed.** The changed save test passed: the file was in the folder of the test, with the right text.

**`type_text` still garbles text sometimes.** In `NotepadGate_SaveDialogOpensOnCtrlS`, `WinGuiMcp save gate` arrived as `WinGuiMcp aave gate`, and `type_text` returned `ok: true`. The pause after each character (about 30 ms, see the third session) is not always enough. The PC was slower this time: the five tests other than the save test took about 45 s instead of 23 s. The Save dialog itself opened. This is a fault of the server, not of the test.

### Full run after the fixes, 2026-12-25 16:27 to 16:29 UTC

All desktop tests (`*GateTests`), once, on `1e05ed5`, the same PC and command as the first run. No Notepad, Calculator or folder window was open before. **50 passed, none failed, none was skipped.** The server now has the fixes from #73, #76 and #78.

| App | Result |
|---|---|
| Calculator | **Pass**, 3 of 3 |
| Notepad | **Pass**, 4 of 4. The file was in the folder of the test, with the right text |
| File Explorer | **Pass**, 2 of 2. The folder is opened with `click`, the file is selected with `select` |
| WinForms and WPF samples | **Pass**, 2 of 2 |
| Settings | **Not part of this run**, checked by hand afterwards, see below |

The other 39 desktop tests passed too. `WtLaunch_ReturnsTheNewWindowsTerminalWindow` ran this time.

Three scratch checks ran just before, because the gate tests wait for the editor and the buttons themselves:

| Test | Commit | Result |
|---|---|---|
| Typing in Notepad at the normal pace, 8 new windows | `6ac15e4` | 40 of 40 texts right; before #76, 4 of 20 were wrong |
| Typing into Notepad straight after `launch_app` | `d8d29d3` | 10 of 10 launches right, with the first letter. A first round of 10 launches was logged as failed and is not counted: the scratch test read only `Edit` fields, and the editor of Notepad is a `Document` |
| First snapshot of Calculator straight after `launch_app` | `d8d29d3` | The buttons were there in 10 of 10 launches |

### Settings check by hand, 2026-12-25 17:58 to 18:02 UTC

The owner did this check on the same PC with the installed build of `a8ecb3a`. The owner typed every step in a small console that calls the server's tools and asks before each click. No agent opened or operated Settings. [SAFETY.md](SAFETY.md#restricted-targets--agents-must-not-open-or-actuate) expects a VM for this; there is none on this PC, so the owner made an exception for this check.

**Passed.** Every click went by ref, none by coordinates.

| Requirement | Result |
|---|---|
| `TR-P1-GATE-Settings-001` open and snapshot | **Pass.** First snapshot 559 ms, 124 elements. The next five took 309 to 463 ms; the target is under 2 s. All with `includeOffscreen` |
| `TR-P1-GATE-Settings-002` navigate to a page | **Pass.** Personalization with `SelectionItemPattern`, then Colors with `InvokePattern` |
| `TR-P1-GATE-Settings-003` toggle a control | **Pass.** Transparency effects, with `TogglePattern` |
| `TR-P1-GATE-Settings-004` see the new state | **Pass.** `On` became `Off` in the next snapshot, and `On` again after switching it back |

- One click was refused with `ElementNotEnabled` (from the console output; the log only has `ok: false`), 30 s after the first switch: Windows reported that element as disabled, so nothing was clicked. Why is not known; Settings may have rebuilt the page after the snapshot. With a new snapshot the same step worked.
- `launch_app` took 10.3 s, most likely because Settings was already running. The server first waits the full `waitForWindowMs` for a new window and only then returns one that was already open. This is the documented behaviour.

### What the gate still needed

1. Done: where the field can be read, `type_text` waits up to half a second for each character to show (#76), and reports `TextMismatch` if the text is still wrong (#73). An application that is busy for more than half a second can still garble text.
2. Done: `launch_app` returns a new window once it is ready (#78). This covers the first letter in Notepad.
3. Done: the same change waits until Calculator's frame holds the app (#78).
4. Done: all the gate tests ran again, see above. For another run: do not use the PC meanwhile, save and close everything in Notepad, Calculator and Explorer, and turn off session restore in Notepad ([LESSONS_LEARNED.md](../docs/LESSONS_LEARNED.md)); other desktop tests also open Notepad without checking for text in it, and `ProtectedWindowsGateTests` replaces all the text in its editor. Run them from a session on the visible desktop: in Windows session 0 Notepad crashes on start.
5. Done: the requirements and the tests ask for the same steps. The file in Explorer is selected with `select`, because `click` opens it; the Save dialog of the Windows 11 Notepad is opened with Ctrl+Shift+S and recognised by its file name field; the full path in a temporary folder is typed, because the dialog ignored `set_value`. Confirmed by the owner on 2026-12-25. The Explorer test now also opens a folder with `click`, as `TR-P1-GATE-FileExplorer-002` asks; no test did that before.
6. Done: the Settings check by hand, see above.
7. Done: the owner decided on 2026-12-25 that the gate has passed.

### Test repairs after these sessions

| Test | Now |
|---|---|
| Calculator (all three) | Wait, with a new snapshot each time, until the digit buttons are there. The sum is read from the display itself, not from a `5` anywhere in the window |
| Notepad typing | Fails unless the typed text is in the editor |
| Notepad Save dialog | Waits up to 10 s for a new dialog of the Notepad process, in any language, and for its file name field; fails without them |
| Notepad save to disk | Goes to the folder of the test through the address bar and waits until the dialog shows it. Types the name, reads it back, clicks Save without pressing Enter first, and compares the file on disk |
| Explorer rename | Finds the file with or without its extension. Opens the folder with `click` and selects the file with `select`, see item 5 above. Types only once the name is being edited |
| `OpenCalculator_IsFoundByTheFallbackWithIsNewFalse` | Waits up to 10 s for the app instead of 1 s |
| `Screenshot_DesktopFallbackFlagsACoveredWindow` | Uses two windows of the test instead of Notepad and Calculator. Why Calculator crashed in the run above stays open |
| `Screenshot_OutputPathSavesTheWindowImage` | Captures on a DPI-aware thread, as the real server does |
| `WtLaunch_ReturnsTheNewWindowsTerminalWindow` | Reported as skipped, not passed, when Windows Terminal is open or missing |
| `SecondNotepadLaunch_ReturnsAWindowNotInThePreLaunchSet` | Still passes on `Timeout`, which `wgui-tjexv` AC-4 allows |

The tests of the Calculator, Notepad and Explorer gates stop if they get a window that was already open, and the Notepad ones also if Notepad opens with text in the tab in front. They leave such a window open. They do not look at tabs behind it.

## Earlier results

Recorded: 2026-06-07 (automated gate suite + manual MCP gate)

### Build / test

| Check | Result |
|-------|--------|
| `dotnet build WinGuiMcp.sln` | pass |
| `dotnet test WinGuiMcp.sln` | pass (22 tests) |

### Gate flows (agent-automated)

| App | Pass | Notes |
|-----|------|-------|
| Calculator | partial | launch smoke, optional 2+3=, token budget metric |
| Notepad | partial | type_text, screenshot, Save dialog, optional save-to-disk |
| File Explorer | partial | folder launch + snapshot; optional F2 rename |
| WinForms sample | partial | `WinFormsGate_LaunchClickAndFill` |
| WPF sample | partial | `WpfGate_MenuDialogAndVerify` |

**Settings** — excluded from agent automation per [.agent/SAFETY.md](SAFETY.md#restricted-targets--agents-must-not-open-or-actuate). Manual operator verification on a VM only; see [docs/phases.md](../docs/phases.md) and [docs/requirements/gates/phase-1-settings.md](../docs/requirements/gates/phase-1-settings.md).

### Gate test classes

| Class | Tests |
|-------|-------|
| `Phase1GateTests` | Calculator launch, arithmetic, token budget |
| `Phase1NotepadGateTests` | type, screenshot, save dialog, save-to-disk |
| `Phase1ExplorerGateTests` | folder snapshot, rename via F2 |
| `Phase1SampleGateTests` | WinForms + WPF ref flows |

Optional gate steps exit early when UI layout/locale differs (Calculator standard mode, Explorer file list UIA).

### Manual MCP gate (2026-06-07, run 2)

Run via live `win-gui-mcp` MCP tools (refs + UIA patterns only; no coordinate clicks). Settings skipped per [SAFETY.md](SAFETY.md).

| App | Pass | Notes / error codes |
|-----|------|---------------------|
| Calculator | **yes** | 2+3= → `wait_for` text-visible `5` (168 ms). All clicks `InvokePattern`. Initial `FocusFailed`; window still focused in snapshot. |
| Notepad | **partial** | `ValuePattern` type into Document ref → Ctrl+S → Save As dialog → `set_value` filename + Invoke Save. Saved as garbled Desktop filename, not target temp path. |
| File Explorer | **partial** | Temp folder opened; `gate-rename-me` in list; file click `InvokePattern`. F2 / Rename toolbar / `set_value` → `PatternNotSupported` or `InternalError` (0x80040201); file unchanged on disk. |
| WinForms sample | **yes** | `set_value` InputTextBox → click → `wait_for` `Output: Phase gate MCP`. |
| WPF sample | **yes** | Alt+F/O → dialog `set_value` + OK → snapshot `Dialog result: Gate OK`. |

**Gate result:** **partial pass** (3/5 full, 2/5 partial).

**Remediation (addressed 2026-06-07):**

1. `TypeText` prefers `ValuePattern` when supported; `SetValue` focuses first; `Click` tolerates missing `IsOffscreen`.
2. Win11 Notepad: use **`Ctrl+Shift+S`** (real `#32770` Save As), not `Ctrl+S` (inline rename). Avoid `"Save"` title match — it hits Notepad tabs.
3. Save dialog: target `FileNameControlHost` / `Имя файла:`; click **Сохранить** by name (not `automationId` `1` — collides with list items).
4. Explorer rename: try ribbon **Rename** / **Переименовать** before F2; `Ctrl+A` SendInput fallback.
5. **Screenshot debug:** gate tests write PNGs to `%TEMP%\\WinGuiMcpGateDebug` via `GateTestHelpers.TrySaveDebugScreenshot` on failure steps (Notepad save, Explorer rename).

Re-run `/phase-gate` after MCP reload to confirm manual MCP pass.

**Remediation (open):**

1. Notepad: launch fresh instance (or close prior tabs); navigate Save As to temp folder via address bar ref before `set_value`.
2. Explorer rename: Phase 2 `select` + inline-edit detection; F2 rename mode may need event-driven `wait_for` before typing.

### Manual MCP gate (2026-06-07, run 1 — superseded)

### Sample app paths

- WinForms: `samples/WinGuiMcp.WinFormsSample/WinGuiMcp.WinFormsSample.csproj`
- WPF: `samples/WinGuiMcp.WpfSample/WinGuiMcp.WpfSample.csproj`

### MCP setup

1. `dotnet build WinGuiMcp.sln`
2. Copy `.cursor/mcp.example.json` → `.cursor/mcp.json`
3. Reload MCP in Cursor (server key: `win-gui-mcp`)

### Informational metrics (measured in tests)

- Calculator tree token target: < 8k tokens (char-length heuristic in test)
