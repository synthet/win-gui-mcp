# Phase 1 gate results

**Latest run:** 2026-12-25 01:46 to 01:49 UTC, commit `eccdb41`. **The gate does not pass.** New Phase 2 features keep waiting.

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
| `CalculatorGate_ArithmeticFlow2Plus3Equals5` | Early exit, button `2` not found | Open. `launch_app` returns Calculator's frame before the app is inside it, so the snapshot may have been too early |
| `OpenCalculator_IsFoundByTheFallbackWithIsNewFalse` | The frame still held no app 1 s after the launch | Open, see above. Related: `wgui-1dtba`, `wgui-rdlye` |
| `Screenshot_DesktopFallbackFlagsACoveredWindow` | `occluded` was `false` | Probably the environment: `CalculatorApp.exe` 11.2607.0.0 crashed in `Windows.UI.Xaml.dll` (0xc0000005) during this test, and Calculator was the covering window. It is the only Calculator crash in this run |
| `NotepadGate_SaveToFileOnDisk` | `WindowGone` in `TryClickSaveInDialog` | Most likely the test helper: Enter after the file name had already closed the dialog, and the helper then focuses it again. Known from `wgui-ga4ql` (cancelled). Whether the file was saved is not known |
| `NotepadGate_SaveDialogOpensOnCtrlS` | Early exit, no Save dialog found | Open. The test looks for the dialog once, after 800 ms. Its second check looks for `Save` in the Notepad window, not in a dialog |
| `ExplorerGate_RenameFileViaHotkey` | Early exit, file not in the list | Test: it looks for `gate-rename-me.txt`, but Explorer shows names without the extension on this PC |
| `Screenshot_OutputPathSavesTheWindowImage` | Window rectangle 96, 96, 727 x 487 instead of 120, 120, 909 x 609 | Test: at 125% scale, the capture runs on the server's worker thread, which is not DPI-aware in the test process. The real server is DPI-aware through its manifest |

### Screen capture

- **`wgc` could not be exercised.** Every capture that reported its method used `printWindow`. The origin, the scale and the file of a `wgc` capture are therefore still unchecked.
- **Suspected cause, from reading the code only:** `GraphicsCaptureInterop.TryCreateItemForWindow` converts the COM object with `as GraphicsCaptureItem`. On .NET 5 and later that probably gives `null`, and the fallback hides it.
- `printWindow` captures were correct: an element's centre was off by at most 0.5 px at scales 1, 0.5, 0.3 and 0.1.

### Before the next run

1. Find out why Calculator's frame is empty, and whether `launch_app` should wait for the app.
2. Find out why no capture reported `wgc`.
3. Repair the tests: Notepad save, Explorer rename, DPI in the `outputPath` test, and early exits that count as passed.
4. Do the Settings check by hand.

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
