# Emby.SmartPlaylist.Plugin Development Guide

## Build & Frontend Environment
- Backend: C# Emby Server plugin targeting Emby 4.8 through 4.11 (`MediaBrowser.Server.Core`), with xUnit unit tests (233+ tests) and multi-version Docker E2E tests.
- Frontend: TypeScript / React config UI — pin TS4-compatible `@types` packages so CI builds cleanly without TS5 type mismatches.
- GitHub Actions: Keep workflows on Node 24-compatible action versions to avoid Node 20 deprecation warnings, and declare `permissions: { contents: write }` on release workflows.

## Emby 4.8–4.11 Compatibility Gotchas
- **Emby 4.9–4.11 Config Page Crash**: Avoid legacy prototype assumptions (`Cannot read properties of undefined (reading 'prototype')`) when loading/initializing the plugin configuration view across Emby 4.9, 4.10, and 4.11 beta.
- **Collection / Playlist ABI Differences**: Emby 4.8 vs 4.9–4.10 differ in Collection/Playlist APIs and `RollUpTo` handling; guard reflection/API paths and test against all target server major versions.
- **Rule Engine Correctness**:
  - `IsNotStringOperator` must perform proper array negation (do not match if *any* element matches the negated value).
  - Calendar-date rules must align strictly on calendar boundaries without timezone/off-by-one drift.
  - Guard Live playlist refresh, SQLite access, and cache invalidation against concurrent mutations and lock contention.
- **API Auth & Multi-User Security**: Enforce per-user ownership and authorization checks on all playlist CRUD/refresh endpoints so users cannot read, modify, or delete another user's smart playlists.

## Testing & Community Release Conventions
- **Unit Tests First**: Codify every rule operator, date boundary, negation edge case, and security check as fast C# unit tests first.
- **Multi-Version E2E Oracles**: Validate real server behavior against Emby 4.8, 4.9, 4.10, and beta containers using independent expected-result oracles (never circular self-assertions), isolate per-run playlist names, and handle Emby 4.8 API-key deletion quirks.
- **Emby Official Forum Notes**: The Emby community forum does not render raw Markdown or plain `@username` mentions; format release replies in rich text / native forum mentions when posting updates.
