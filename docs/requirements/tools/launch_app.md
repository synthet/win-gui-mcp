# launch_app tool requirements

Schema: [tools.md#launch_app](../../tools.md#launch_app).

**Target path:** `src/WinGuiMcp/Tools/LaunchAppTool.cs`

---

### TR-P1-TOOL-LaunchApp-001 - Path launch

**Priority:** Must  
**Depends on:** TR-P1-MOD-WindowEnumerator-001  
**Spec refs:** [tools.md#launch_app](../../tools.md#launch_app)

**Requirement:** Tool SHALL start process via `path` (and optional `args`), poll for new top-level window until `waitForWindowMs` (default 10000), return handle, title, pid. Zero-size helper windows are never returned, and the remaining matches are ranked as in tools.md (`wgui-t1saf`).

**Acceptance criteria:**
- [ ] Successful launch returns `ok: true` with valid handle.
- [ ] Timeout → `Timeout` or `LaunchFailed` per errors.md.

**Verification:** MCP `tools/call` name=`launch_app`, arguments=`{"path":"calc.exe"}`

**Out of scope:** UAC elevation of target.

---

### TR-P1-TOOL-LaunchApp-002 - AUMID launch

**Priority:** Should  
**Depends on:** TR-P1-TOOL-LaunchApp-001  
**Spec refs:** [tools.md#launch_app](../../tools.md#launch_app)

**Requirement:** Tool SHALL support `appUserModelId` launch via shell when path not provided (oneOf schema).

**Acceptance criteria:**
- [ ] Store/UWP apps with known AUMID can be launched when specified in gate flows.

**Verification:** `(manual)` AUMID launch if used in gate; else defer to Settings app manual open.

**Out of scope:** Arbitrary URI schemes.

---

### TR-P1-TOOL-LaunchApp-003 - Ready window

**Priority:** Must  
**Depends on:** TR-P1-TOOL-LaunchApp-001  
**Spec refs:** [tools.md#launch_app](../../tools.md#launch_app)

**Requirement:** Tool SHALL return a new window only once it is ready as defined in tools.md: an app frame holds its app, and a foreground window has a settled keyboard focus. The extra wait ends 3 seconds after that window was found, within `waitForWindowMs`; then the window is returned as it is. No UIA calls are made for this.

**Acceptance criteria:**
- [ ] An empty or cloaked app frame is not returned before the limit.
- [ ] Before the limit, a window that becomes a child of a frame is not returned; the frame is.
- [ ] A window that never gets the focus is still returned, not `Timeout`.

**Verification:** `LaunchReadyTests` (headless); `(manual)` type into Notepad and take a snapshot of Calculator straight after `launch_app`.

**Out of scope:** Waiting until the application has loaded its content.
