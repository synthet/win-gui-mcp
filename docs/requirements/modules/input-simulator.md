# Input simulator module requirements

**Target path:** `src/WinGuiMcp/Action/InputSimulator.cs`

**Spec refs:** [architecture.md#action-layer-puppeteer](../../architecture.md#action-layer-puppeteer), [stack.md#stack-by-layer](../../stack.md#stack-by-layer)

---

### TR-P1-MOD-InputSimulator-001 - SendInput-only input

**Priority:** Must  
**Depends on:** —  
**Spec refs:** [architecture.md#control-stack-resolution-order](../../architecture.md#control-stack-resolution-order)

**Requirement:** Fallback input SHALL use P/Invoke **SendInput** only. The server SHALL NOT use `mouse_event`, keyboard `PostMessage`, hooks, or virtual HID.

**Acceptance criteria:**
- [ ] Code search shows no `mouse_event` for actuation.
- [ ] Hotkey and type SendInput paths documented.

**Verification:** `dotnet build WinGuiMcp.sln`; code review / grep.

**Out of scope:** SendMessage for known contracts ([architecture.md](../../architecture.md#control-stack-resolution-order), row 5); `ClassicControl` does that, never with keyboard messages.

---

### TR-P1-MOD-InputSimulator-002 - Focus before fallback click

**Priority:** Must  
**Depends on:** TR-P1-MOD-InputSimulator-001, TR-P1-MOD-WindowEnumerator-001  
**Spec refs:** [tools.md#click](../../tools.md#click), [security.md#threat-model](../../security.md#threat-model)

**Requirement:** Before SendInput click at bbox center, the server SHALL ensure target window is foreground via `focus_window` semantics.

**Acceptance criteria:**
- [ ] SendInput click after focus succeeds on standard apps.
- [ ] Focus failure surfaces `FocusFailed`.

**Verification:** `(manual)` Click via ref on background window.

**Out of scope:** Cross-thread input without focus.

---

### TR-P1-MOD-InputSimulator-003 - Hotkey and unicode typing

**Priority:** Must  
**Depends on:** TR-P1-MOD-InputSimulator-001  
**Spec refs:** [tools.md#hotkey](../../tools.md#hotkey), [tools.md#type_text](../../tools.md#type_text)

**Requirement:** Simulator SHALL parse modifier chords (`ctrl+s`, etc.) and emit Unicode keystrokes for `type_text` SendInput path.

**Acceptance criteria:**
- [ ] Invalid chord → `InvalidArgument`.
- [ ] Punctuation presses the key named as on a US keyboard; a character that names no key → `InvalidArgument`, and nothing is sent.
- [ ] `submit: true` sends Enter after text.
- [ ] Arrow keys, Home, End, Page Up, Page Down, Insert, Delete and Win carry `KEYEVENTF_EXTENDEDKEY`, so NumLock does not change them.
- [ ] When Windows takes only a part of the events, the keys that are down are let go, and the error has `outcomeUnknown: true`.
- [ ] At least 15 ms pass after each character, and a long text is not cut off by the call deadline.
- [ ] Where the focused field can be read, the server waits after each character until the field has changed, for 0.5 s per character and 30 s per call at most, and no longer after two characters in a row without a change.
- [ ] Typing stops with `FocusFailed` when another window takes the foreground, with or without `handle`.

**Verification:** `(manual)` Notepad hotkey Ctrl+S and type_text.

**Out of scope:** Locale-specific dead keys exhaustive matrix.

---

### TR-P1-MOD-InputSimulator-004 - Point click escape hatch

**Priority:** Must  
**Depends on:** TR-P1-MOD-InputSimulator-002  
**Spec refs:** [tools.md#click](../../tools.md#click)

**Requirement:** `click` with `point` `{x,y}` SHALL use SendInput only (no ref lookup). This path is for debugging, not gate acceptance.

**Acceptance criteria:**
- [ ] Point clicks work in physical pixels, and the pointer lands on the exact pixel of the main monitor.
- [ ] `left` and `right` arrive as asked when the user has swapped the mouse buttons.
- [ ] When a click or drag breaks off with the button down, the server tries to let it go, and the error has `outcomeUnknown: true`.
- [ ] With `handle`, point `click`, `scroll` and `drag` send nothing unless that window holds the foreground (`FocusFailed`, ADR-0002) and is the one at the (start) point, or owns the popup there (`VisibilityMismatch`).
- [ ] Point `click`, `scroll` and `drag` send nothing when the window at the (start) point has moved or is another one than in the newest screenshot that showed the point (`VisibilityMismatch` with `stale: true`, ADR-0004).
- [ ] Gate docs forbid point-only flows.

**Verification:** `(manual)` Debug click at known coordinate.

**Out of scope:** Gate validation via point clicks.
