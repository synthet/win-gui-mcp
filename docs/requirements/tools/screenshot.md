# screenshot tool requirements

Schema: [tools.md#screenshot](../../tools.md#screenshot).

**Target path:** `src/WinGuiMcp/Tools/ScreenshotTool.cs`

---

### TR-P1-TOOL-Screenshot-001 - PNG image block output

**Priority:** Must  
**Depends on:** TR-P1-MOD-WindowCapture-001, TR-P1-MOD-WindowCapture-002  
**Spec refs:** [tools.md#screenshot](../../tools.md#screenshot)

**Requirement:** Tool SHALL return the PNG as an MCP `image` content block and the metadata (mimeType image/png, width, height, origin, scale) as JSON without the pixels (`wgui-ogs3n`). WGC primary, BitBlt fallback.

**Acceptance criteria:**
- [ ] Window handle capture matches visible window bounds.
- [ ] Omit handle for full screen per spec.

**Verification:** MCP `tools/call` name=`screenshot`, arguments=`{"handle":<hwnd>}`

**Out of scope:** Primary navigation via screenshots; vision pipeline.

---

### TR-P1-TOOL-Screenshot-002 - scale and region

**Priority:** Should  
**Depends on:** TR-P1-TOOL-Screenshot-001  
**Spec refs:** [tools.md#screenshot](../../tools.md#screenshot)

**Requirement:** Tool SHALL support optional `scale` (0.1–1.0) and a region crop given as `regionX`, `regionY`, `regionWidth`, `regionHeight` (all four or none; [ADR-0002](../../adr/0002-operator-gaps.md)).

**Acceptance criteria:**
- [ ] scale reduces output dimensions appropriately.

**Verification:** `(manual)` screenshot with scale 0.5.

**Out of scope:** DXGI capture (Phase 2).

---

### TR-P1-TOOL-Screenshot-003 - Errors

**Priority:** Must  
**Depends on:** TR-P1-TOOL-Screenshot-001  
**Spec refs:** [errors.md#per-tool-error-mapping](../../errors.md#per-tool-error-mapping)

**Requirement:** Tool SHALL return `WindowGone`, `CaptureFailed` as documented.

**Acceptance criteria:**
- [ ] Occluded or invalid window fails structured, no hang.

**Verification:** `(manual)` closed window screenshot.

**Out of scope:** Secure desktop capture.

---

### TR-P2-TOOL-Screenshot-004 - outputPath

**Priority:** Should (Phase 2)  
**Depends on:** TR-P1-TOOL-Screenshot-001  
**Spec refs:** [tools.md#screenshot](../../tools.md#screenshot), [security.md#data-handling](../../security.md#data-handling)

**Requirement:** With `outputPath`, the tool SHALL write the PNG inside the capture root and return `path`, `bytes` and `sha256` with the other metadata and no image block ([ADR-0002](../../adr/0002-operator-gaps.md), `wgui-7zzf7`).

**Acceptance criteria:**
- [ ] A path outside the capture root, or one that is not `.png`, fails with `InvalidArgument` before capturing, and nothing is written.

**Verification:** `ScreenshotOutputPathTests`.

---

### TR-P2-TOOL-Screenshot-005 - frameHash

**Priority:** Should (Phase 2)  
**Depends on:** TR-P1-TOOL-Screenshot-001  
**Spec refs:** [tools.md#screenshot](../../tools.md#screenshot)

**Requirement:** Every successful capture SHALL return `frameHash`, the 256-bit dHash of the returned image ([ADR-0002](../../adr/0002-operator-gaps.md), `wgui-4mx5e`).

**Acceptance criteria:**
- [ ] Two captures of an unchanged window, also with a blinking caret, normally differ in at most 3 bits, and a scroll by one notch in more. The exceptions are in tools.md.

**Verification:** `FrameHashTests` (drawn pages), `RegionWaitWindowTests` (a real window).
