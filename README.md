# Emby.SmartPlaylist.Plugin

[English](README.md) | [简体中文](README.zh-CN.md)

[![Build](https://github.com/EkkoG/Emby.SmartPlaylist.Plugin/actions/workflows/build.yml/badge.svg)](https://github.com/EkkoG/Emby.SmartPlaylist.Plugin/actions/workflows/build.yml)
[![Release](https://img.shields.io/github/v/release/EkkoG/Emby.SmartPlaylist.Plugin?color=52b54b)](https://github.com/EkkoG/Emby.SmartPlaylist.Plugin/releases)
[![Emby](https://img.shields.io/badge/Emby%20Server-4.8%20--%204.11-52b54b)](https://emby.media/)
[![Target](https://img.shields.io/badge/.NET-netstandard2.0-512bd4)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/github/license/EkkoG/Emby.SmartPlaylist.Plugin)](LICENSE)

Rule-based **Smart Playlists** and **Smart Collections** plugin for **Emby Server 4.8, 4.9, 4.10, and 4.11 beta**.

Define nested filter rules over media metadata, user watch history, and stream/codec properties, and let Emby keep your playlists and collections updated automatically—either in real time (`Live`), on a schedule (`Daily` / `Weekly` / `Monthly`), or as shuffled rotations.

> Maintained fork of the original SmartPlaylist plugin (originally created by `ppankiewicz` and `shane pennicott`), updated for modern Emby 4.8–4.11 server/web compatibility, multi-user security hardening, concurrency safety, and automated CI/E2E verification. See [CHANGELOG.md](CHANGELOG.md) for the full release history.

---

## Features

- **Smart Playlists & Smart Collections**: Generate standard Emby playlists (`Playlist`) or collections (`Collection`) for Movies, Episodes, Audio, Music Videos, and Home Videos.
- **TV Roll-Up Modes (`CollectionMode`)**: For Collections matching episodes, roll results up to `Item` (individual episodes), `Season`, or `Series` cleanly without duplicates.
- **Nested Rule Builder (`All` / `Any`) & Starter Templates**: Combine unlimited nested rule groups with 60+ criteria across metadata, library membership, annual calendar windows (`Current Date`), user watch state, parent-inherited **Tree Crawl** fields, stream/HDR/spatial-audio properties, and audit checks—or start quickly from 7 built-in Starter Templates.
- **Next Up per Series & Per-Group Cap**: Pick only the next unwatched episode per TV series (optionally skipping Season 0 specials), or cap items per `Series`, `Album`, `Artist`, `Director`, `Genre`, or `Studio` after sorting and before `Limit`.
- **Dry-Run Preview & Admin Distribution**: Preview rule matches in memory (`POST /smartplaylist/preview`) with per-rule match counts and sample items before saving, and distribute/sync independent per-user copies of a `Playlist` template (`POST /smartplaylist/distribute`) with automatic user-criteria rebinding.
- **Flexible Sources & Chaining**: Filter across all `Media Items`, narrow down an existing `Playlist` or `Collection`, or chain another rule via `Smart Playlist (Execute)` (with automatic cycle detection).
- **8 Update Modes**: `Live` (event-driven incremental sync, also manually executable), `Manual`, incremental `Daily` / `Weekly` / `Monthly`, and full-rebuild `ShuffleDaily` / `ShuffleWeekly` / `ShuffleMonthly` (with optional `MonitorMode` for live updates between shuffles).
- **Item Limits & Multi-Key Sorting**: Cap playlist size (`Limit`) by 24 sort criteria, sort newly added items, or run scheduled multi-level `Sort Jobs` (`OrderBy` + `ThenBy`) for Playlists. *(Emby Collections do not support custom item ordering.)*
- **Multi-User Isolation & Security**: Every HTTP route requires Emby authentication (`[Authenticated]`), enforces per-user playlist ownership and collection privileges, isolates user-scoped criteria and sources, sanitizes notes, and blocks Zip Slip / Zip Bomb / path traversal.
- **Management Utilities**: Export/import playlists as `.zip` archives, duplicate rules, preview human-readable rule trees (`Explain Rules`), attach notes, and download per-playlist execution logs.

---

## Compatibility

| Emby Server | Status | Notes |
|---|---|---|
| 4.8.x | Verified | 268 unit tests + 35-case full-oracle E2E suite |
| 4.9.x | Verified | AMD `BaseView`-compatible config UI + 35-case E2E suite |
| 4.10.x | Verified | 268 unit tests + 35-case full-oracle E2E suite |
| 4.11 beta | Verified | 268 unit tests + 35-case E2E suite + live browser UI QA |

---

## Installation & Upgrading

1. Download `SmartPlaylist.dll` (or `SmartPlaylist-<version>.zip`) from [GitHub Releases](https://github.com/EkkoG/Emby.SmartPlaylist.Plugin/releases).
   Optional checksum verification:
   ```bash
   sha256sum -c SHA256SUMS.txt
   ```
2. Place `SmartPlaylist.dll` into your Emby Server `plugins/` directory (for Docker deployments, usually `/config/plugins/`).
   On Linux, replace an existing `.dll` atomically instead of overwriting it in place while Emby is running:
   ```bash
   cp /tmp/SmartPlaylist.dll /path/to/emby/plugins/SmartPlaylist.dll.new
   mv -f /path/to/emby/plugins/SmartPlaylist.dll.new /path/to/emby/plugins/SmartPlaylist.dll
   ```
3. Restart Emby Server.
4. Open **Emby Dashboard -> Plugins -> SmartPlaylist** to create and manage your rules.

Rule definitions and execution logs are stored under `<emby-config>/data/smartplaylists/`.

---

## Quick Start

1. Open **SmartPlaylist** in the Emby Dashboard and click **Add** to create a new rule.
2. Choose the **Type**:
   - **Playlist**: Personal or shared ordered list; supports `Sort Jobs` and `Limit`.
   - **Collection**: Emby BoxSet; supports `CollectionMode` (`Item`, `Season`, `Series`).
3. Choose the **Source**:
   - `Media Items`: Scan the user's accessible Emby libraries.
   - `Playlist` / `Collection`: Filter items already inside a specific playlist or collection.
   - `Smart Playlist (Execute)`: Execute another smart playlist first and filter its output.
4. Choose an **Update Type** (see [Update Modes](#update-modes--scheduled-tasks)) and build your rule tree under **Rules**.
5. Save. For non-`Live` rules, click **Execute** from the playlist menu to populate immediately, or wait for the scheduled task.

### Example Rules

- **Unwatched 4K HDR Movies (Playlist, `Daily`)**:
  - Match `All`:
    - `Media Type` `is` `Movie`
    - `Played` `is false`
    - `Resolution Height` `is greater than` `2000`
    - `Stream: Video Display Title` `contains` `HDR`
- **Favorite TV Shows Collection (Collection, `CollectionMode = Series`, `Live`)**:
  - Match `All`:
    - `Media Type` `is` `Episode`
    - `Favorite (Tree Crawl)` `is true`
- **Recently Added Top-Rated Movies (Playlist, `Limit = 30` by `Added date desc`, `Daily`)**:
  - Match `All`:
    - `Media Type` `is` `Movie`
    - `Date Added` `is in the last` `30 days`
    - `Rating (Community)` `is greater than` `7.5`

---

## Supported Criteria & Operators

### Criteria Reference

| Category | Criteria |
|---|---|
| **General Metadata** | `Media Type`, `Library`, `Name`, `Movie Name`, `Overview`, `Path/Filename`, `Year`, `Release date`, `Date Added`, `Date Modified`, `Current Date`, `Runtime(minutes)`, `Country`, `Parental Rating`, `Metadata: <Provider> Id` |
| **Ratings** | `Rating (Community)`, `Rating (Critic)`, `Rating (Custom)` |
| **Taxonomy & Inheritance** | `Genre`, `Genre (Listed)`, `Genre (Tree Crawl)`, `Tag`, `Tag (Tree Crawl)`, `Studio`, `Studio (Tree Crawl)` |
| **People** | `Actor\GuestStar`, `Director`, `People` |
| **TV Shows** | `Series`, `Season`, `Episode`, `Episode Name` |
| **Music** | `Album`, `Artist`, `Album Artist`, `Album Favorite`, `Track Number`, `Disk Number` |
| **User State (Per-User)** | `Played`, `Play Count`, `Last Played`, `Favorite`, `Favorite (Tree Crawl)` |
| **Media Streams & Audit** | `Resolution Height`, `Resolution Width`, `Bitrate (kbps)`, `Stream: Video Codec`, `Stream: Video Range`, `Stream: Video Display Title`, `Stream: Audio Codec`, `Stream: Audio Channels`, `Stream: Spatial Audio`, `Stream: Audio Language`, `Stream: Audio Display Title`, `Stream: Subtitle Language`, `Has Subtitles`, `Has Primary Image`, `Has Intro Marker` |

> **Tree Crawl** criteria (`Genre (Tree Crawl)`, `Tag (Tree Crawl)`, `Studio (Tree Crawl)`, `Favorite (Tree Crawl)`) walk upward from an item (such as an Episode) to its parent Season and Series, making it easy to filter episodes by series-level metadata or favorites.

### Operators

| Field Type | Operators |
|---|---|
| **String** | `is`, `is not`, `contains`, `does not contain`, `starts with`, `ends with`, `regular expression (match)`, `regular expression (no match)`, `is empty` |
| **Number** | `is`, `is not`, `is greater than`, `is less than`, `is in the range`, `is empty` |
| **Date** | `is`, `is not`, `is after`, `is before`, `is in the range`, `is in the last`, `is not in the last`, `is in annual period`, `is not in annual period`, `is empty` *(calendar-day boundaries; annual periods support year-wrapping and leap days)* |
| **Boolean** | `is true`, `is false`, `is empty` |
| **List / Rating** | `is`, `is not`, `is greater than`, `is less than`, `is in the range`, `is empty` |

### Sort Orders (`Limit`, `NewItemOrder`, `SortJob`)

`Random`, `Name`, `SortName asc`, `SortName desc`, `Added date desc`, `Added date asc`, `Release date desc`, `Release date asc`, `Community rating desc`, `Community rating asc`, `Parental rating desc`, `Parental rating asc`, `Runtime desc`, `Runtime asc`, `Most played`, `Least played`, `Played date desc`, `Played date asc`, `Most favorite`, `Less favorite`, `Episode`, `Album`, `Artist`, `Album artist`.

---

## Update Modes & Scheduled Tasks

### Update Modes

| Mode | Behavior |
|---|---|
| `Live` | Watches Emby library and user-data changes in real time (batched via an auto-dequeue queue) and incrementally adds/removes items. |
| `Manual` | Updates only when triggered manually via **Execute**. |
| `Daily` / `Weekly` / `Monthly` | Incrementally adds newly matching items and removes items that no longer match when the scheduled task runs. Preserves existing order and minimizes write load. |
| `ShuffleDaily` / `ShuffleWeekly` / `ShuffleMonthly` | Clears and rebuilds the playlist/collection on schedule with a fresh shuffle. Enable **Monitor Mode** to also track live changes between scheduled shuffles. |

### Scheduled Tasks

The plugin registers two configurable tasks under **Emby Dashboard -> Scheduled Tasks -> Library** (default trigger: daily at `01:00`):

- **Refresh all Smart Playlists and Collections**: Runs all enabled scheduled (`Daily` / `Weekly` / `Monthly` / `Shuffle*`) rules that are due.
- **Sort all Smart Playlists**: Runs enabled `Sort Jobs` on playlists.

---

## HTTP API Reference

All routes are served under `/emby/...` and require Emby authentication (`[Authenticated]` via user token or admin API key). Non-admin users can only access and manage their own playlists.

| Method | Route | Description |
|---|---|---|
| `GET` | `/smartplaylist/appData` | Fetch the current user's smart playlists, criteria definitions, sort orders, sources, and user list |
| `POST` | `/smartplaylist` | Create or update a smart playlist or collection |
| `POST` | `/smartplaylist/sort` | Save `SortJob` configuration for a smart playlist |
| `DELETE` | `/smartplaylist/{Id}/{Keep}` | Delete a smart playlist (`Keep=true` retains the generated Emby playlist/collection) |
| `GET` | `/smartplaylist/info/{Id}` | Get execution stats and current member items |
| `POST` | `/smartplaylist/info/{Id}` | Queue a manual execution for a non-`Live` smart playlist |
| `POST` | `/smartplaylist/explain_rules` | Return a human-readable hierarchical explanation of a rule tree |
| `GET` | `/smartplaylist/log/{Id}` | Download the execution log for a smart playlist |
| `GET` | `/smartplaylist/export/{payload}` | Export selected smart playlists as a `.zip` archive |
| `POST` | `/smartplaylist/import` | Import smart playlists from a `.zip` archive |

---

## Building from Source & Testing

### Prerequisites

- **Node.js 22** + **Yarn** (classic v1) for the React/TypeScript frontend
- **.NET 8 SDK** (targets `netstandard2.0`) for the C# backend and xUnit tests
- **Python 3** (stdlib only) for live E2E tests

### Build Frontend & Backend

```bash
# 1. Build the embedded AMD frontend bundle
cd frontend
NODE_OPTIONS=--openssl-legacy-provider yarn install --frozen-lockfile --ignore-engines
NODE_OPTIONS=--openssl-legacy-provider yarn build
cd ..

# 2. Run C# unit tests
dotnet test backend/SmartPlaylist.Tests/SmartPlaylist.Tests.csproj --configuration Release

# 3. Publish SmartPlaylist.dll
dotnet publish backend/SmartPlaylist/SmartPlaylist.csproj --configuration Release --output dist/publish
```

The built plugin assembly is emitted to `dist/publish/SmartPlaylist.dll`.

### Multi-Version Live E2E Tests

A 29-case full-library exact-set oracle test suite is included in [tests/e2e/README.md](tests/e2e/README.md) for validating against live Emby 4.8, 4.9, 4.10, and 4.11 beta servers.

---

## Credits & License

- Original plugin authors: `ppankiewicz`, `shane pennicott`
- License: [MIT License](LICENSE)
