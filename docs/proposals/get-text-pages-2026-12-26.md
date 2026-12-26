# Spec: long text in parts (`get_text`)

**Status:** Accepted by the owner on 2026-12-26 for the default (section 7), see [ADR-0006](../adr/0006-get-text-pages.md). Built; [tools.md](../tools.md#get_text-implemented) is the authority.
**Date:** 2026-12-26
**Phase:** 2
**Related:** [adoption proposal](computer-use-landscape-2026-12-24.md) section 3, feature 5
**Ticket:** none yet

## 1. Summary

`get_text` returns the first 10,000 characters of a text and says when there is more and how to read on. Today it returns everything, however long. Short texts give the same result as before.

The idea comes from HCU ([`WindowsTextRead.cs`](https://github.com/microsoft/Hybrid-Computer-Use/blob/3dce91a97018837ea4bf5522924e6851ec2cb4a0/computer-use/native/windows/ComputerUse.Windows.Runtime/WindowsTextRead.cs), MIT). No code is copied.

## 2. Problem

One call on an open log file or a long document puts all of it into the agent's context. The agent cannot know the length before, and cannot ask for less.

## 3. Behaviour

### 3.1 Input

`{ ref, start?, limit? }`

| Argument | Meaning | Default |
|---|---|---|
| `start` | Position of the first character to return, 0 or more | 0 |
| `limit` | How many characters to return at most, 1 or more. There is no upper bound, so `limit: 2147483647` returns everything, from any `start` | 10000 |

- Positions and lengths count UTF-16 units, as .NET strings do. An emoji counts as two. Callers pass `nextStart` back and do not count themselves.
- A `start` below 0 or a `limit` below 1 is `InvalidArgument`, before the element is looked at.
- **A value that cannot be read is never ignored.** Otherwise the caller would get the first part again and again.
  - Through `execute_tool` and in a scenario, everything but a whole number in the range of an integer is `InvalidArgument`. Today the catalog would ignore `start: "10000"`. A number such as `4000.0` is fine, because scenario expressions produce it.
  - In a direct call the MCP SDK reads the value before the tool sees it. It takes `"10000"` as the number, and answers `1.5`, `4000.0` or `"abc"` with its own error without a code. That stays as it is for every tool.
- `null` counts as left out, as for other arguments.

### 3.2 Result

| Field | When |
|---|---|
| `ok`, `ref`, `text` | Always, except for a password field (3.4) |
| `start`, `total` | When the caller passed `start` or `limit`, or when something is left after this part. `total` is the length of the whole text |
| `truncated: true`, `nextStart` | Only when something is left after this part. The next call passes `nextStart` as `start` |

- So a text of up to 10,000 characters, read without the new arguments, gives exactly `{ ok, ref, text }` as today.
- The last part has `start` and `total`, but neither `truncated` nor `nextStart`.
- `start` equal to `total` gives an empty `text`. This is no error, because it is where a reader ends up that waits for more.
- `start` above `total` is `InvalidArgument` with `details: { total }`. The text has probably become shorter: start again.

### 3.3 Where a part ends

A part never splits a surrogate pair, because half of one is no valid text in JSON.

- If the end would split a pair, the part ends before it. If nothing would be left then (`limit: 1` on an emoji), the part holds the whole pair, one unit more than `limit`.
- If `start` lies inside a pair, the part begins at the start of the pair, and `start` in the result says so.
- So `nextStart` is always above the `start` that was passed, and a reader always gets to the end.
- A lone half that the application itself supplies is no error. As today, the JSON of the answer has a replacement character in its place.
- Line breaks (`\r\n`) and combined characters may be split. Joining the parts gives what one full read would give.

### 3.4 Password fields

A password field returns `{ ok, ref, protected: true }`, as today, whatever valid `start` and `limit` were passed. It has no `total`, and no error for a `start` above it, because both would give away the length. The check runs on every call.

### 3.5 Text that changes

Every call reads the text of that moment. The server keeps no copy between calls. If `total` differs from the last part, the text has changed, and the parts may not fit together. A change that keeps the length is not noticed.

- A log that only grows: read up to the `total` of the first part, and later go on from there.
- Any other text that keeps changing: read it in one call with a high `limit`. Starting again at every change might never end.

A new `snapshot` between two parts makes the ref stale, as for every tool.

### 3.6 Text at the end

An agent that types at the end of a long document and checks with `get_text` does not see the new text in the first part. `total` helps: read again with `start` near `total`. tools.md, the description of the tool and the server instructions must say this, because the instructions tell agents to verify with `get_text`.

### 3.7 Scenarios

A step gets the first part as well. A scenario that needs everything sets a high `limit`, which is simpler than joining parts. [scenarios.md](../scenarios.md) must say so and warn about two traps:

- **An assertion that a text is absent passes wrongly when that text comes later.**
- The last part has no `nextStart`, so `save: { next: $.nextStart }` gives `null`, and `start: "${next}"` then reads the first part again. A `wait_until` that reads on must also stop at `next == null`.

[`notepad-roundtrip`](../../samples/scenarios/notepad-roundtrip.scenario.yaml) gets an explicit `limit`.

**Secrets.** A scenario replaces its secrets with `***` in every text that contains one. A cut can leave only a piece of a secret in a part, and that piece would not be found. So when a part does not hold the whole text, the engine also hides the piece of a secret at its beginning or end, and a part that lies inside a secret. As for whole secrets, fewer than 3 characters are not hidden. The piece is then hidden in the whole report, like a secret of its own, and so is an ordinary word that is equal to it. Only a side that was really cut is checked: the beginning when `start` is above 0, the end when `truncated` is set. This covers scenarios only: a direct call has no secrets.

Two gaps remain, and [scenarios.md](../scenarios.md) names them: a `limit` of 1 or 2, and a secret that only a scenario called after the read declares. A high `limit` avoids both.

## 4. How

- The server reads the whole text as today and cuts the part out. `TextPattern` could stop after a number of characters, but then `total` would be unknown. Each part therefore costs as much time as a full read today, and very long texts can still end with `Timeout`.
- The cut is a pure function on the text, `start` and `limit`, used in `ToolService.GetText`. `PatternExecutor.GetText` keeps returning the whole text. So all three sources (`TextPattern`, `ValuePattern`, `Name`) behave the same.
- Another host of `WinGuiMcp.Core` that calls `ToolService.GetText(ref)` gets the new default too.
- A dry run does not check the values of `start` and `limit`, as with most other arguments. It says `valid: true` for them.
- The engine adds the pieces of 3.7 to the texts that it already hides in a run. It does so before the output of the step is shortened for the receipt. They are saved at a checkpoint with the others, encrypted.

## 5. Not part of this

- **Snapshots.** `snapshot`, `get_properties` and `snapshotDelta` return the `value` of an element without a limit, so a long text in a simple text box still arrives whole there. A limit for them needs its own decision. It must shorten only the returned copy, because `find_element` with `by: "text"` searches the full value.
- Fewer elements in a snapshot (`wgui-8f7yq`).
- Reading only the visible or the selected text, and searching in a text.
- HCU's upper bound of 4,000 characters for a part, its refusal of texts above 1 MiB and its error for invalid UTF-16. Each would break a read that works today. It also reads the text twice per call to notice changes. That doubles the time and says nothing about changes between two calls.

## 6. Acceptance criteria

| # | Criterion |
|---|---|
| AC-1 | WHEN a text has at most 10,000 characters and neither `start` nor `limit` is passed THEN the result has exactly `ok`, `ref` and `text`; WHEN it has 10,001 and no surrogate pair at the cut THEN the result holds the first 10,000, `truncated: true`, `start: 0`, `total: 10001` and `nextStart: 10000` |
| AC-2 | WHEN a reader follows `nextStart` until it is missing THEN the joined parts equal the text, for limits from 1 up, with emoji at the borders, `\r\n` and lone halves of pairs, and no part ends or begins inside a pair. This is tested on the function that cuts, before the text becomes JSON. WHEN `limit` is 2147483647 and `start` is above 0 THEN the result holds the rest of the text |
| AC-3 | For a field that is no password field: WHEN `start` equals `total` THEN `text` is empty; WHEN it is above THEN `InvalidArgument` with `total` in the details; WHEN `start` is below 0 or `limit` below 1 THEN `InvalidArgument` without reading the element |
| AC-4 | WHEN `execute_tool` or a scenario step, each without a dry run, passes `start` or `limit` as text, as a fraction or beyond the range of an integer THEN `InvalidArgument`; WHEN it passes `4000.0` THEN it works; WHEN it passes `null` THEN the default applies |
| AC-5 | WHEN the field is a password field THEN the result is exactly `ok`, `ref` and `protected`, with every valid `start`, also a very high one |
| AC-6 | WHEN the text comes from `TextPattern`, `ValuePattern` or `Name` THEN the parts are the same; WHEN a real text box holds more than 10,000 characters THEN `get_text` reads all of it in parts (window test, CI only) |
| AC-7 | The direct tool, `execute_tool` and a scenario step accept the arguments and give the same result. The golden tool surface changes only for `get_text` |
| AC-8 | [tools.md](../tools.md), [errors.md](../errors.md) (with `total` and a row for `get_text`), [scenarios.md](../scenarios.md), [requirements/tools/get_text.md](../requirements/tools/get_text.md), the server instructions and the description of the tool say what 3.1 to 3.7 require of them, and `notepad-roundtrip` passes a `limit` |
| AC-9 | WHEN a cut leaves 3 or more characters of a scenario secret that is known at that moment in a part, at its beginning, at its end or as the whole part, THEN neither the receipt nor the returned variables nor a checkpoint message contain that piece, also after a checkpoint; WHEN nothing was cut THEN nothing more is hidden than today |

All but the window test in AC-6 can be tested without a desktop.

## 7. Decisions

| Choice | Why | Decided by |
|---|---|---|
| First part by default, more on request | A long document does not fill the context by surprise | owner, 2026-12-26 |
| 10,000 characters | About 2,500 tokens of English text: enough for most fields. Other scripts cost more, because the JSON of the answer writes each of their characters as an escape of six | author; the owner may change it |
| No upper bound for `limit` | Scenarios need a way to get everything | author |
| `total` in the result | Shows how much is left, reaches the end of the text, and shows changes | author |
| Unreadable numbers are an error | Ignoring them would repeat the first part without a sign | author |
| Pieces of scenario secrets are hidden | Otherwise the new default would weaken what [scenarios.md](../scenarios.md) promises today | author |
