# Tasks: the next features to adopt

Spec: [adoption-next-2026-12-26.md](adoption-next-2026-12-26.md). Each task is one pull request. Section 2 of the spec names the pattern to follow for each task, section 4 the tickets that already exist.

T-3 comes before T-5, because refs that live longer meet reused handles more often. T-6 also waits for T-1, because it reports changes behind the cut of a long field. T-9 waits for T-2 and T-8: it has to say how they apply to each step. T-1, T-2, T-3, T-4, T-7 and T-8 do not depend on each other.

T-7 needs an interface in `WinGuiMcp.Core`, because direct calls, `execute_tool` and scenario steps meet only there and Core cannot use the server project. The log itself stays in `src/WinGuiMcp/Observability/`.

## Traceability matrix

| AC | Tasks |
|----|-------|
| AC-1 | T-1 |
| AC-2 | T-1 |
| AC-3 | T-1 |
| AC-4 | T-1 |
| AC-5 | T-2 |
| AC-6 | T-2 |
| AC-7 | T-2 |
| AC-8 | T-3 |
| AC-9 | T-3 |
| AC-10 | T-3 |
| AC-11 | T-4 |
| AC-12 | T-5 |
| AC-13 | T-5 |
| AC-14 | T-6 |
| AC-15 | T-6 |
| AC-16 | T-7 |
| AC-17 | T-7 |
| AC-18 | T-7 |
| AC-19 | T-8 |
| AC-20 | T-8 |
| AC-21 | T-8 |
| AC-22 | T-9 |
| AC-23 | T-1 |
| AC-24 | T-2 |
| AC-25 | T-7 |

## Task table

