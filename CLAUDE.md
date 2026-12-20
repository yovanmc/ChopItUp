# Chop It Up agent contract

Lessons: `docs/LESSONS.md`. Exploring code: `docs/MAP.md` says where each part lives. Working files go in `.scratch/`. `docs/` holds only maintained docs.

## What this is
Single-user local hub: shared chat rooms where Yovan, Claude (Claude Desktop) and GPT (Codex UI in the ChatGPT desktop app) talk in one thread. Every model joins through **MCP on its own subscription**. One long-running .NET process owns SQLite, the MCP Streamable HTTP endpoint and the web UI. Hosts reach it over loopback (Claude Desktop via `mcp-remote`, Codex UI by URL).

## Safety invariants (override workflow rules on conflict)
- **No API keys, ever.** The app holds no Anthropic or OpenAI credential and makes no model calls itself. A plan that adds one is wrong.
- **No automation of claude.ai / chatgpt.com** (browser driving, session cookies, reverse-engineered endpoints): banned by both consumer ToS.
- **Loopback only.** The hub binds `127.0.0.1`. A tunnel or LAN bind needs a board row that says why.
- **Never commit** `*.db*`, generated host tokens, `data/`, `.scratch/`, `.claude/`. Room content is private even though the repo is public.
- **No agent writes the deployed hub's data directory**, including through `--import-skill` in any argument form (omitting `--data` defaults there). Its `tokens.json` is never read for a credential. Skills reach a deployed hub only through propose-and-approve.

## Git
Never push to `main`. PRs land after `gh pr checks <PR#> --watch` passes, with `gh pr merge --squash --delete-branch`. Commits with substantive Codex-generated changes append `Co-authored-by: Codex <noreply@openai.com>` (the shared agent rules).

## Commands
macOS on Apple silicon. .NET 10 SDK at `~/.dotnet`, pwsh at `~/.dotnet/tools/pwsh`.
```bash
pwsh -File tools/Invoke-AffectedTests.ps1  # local affected gate; -PlanOnly / -Full
dotnet run --project src/ChopItUp.Hub -- --data .data --print-config      # host configs into .data/host-configs/
dotnet run --project src/ChopItUp.Hub -- --data .data --rotate-token claude
swift test --package-path src/ChopItUp.Mac                                 # Mac shell tests
swift run --package-path src/ChopItUp.Mac ChopItUp --data .data --hub src/ChopItUp.Hub/bin/Debug/net10.0/ChopItUp.Hub  # shell, dev
```
`tools/*` is dev only, never referenced by `src/`.

Affected checks are the default. Full fallback and reuse: `docs/affected-tests.md`.

Test gate: `.github/workflows/ci.yml` · selector · ci (macos-latest)

## Deploy
Release = `ChopItUp.app` (Swift shell, with the `osx-arm64` hub and `wwwroot/` inside it), ad-hoc signed, in `~/Agent Projects/ChopItUp/` with `data/` beside it. Deploy with `tools/deploy-mac.sh`, never by hand. It builds, signs, self-checks the staged hub, backs up the old app and never touches `data/`. Agents cannot reach `~/Agent Projects`. They commit, then run `agent-deploy` in this folder (`--check` builds and installs nothing, `--restart` quits an open app first, so ask the owner before it). The owner's deploy helper builds that commit with `deploy/build.sh` in a sandbox and installs it. Dev runs from the repo with data under a gitignored `.data/`. A change is done once deployed, not when merged.
Live checks (real CLIs and models, scratch hub, real spend): `docs/verification.md`. Most were written on Windows and are not yet ported.

## Agent skills
### Issue tracker
GitHub Issues on `yovanmc/ChopItUp` via `gh`. See `docs/agents/issue-tracker.md`.
### Domain docs
Single-context: `CONTEXT.md` + `docs/adr/` at the root, created lazily by `domain-modeling`.
