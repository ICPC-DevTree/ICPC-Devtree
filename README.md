# ICPC-DevTree

A web platform that helps BATU ICPC students train with a clear plan, and helps coaches run the team and see who is weak in which topic.

Team dev.tree · Judge Hackathon 2026.

## What it does

| Tier | Feature | Where |
| --- | --- | --- |
| Must | Accounts with Student / Coach / Admin roles, email confirmation, lockout | `AuthSetup.cs`, `AuthController.cs` |
| Must | Problem library by topic and difficulty, with editorials | `web/src/pages/Problems.tsx`, `ProblemDetail.tsx` |
| Must | Personal progress: solved problems (imported from Codeforces **or marked by hand**), weak topics, streaks | `Progress.cs`, `ProgressController.cs` |
| Must | Coach dashboard: who solved what, who needs follow-up. **A coach sees only their own students** | `Coach.cs`, `EfCoachStore.cs` |
| Wow | Graph roadmap: next topic and problems from the prerequisites between topics (Memgraph, with an in-memory fallback) | `Roadmap.cs`, `MemgraphTopicGraph.cs` |
| Wow | "Understand this problem" assistant (Abliterator), staged hints, no code, daily limit per user | `Understanding.cs`, `UnderstandingService.cs` |
| Stretch | ICPC-style contests judged in a Judge0 sandbox, live scoreboard | `deploy/docker-compose.judge0.yml` |
| Stretch | Error archive (WA / TLE / RTE / MLE / CE), daily Telegram bot, learning-resources button (SerpApi) | `web/src/errorArchive.ts`, `Telegram.cs`, `SerpApiResources.cs` |

Also in the code but **not** in the master plan: Teams, the algorithm Visualizer and optional MojoAuth sign-in. See "Out of plan" below.

## Architecture

```mermaid
flowchart LR
  U[Browser: React SPA] -->|HTTPS| C[Caddy]
  C --> W[web: nginx static]
  C -->|/api| A[ASP.NET Core API]
  subgraph internal Docker network
    A --> D[(SQL Server)]
    A -->|Bolt| M[(Memgraph)]
    B[nightly backup] --> D
  end
  A -->|server side only| L[Abliterator LLM]
  A -->|server side only| S[SerpApi]
  A -->|sandbox| J[Judge0]
```

Layers: `Api -> Application -> Domain`, with `Infrastructure` implementing the interfaces. No business logic in controllers. Memgraph is isolated behind one class (`MemgraphTopicGraph`).

```
api/src/DevTree.Domain          entities
api/src/DevTree.Application     rules, interfaces (progress, coach, roadmap, prompts)
api/src/DevTree.Infrastructure  EF Core, Memgraph, LLM and SerpApi clients, seed data
api/src/DevTree.Api             controllers, auth, rate limiting, security headers
api/tests/DevTree.Tests         xUnit tests
web/                            React + TypeScript + Vite + Tailwind (Vitest, ESLint)
deploy/                         docker-compose, Caddyfile, SQL init, backups, Memgraph notes
scripts/                        add-migration.sh, restore-test.sh
```

## Run it

Requirements: Linux, macOS or WSL (Windows). The installer installs Docker for you on Ubuntu/Debian.

```bash
bash install.sh          # on a server with a domain: sudo bash install.sh
```

The installer asks a few questions (local or server, admin email, optional API keys), writes `deploy/.env` with random passwords, builds the images, runs the database migration and starts the site.

Open http://localhost:8080 (local mode) or your domain (server mode). Health at `/health/ready`.
Every sponsor service is optional: with no key set, the app starts and the core features work.

## Test it

```bash
dotnet test api/DevTree.sln          # xUnit: logic, parser, roadmap, and the EF stores on the in-memory provider
cd web && npm ci && npm run lint && npm test && npm run build
```

## Sponsor tools

| Tool | Use |
| --- | --- |
| Memgraph Enterprise | Topic graph behind the roadmap |
| Abliterator | The understand-this-problem assistant (backend only, guardrails in our code) |
| SerpApi | Learning-resources button, cached for a week |
| Judge0 | Contest judging sandbox (needs a suitable server) |
| VPS, Gen.xyz, ClouDNS | Hosting, domain, DNS |
| Miro | User flows, data model, wireframes, task board |
| Browserless | E2E tests and PDF reports (planned) |

## Security

Secrets live in `deploy/.env` on the server only. It is git-ignored: never commit it.

## Out of plan

Teams, Visualizer and MojoAuth were built before the master plan was fixed. They do not appear in the plan's scope, so decide with the team whether to keep them in the demo. MojoAuth is off by default.

## Team

Mohamed Reda (tech lead, backend, security) · Ahmed Hossam (DevOps, data, AI integration) · Mohamed Islam (frontend) · Osama Sami (UI/UX, product, QA).