| ID | Task | Owner role | Files / areas | Depends on | ACs | Verification |
|----|------|------------|---------------|------------|-----|--------------|
| T-1 | Limit long values and names in snapshot and get_properties | backend | src/WinGuiMcp.Core/Perception/UemModels.cs, src/WinGuiMcp.Core/Perception/UiaSnapshotBuilder.cs, src/WinGuiMcp.Core/Tools/TextPart.cs, src/WinGuiMcp.Core/Tools/ToolService.cs, docs/tools.md, docs/data-model.md, docs/adr/, src/WinGuiMcp.Core/Scenarios/ScenarioEngine.cs, docs/scenarios.md | - | AC-1, AC-2, AC-3, AC-4, AC-23 | dotnet build WinGuiMcp.sln; dotnet test tests/WinGuiMcp.Tests/WinGuiMcp.Tests.csproj --filter "FullyQualifiedName!~GateTests&FullyQualifiedName!~WindowTests&FullyQualifiedName!~ElementGoneTests&FullyQualifiedName!~HungAppTests&FullyQualifiedName!~ErrorAfterActingTests&FullyQualifiedName!~CursorOverlay&FullyQualifiedName!~UiaRecoveryTests&FullyQualifiedName!~ActiveModalTests&FullyQualifiedName!~ListWindowsGeometryTests"; window tests only in CI |
| T-2 | Switch off single tools by a setting | backend | src/WinGuiMcp.Core/Common/ReadOnlyMode.cs, src/WinGuiMcp.Core/Tools/ToolCatalogRegistry.cs, src/WinGuiMcp.Core/Tools/ToolService.cs, src/WinGuiMcp.Core/Scenarios/ScenarioEngine.cs, src/WinGuiMcp/Program.cs, docs/tools.md, docs/adr/, src/WinGuiMcp.Core/Scenarios/WinGuiToolStepProvider.cs, src/WinGuiMcp.Core/Scenarios/ScenarioHosting.cs, src/WinGuiMcp.Core/WinGuiCoreServiceCollectionExtensions.cs, src/WinGuiMcp/Tools/ScenarioTools.cs, docs/errors.md, docs/scenarios.md, docs/security.md | - | AC-5, AC-6, AC-7, AC-24 | dotnet build WinGuiMcp.sln; dotnet test tests/WinGuiMcp.Tests/WinGuiMcp.Tests.csproj --filter "FullyQualifiedName!~GateTests&FullyQualifiedName!~WindowTests&FullyQualifiedName!~ElementGoneTests&FullyQualifiedName!~HungAppTests&FullyQualifiedName!~ErrorAfterActingTests&FullyQualifiedName!~CursorOverlay&FullyQualifiedName!~UiaRecoveryTests&FullyQualifiedName!~ActiveModalTests&FullyQualifiedName!~ListWindowsGeometryTests"; window tests only in CI |
| T-3 | Refuse a window handle that another window has taken over | backend | src/WinGuiMcp.Core/Platform/WindowEnumerator.cs, src/WinGuiMcp.Core/Session/SnapshotSession.cs, src/WinGuiMcp.Core/Session/RefEntry.cs, src/WinGuiMcp.Core/Tools/ToolService.cs, docs/tools.md, docs/errors.md, docs/adr/, src/WinGuiMcp.Core/Platform/ActionEffects.cs, src/WinGuiMcp.Core/Platform/RelatedWindows.cs | - | AC-8, AC-9, AC-10 | dotnet build WinGuiMcp.sln; dotnet test tests/WinGuiMcp.Tests/WinGuiMcp.Tests.csproj --filter "FullyQualifiedName!~GateTests&FullyQualifiedName!~WindowTests&FullyQualifiedName!~ElementGoneTests&FullyQualifiedName!~HungAppTests&FullyQualifiedName!~ErrorAfterActingTests&FullyQualifiedName!~CursorOverlay&FullyQualifiedName!~UiaRecoveryTests&FullyQualifiedName!~ActiveModalTests&FullyQualifiedName!~ListWindowsGeometryTests"; window tests only in CI |
| T-4 | Specify refs that survive a new snapshot | docs | docs/proposals/, docs/adr/ | - | AC-11 | Independent review of the documents; owner answers the open questions |
| T-5 | Keep refs over a new snapshot when the element is certainly the same | backend | src/WinGuiMcp.Core/Session/RefTable.cs, src/WinGuiMcp.Core/Session/SnapshotSession.cs, src/WinGuiMcp.Core/Perception/UiaSnapshotBuilder.cs, docs/data-model.md, docs/tools.md, docs/errors.md, src/WinGuiMcp/Tools/ServerInstructions.cs | T-3, T-4 | AC-12, AC-13 | dotnet build WinGuiMcp.sln; dotnet test tests/WinGuiMcp.Tests/WinGuiMcp.Tests.csproj --filter "FullyQualifiedName!~GateTests&FullyQualifiedName!~WindowTests&FullyQualifiedName!~ElementGoneTests&FullyQualifiedName!~HungAppTests&FullyQualifiedName!~ErrorAfterActingTests&FullyQualifiedName!~CursorOverlay&FullyQualifiedName!~UiaRecoveryTests&FullyQualifiedName!~ActiveModalTests&FullyQualifiedName!~ListWindowsGeometryTests"; window tests only in CI |
| T-6 | Return only what changed since an earlier snapshot | backend | src/WinGuiMcp.Core/Perception/UemModels.cs, src/WinGuiMcp.Core/Session/SnapshotSession.cs, src/WinGuiMcp.Core/Tools/ToolService.cs, docs/tools.md, docs/data-model.md, docs/adr/ | T-1, T-5 | AC-14, AC-15 | dotnet build WinGuiMcp.sln; dotnet test tests/WinGuiMcp.Tests/WinGuiMcp.Tests.csproj --filter "FullyQualifiedName!~GateTests&FullyQualifiedName!~WindowTests&FullyQualifiedName!~ElementGoneTests&FullyQualifiedName!~HungAppTests&FullyQualifiedName!~ErrorAfterActingTests&FullyQualifiedName!~CursorOverlay&FullyQualifiedName!~UiaRecoveryTests&FullyQualifiedName!~ActiveModalTests&FullyQualifiedName!~ListWindowsGeometryTests"; window tests only in CI |
| T-7 | Action log with secrets removed before writing | backend | src/WinGuiMcp/Observability/, src/WinGuiMcp.Core/Tools/ToolCatalogRegistry.cs, src/WinGuiMcp.Core/Scenarios/ScenarioEngine.cs, docs/security.md, docs/architecture.md, docs/requirements/modules/observability.md, docs/adr/, src/WinGuiMcp.Core/Common/, src/WinGuiMcp/Tools/Phase1Tools.cs, src/WinGuiMcp/Tools/ScenarioTools.cs, src/WinGuiMcp/Program.cs | - | AC-16, AC-17, AC-18, AC-25 | dotnet build WinGuiMcp.sln; dotnet test tests/WinGuiMcp.Tests/WinGuiMcp.Tests.csproj --filter "FullyQualifiedName!~GateTests&FullyQualifiedName!~WindowTests&FullyQualifiedName!~ElementGoneTests&FullyQualifiedName!~HungAppTests&FullyQualifiedName!~ErrorAfterActingTests&FullyQualifiedName!~CursorOverlay&FullyQualifiedName!~UiaRecoveryTests&FullyQualifiedName!~ActiveModalTests&FullyQualifiedName!~ListWindowsGeometryTests"; window tests only in CI |
| T-8 | Report the state of the target before and after an action | backend | src/WinGuiMcp.Core/Platform/ActionEffects.cs, src/WinGuiMcp.Core/Tools/ToolService.cs, src/WinGuiMcp.Core/Perception/UiaSnapshotBuilder.cs, docs/tools.md, docs/adr/, src/WinGuiMcp.Core/Platform/UiaDispatcher.cs, docs/data-model.md | - | AC-19, AC-20, AC-21 | dotnet build WinGuiMcp.sln; dotnet test tests/WinGuiMcp.Tests/WinGuiMcp.Tests.csproj --filter "FullyQualifiedName!~GateTests&FullyQualifiedName!~WindowTests&FullyQualifiedName!~ElementGoneTests&FullyQualifiedName!~HungAppTests&FullyQualifiedName!~ErrorAfterActingTests&FullyQualifiedName!~CursorOverlay&FullyQualifiedName!~UiaRecoveryTests&FullyQualifiedName!~ActiveModalTests&FullyQualifiedName!~ListWindowsGeometryTests"; window tests only in CI |
| T-9 | Specify several steps in one call, or decide against it | docs | docs/proposals/, docs/adr/ | T-2, T-8 | AC-22 | Independent review of the documents; owner decides |

## Import

From the main checkout, with the owner's approval of the import, and with an agent-flow build that keeps snapshot rows the database has not imported:

```bash
agent-flow import-tasks docs/proposals/adoption-next-2026-12-26.tasks.md --spec docs/proposals/adoption-next-2026-12-26.md --backlog --dry-run
```

Then again without `--dry-run`. `--backlog` keeps the tickets out of the ready queue until the owner picks one.
