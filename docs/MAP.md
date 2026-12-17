# ChopItUp map

## Purpose
Where each part of ChopItUp lives, so a task opens the right files first.
Rules live in CLAUDE.md, live checks and runbooks in docs/verification.md.

## Entry points
- `ChopItUp.slnx` - solution: every project
- `src/ChopItUp.Hub/Program.cs` - hub exe: `HubOptions.Parse`, then `HostCommands.Run` or `HubHost.Build`
- `src/ChopItUp.Hub/Hosting/HubHost.cs` - composition root: loopback Kestrel, `/mcp`, SignalR `/hub/rooms`, every `Map*Api`
- `src/ChopItUp.Hub/client/src/main.tsx` - React client entry
- `src/ChopItUp.Mac/Sources/ChopItUp/main.swift` - Mac shell start: `AppDelegate` starts or attaches the hub (`HubController`), then `MainWindow`
- `tools/deploy-mac.sh` - build, sign and install `ChopItUp.app`
- `tools/Invoke-AffectedTests.ps1` - local test gate; selection in `tools/affected-tests.mjs` and `tools/affected-tests.json`
- `.github/workflows/ci.yml` - CI: affected selector plus selector tests

## Modules
- `src/ChopItUp.Core/` - domain and SQLite: `Storage/` (`ChopDb` schema and migrations, `*Store`), `Model/`, `Messaging/` (mentions), `Memory/`, `Skills/` (slash commands)
- `src/ChopItUp.Hub/` - ASP.NET Core + `ModelContextProtocol.AspNetCore` + SignalR: `Hosting/` (options, CLI commands, host configs), `Mcp/` (MCP tools), `Web/` (`*Api.cs` endpoints), `Spawning/` (spawner, exchanges, runs, prompts), `Security/` (tokens, peer check), `Memory/`, `Skills/`, `Rooms/`, `Git/`, `Realtime/`
- `src/ChopItUp.Hub/client/` - React + Vite + TS client: `src/api.ts`, `src/types.ts`, one component per file, `src/shell/` the old Windows bridge (unused by the Mac shell)
- `src/ChopItUp.Mac/` - Swift package: `ShellCore` (settings, navigation lock, owner-token script, run notices, hub files) tested in `Tests/ShellCoreTests`, and the AppKit app `ChopItUp`
- `tests/ChopItUp.Core.Tests/` - folders mirror `src/ChopItUp.Core/`; every `tests/` project is xUnit, one per src project
- `tests/ChopItUp.Hub.Tests/` - check the root first: it holds every `*ApiTests.cs`, `HubTestHost.cs` and the hosting, realtime, token and room-tool tests; subfolders mirror `src/ChopItUp.Hub/` where present; shared resources in `docs/testing/hub-test-resources.md`
- `tools/` - dev only, never referenced by `src/`: `Invoke-*Check.ps1` and `Invoke-*DryRun.ps1` checks (`Invoke-M2DryRun.ps1` is the migration dry run), `Build-RoomSkill.ps1`, `Measure-TestTimings.ps1`
- `tools/ChopItUp.Corpus/` - builds synthetic corpora for dry runs
- `tools/skills/` - room skills: `roadmap-hub/` overlay and gates, small fixture skills for checks

## Change routes
- To change spawning, exchanges or runs, start in `src/ChopItUp.Hub/Spawning/`, tests in `tests/ChopItUp.Hub.Tests/Spawning/` (prompt goldens there too)
- To change the schema, start in `src/ChopItUp.Core/Storage/ChopDb.cs`, then `tests/ChopItUp.Core.Tests/Storage/SchemaMigrationTests.cs` and `tools/Invoke-M2DryRun.ps1`
- To change a store, start in `src/ChopItUp.Core/Storage/`, tests in `tests/ChopItUp.Core.Tests/Storage/`
- To change an MCP tool, start in `src/ChopItUp.Hub/Mcp/`, then `src/ChopItUp.Core/Storage/` and `tests/ChopItUp.Hub.Tests/`
- To add or change an endpoint, start in `src/ChopItUp.Hub/Web/`, then `src/ChopItUp.Hub/client/src/types.ts` and `api.ts`, tests in `tests/ChopItUp.Hub.Tests/`
- To change a screen, start in `src/ChopItUp.Hub/client/src/`, with its `*.test.tsx` beside it when one exists
- To change CLI flags, host configs or tokens, start in `src/ChopItUp.Hub/Hosting/`, then `src/ChopItUp.Hub/Security/`
- To change memory export, import or git, start in `src/ChopItUp.Hub/Memory/`, tests in `tests/ChopItUp.Hub.Tests/Memory/`, runbook in `docs/verification.md`
- To change a skill or the room roadmap overlay, start in `src/ChopItUp.Hub/Skills/` or `tools/skills/roadmap-hub/`, tests in `tests/ChopItUp.Hub.Tests/Skills/`
- To change process confinement or the owner peer check, start in `src/ChopItUp.Hub/Spawning/SpawnJobs.cs` and `MacProcesses.cs`, then `src/ChopItUp.Hub/Security/`

## Skip
- `src/ChopItUp.Hub/wwwroot/` - built client, the Vite output
- `src/ChopItUp.Hub/client/dist/` - stray build folder, gitignored
- `node_modules/` - any depth
- `bin/` - and `obj/`, any depth
- `.data/` - dev hub data, private
- `.scratch/` - working files
- `.build/` - Swift build output
- `.claude/` - local agent files

## Docs
- `docs/MAP.md` - this file
- `docs/BUGS.md` - bug and chore queue
- `docs/LESSONS.md` - tagged gotchas
- `docs/affected-tests.md` - test selection, full fallback, reuse
- `docs/test-efficiency.md` - focused checks, timing, coverage
- `docs/verification.md` - live checks with real CLIs, runbooks
- `docs/governing-context.md` - `/objective` and `/correction` behavior
- `docs/testing/hub-test-resources.md` - Hub.Tests shared resources, parallel collections
- `docs/agents/issue-tracker.md` - where tickets live
- `docs/critique-scores.tsv` - design-review score log the hub's roadmap skill appends to
