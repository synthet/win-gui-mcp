# type_text tool requirements

Schema: [tools.md#type_text](../../tools.md#type_text).

**Target path:** `src/WinGuiMcp/Tools/TypeTextTool.cs`

---

### TR-P1-TOOL-TypeText-001 - ValuePattern vs SendInput

**Priority:** Must  
**Depends on:** TR-P1-MOD-PatternExecutor-003, TR-P1-MOD-InputSimulator-003  
**Spec refs:** [tools.md#type_text](../../tools.md#type_text)

**Requirement:** Tool SHALL use ValuePattern.SetValue when the `ref` element supports a writable ValuePattern (`method` `auto` or `pattern`), replacing the value unless `append: true`. Otherwise SendInput Unicode keystrokes, sent only after keyboard focus is confirmed on the `ref` element or a descendant; if it is not keyboard-focusable or focus cannot be confirmed, fail with `FocusFailed` and send nothing (`wgui-q1qxw`). With `handle` and no `ref`, the window is checked for protection, then focused and verified, before anything is typed (`wgui-vikzx`). For classic drop-down lists, combo boxes and multi-line text fields, window messages take the place of ValuePattern.SetValue ([tools.md](../../tools.md#set_value)). Report `method: ValuePattern`, `WindowMessage` or SendInput equivalent; keyboard results include `target`.

**Acceptance criteria:**
- [ ] Optional `ref` focuses element via UIA SetFocus first.
- [ ] No PostMessage keyboard.

**Verification:** `(manual)` Notepad type_text without ref (foreground).

**Out of scope:** A configurable or human-like typing speed. The pace is TR-P1-MOD-InputSimulator-003.

---

### TR-P1-TOOL-TypeText-002 - submit and clearFirst

**Priority:** Must  
**Depends on:** TR-P1-TOOL-TypeText-001  
**Spec refs:** [tools.md#type_text](../../tools.md#type_text)

**Requirement:** `submit: true` SHALL send Enter after text only when keyboard focus is confirmed on the `ref` target, and report `submitted` (`false` when skipped); without `ref`, only while the window that got the text still holds the foreground. `clearFirst: true` replaces the value on the ValuePattern path and sends Ctrl+A only after focus is confirmed on the SendInput path.

**Acceptance criteria:**
- [ ] File Explorer rename flow can confirm with submit if needed.

**Verification:** `/phase-gate` flows using type_text.

**Out of scope:** IME composition exhaustive testing.

---

### TR-P1-TOOL-TypeText-003 - includeSnapshot

**Priority:** Must  
**Depends on:** TR-P1-TOOL-TypeText-001  
**Spec refs:** [tools.md#includesnapshot-on-action-tools](../../tools.md#includesnapshot-on-action-tools)

**Requirement:** Optional includeSnapshot behaves same as click tool TR.

**Acceptance criteria:**
- [ ] Full tree refresh in snapshotDelta when true.

**Verification:** `(manual)` type_text with includeSnapshot.

**Out of scope:** Phase 2 warnings.

---

### TR-P1-TOOL-TypeText-004 - Check after typing

**Priority:** Must  
**Depends on:** TR-P1-TOOL-TypeText-001, TR-P1-TOOL-TypeText-002  
**Spec refs:** [tools.md#type_text](../../tools.md#type_text), [errors.md](../../errors.md)

**Requirement:** After typing with the keyboard and before Enter, the tool SHALL read the focused field where a writable ValuePattern allows it, report `verified: true` when the text is there, and fail with `TextMismatch` (`outcomeUnknown: true`) when it is not. It SHALL NOT read a password field, type the text again, send Enter after a mismatch, or put the text into the error. Text that cannot be checked is not an error: `verified` is then missing.

**Acceptance criteria:**
- [ ] A garbled text gives `TextMismatch`, without Enter, with and without `ref`.
- [ ] A scenario with `retry` does not type it again.
- [ ] Text that arrives late, completion and a hidden input field give no error.

**Verification:** `TypedTextTests` (headless); `(manual)` Notepad without a pause between the characters.

**Out of scope:** Preventing the loss: that is the pace in TR-P1-MOD-InputSimulator-003.
