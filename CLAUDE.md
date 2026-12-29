# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

TMS is a translation management system: an ASP.NET Core 8 API on MySQL that stores UI strings per project, key and language, fills missing languages with Gemini, and serves them to client apps. A React admin SPA manages it.

## Commands

Run from the repo root unless noted.

```powershell
dotnet build Tms.sln
dotnet run --project backend/Tms.Api --launch-profile https   # https://localhost:7055, Swagger at /swagger
dotnet publish backend/Tms.Api -c Release                     # also runs npm install + build and copies dist to wwwroot

# from frontend/tms-admin
npm ci
npm run dev      # http://localhost:5173, proxies /api to https://localhost:7055
npm run build
npm run lint     # has existing errors; compare against the baseline
```

- Use the `https` launch profile. The default `http` profile listens only on 5243, which the Vite proxy does not target.
- There are no automated tests in either project. `backend/Tms.Api/Tms.Api.http` has sample requests, but its host port (7278) is stale; use 7055.
- MySQL must be reachable at startup (`ServerVersion.AutoDetect`, then schema creation). `Development` uses `DefaultConnection`. Any other environment uses `ProductionConnection` and throws unless the `DB_PASSWORD` environment variable is set.
- The folder is both a git repo (GitHub, `main`) and a Subversion working copy. Subversion tracks build output (`bin`, `obj`, `publish`, `dist`, `node_modules`); git ignores it. Pass `--artifacts-path <temp dir>` to `dotnet build` for a check that leaves the Subversion tree clean.
- `backend/Tms.Api/appsettings.json` holds a real Gemini key locally and a placeholder in git, hidden with `git update-index --skip-worktree`. The GitHub repo is public: keep the placeholder when committing changes to that file.

## Architecture

Dependencies run Api → Infrastructure → Application → Domain, but Application is an empty placeholder. Business logic lives in `Tms.Api`: controllers query `TmsDbContext` directly, and the translation pipeline is in `Tms.Api/Services`.

### Auth

- Admin endpoints use a JWT with `AdminPolicy`. There is a single admin user, configured under `AdminAuth`.
- Client apps call `GET /api/translations` with a per-project `x-api-key`, stored as a BCrypt hash. `export-flat-json` accepts either form.

### Translation pipeline

1. A `TranslationJob` row is queued by `POST /api/translations/auto-translate/batch` (admin UI), by `retry-failed`, or by `ProjectAutoTranslateScheduler` for projects that are due.
2. `TranslationJobWorker` processes jobs one at a time, oldest first. It recomputes which cells are missing, chunks them per language, and calls Gemini.
3. `GoogleTranslateService` is the Gemini client, despite its name.
4. Each value passes `TranslationSanity` before it is saved. Progress is saved after every chunk, and the UI polls the job.

Rules the pipeline depends on:

- **An empty value means "missing".** Nothing revisits a non-empty cell, so source text written into a target language stays wrong permanently. Provider failures must throw or be recorded in `FailedChunksJson`, never fall back to the source text.
- **Exception types choose the recovery.** `GeminiTruncatedResponseException` and `GeminiContentBlockedException` make the worker split the chunk. Timeouts, HTTP and JSON errors retry the same chunk. Keep the Gemini exceptions unrelated to `JsonException`, or they get retried unchanged.
- **Only one process may run the workers.** Jobs have no claim or lease, and at startup the worker re-queues everything left in `Processing`. A second instance on the same database, including a local run against a shared one, processes jobs twice.
- **An active job blocks its project's scheduled runs.** The scheduler therefore fails jobs that have been `Queued` or `Processing` too long (`Automation:Stuck*Minutes`). Queued age counts from `CreatedAtUtc`, so jobs waiting behind a long one can also be failed.
- `POST /api/translations/auto-translate` is a separate synchronous path that bypasses the queue, `TranslationSanity` and usage tracking.

### Languages and caching

- A project's languages are the union of `ProjectLanguages` rows and the distinct language codes in `Translations`. The global `Languages` table does not define them. Language codes are stored trimmed and lowercase.
- `GET /api/translations` caches each project and language in `IMemoryCache` for 10 minutes. Every write path must remove `translations:{projectId}:{language}`. Other languages merge in default-language values, so they stay stale after a default-language edit until the cache expires.
- That endpoint falls back to the default language only when the row is absent. A row with an empty value is returned empty.

### Schema changes

There are no EF migrations. `EnsureCreatedAsync` builds the schema only in a database with no tables, so an existing database needs more:

- New table: add it to `TmsDbContext` and add a matching `CREATE TABLE IF NOT EXISTS` to `DbSeeder`, which runs on every startup.
- New or changed column: nothing applies it automatically. It needs an explicit `ALTER TABLE`.

`database/mysql-tms-schema.sql` is maintained by hand and lacks the usage and heartbeat tables.

### Hosting

Production is IIS in-process, so the background workers live and die with the app pool. The app pool settings that keep them alive are applied per server by `backend/Tms.Api/scripts/configure-iis.ps1`; `web.config` cannot carry them. To diagnose translations that stopped overnight, check the heartbeat gaps in `GET /api/automation/status`. The heartbeats are stored in the database because in-memory scheduler state resets on every recycle.

### Frontend

`src/pages/TranslationsPage.jsx` holds nearly all state and API calls; the components are mostly modals that receive callbacks. HTTP goes through `src/api/client.js`, which attaches the JWT. Styling is plain CSS in `src/index.css`; Tailwind is installed but not configured.
