# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

TMS is a translation management system: an ASP.NET Core 8 API on MySQL that stores UI strings per project, key and language, fills missing languages with Gemini, and serves them to client apps. A React admin SPA manages it.

## Commands

Run from the repo root unless noted.

```powershell
dotnet build Tms.sln
dotnet run --project backend/Tms.Api --launch-profile https   # https://localhost:7055, Swagger at /swagger
dotnet test backend/Tms.Api.Tests                             # one test: add --filter "FullyQualifiedName~RetryFailed"
dotnet publish backend/Tms.Api -c Release                     # also runs npm install + build and copies dist to wwwroot

# from frontend/tms-admin
npm ci
npm run dev      # http://localhost:5173, proxies /api to https://localhost:7055
npm run build
npm run lint
```

- Use the `https` launch profile. The default `http` profile listens only on 5243, which the Vite proxy does not target.
- Backend tests use the EF in-memory provider and a test host, so they need neither MySQL nor Gemini. The in-memory provider cannot run the raw SQL in `DbSeeder`. The frontend has no tests.
- `backend/Tms.Api/Tms.Api.http` has sample requests, but its host port (7278) is stale; use 7055.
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
4. Repeated sentences reuse an existing translation; single words never do. Each new value passes `TranslationSanity` (placeholders, source echo, script) before it is saved. Progress is saved after every chunk, and the UI polls the job.

Rules the pipeline depends on:

- **`TranslationState.NeedsTranslation` decides what gets translated.** A cell qualifies when it is blank, or outdated and written by a machine. Nothing else revisits a non-empty cell, so source text written into a target language stays wrong. Provider failures must throw or be recorded in `FailedChunksJson`, never fall back to the source text.
- **Exception types choose the recovery.** `GeminiTruncatedResponseException` and `GeminiContentBlockedException` make the worker split the chunk. HTTP 401, 402 and 403 fail the whole job at once with the reason, because every chunk would fail the same way. Timeouts, other HTTP errors and JSON errors retry the same chunk. Keep the Gemini exceptions unrelated to `JsonException`, or they get retried unchanged.
- **Only one process may run the workers.** Jobs have no claim or lease, and at startup the worker re-queues everything left in `Processing`. A second instance on the same database, including a local run against a shared one, processes jobs twice.
- **An active job blocks its project's scheduled runs.** The scheduler therefore fails jobs that have been `Queued` or `Processing` too long (`Automation:Stuck*Minutes`). Queued age counts from `CreatedAtUtc`, so jobs waiting behind a long one can also be failed.
- `POST /api/translations/auto-translate` is a separate synchronous path that bypasses the queue, reuse, glossary and usage tracking.

### Writing translations

- **Change translations only through `TranslationWriter`.** It keeps the value, `Origin`, `SourceHash`, `TranslationHistory` and the client cache consistent.
- `SourceHash` is the hash of the default-language text a value was made from; a different current hash means outdated. Null means unknown. An empty string means a new translation was requested while the old one stays live.
- Text from a person, an import or an `Unknown` author is flagged when outdated, never replaced automatically. Rows from before origins existed are `Unknown`.
- The worker's writes are re-checked against the live row, so an edit made during a provider call wins.
- Undo works per `BatchId` (one edit, import, delete or job). Undoing machine text makes the restored text `Human`, or the next run would replace it.
- A changed value or changed source text clears the check result (`IssueCode`, `Suggestion`, `CheckedAtUtc`).

### Claude translation and review

The server never calls Claude: a personal Claude plan may not be used by an app. A person exports a file, runs a skill in Claude Code, and imports the result, which is untrusted input.

**Translate** (`ClaudeTranslate`, skill `translate-missing`) is the way to translate without Gemini. The export first fills repeated sentences itself, then lists each text once for all languages. The skill keeps token use low, so preserve these when changing it: `translate.mjs` holds the ids, JSON and checks, and Claude sees only `number|text`; the `tms-translator` agent has two tools, because a general agent loads about 40,000 tokens per step. The answer `=` keeps the source text. Placeholder rules exist in both `translate.mjs` and `TranslationSanity`. Test the script with `node --test .claude/skills/translate-missing/translate.test.mjs`.

**Review:** `ClaudeReview` exports files, a person checks them with the `review-translations` skill or claude.ai, and the answers are imported. Each item id is a hash of the key and both texts, so an answer about a changed text matches nothing and is skipped. The answer format is defined in three places that must agree: `ClaudeReview.Instructions`, `ReviewResults` and the skill.

### Languages and caching

- A project's languages are the union of `ProjectLanguages` rows and the distinct language codes in `Translations`. The global `Languages` table does not define them. Language codes are stored trimmed and lowercase. `ProjectLanguageSync` copies the list to other projects or a new one; it only adds.
- `GET /api/translations` caches for 10 minutes. All languages of a project share one `TranslationCache` entry, because each contains default-language fallbacks.
- That endpoint and the `complete` export fall back to the default language when a cell is absent or blank.

### Schema changes

There are no EF migrations. `EnsureCreatedAsync` builds the schema only in a database with no tables, so an existing database needs more:

- New table: add it to `TmsDbContext` and add a matching `CREATE TABLE IF NOT EXISTS` to `DbSeeder`, which runs on every startup.
- New column: add it to `TmsDbContext` and add an `EnsureColumnAsync` call to `DbSeeder`. It must be nullable or have a default, so the previous release still runs. Changing an existing column needs a manual `ALTER TABLE`.

`database/mysql-tms-schema.sql` is maintained by hand and lacks the usage and heartbeat tables.

### Hosting

Production is IIS in-process, so the background workers live and die with the app pool. The app pool settings that keep them alive are applied per server by `backend/Tms.Api/scripts/configure-iis.ps1`; `web.config` cannot carry them. To diagnose translations that stopped overnight, check the heartbeat gaps in `GET /api/automation/status`. The heartbeats are stored in the database because in-memory scheduler state resets on every recycle.

Releases are built by GitHub Actions. `release.yml` makes the package for an existing server, without `appsettings.json` and `web.config` so the server keeps its own. `release-new-server.yml` calls it with `new_server: true` to include both, with the secrets left blank because releases are public. Both packages of a version go into one release.

### Frontend

`src/pages/TranslationsPage.jsx` holds nearly all state and API calls; the components are mostly modals that receive callbacks. HTTP goes through `src/api/client.js`, which attaches the JWT. Effects call the page's loader functions through `useEffectEvent`, because the loaders are recreated on every render. ASP.NET serves `index.html` for client-side routes (`Hosting/AdminSpaExtensions.cs`); unknown `/api` paths still return 404. Styling is plain CSS in `src/index.css`; Tailwind is installed but not configured.
