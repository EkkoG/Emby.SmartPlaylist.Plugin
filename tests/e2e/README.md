# SmartPlaylist End-to-End Test Suite

This directory contains the end-to-end (E2E) test suite for `Emby.SmartPlaylist.Plugin`: [test_smartplaylist_e2e.py](test_smartplaylist_e2e.py).
The script uses only the Python 3 standard library.
You can run the suite against one or more live Emby Server instances (`4.8`, `4.9`, `4.10`, and `4.11` beta).

## Full-Library Exact-Set Oracles

At startup, the suite scans every non-virtual movie, series, and episode from the target Emby Server via the native Emby REST API.
For every filter test, the script computes the exact ground-truth item ID set independently and checks `actual_ids == expected_ids` (100% precision and 100% recall).

## Test Coverage

The suite runs 35 test cases on each target server:

1. Check plugin load state, AMD module export (`define(...)`, `viewshow`, `viewhide`, `viewdestroy`, `destroy`, no `prototype.onResume`/`onPause`), and embedded HTML markup.
1b. Check unauthenticated HTTP security guard (`POST /smartplaylist/info/not-a-guid`, `GET /smartplaylist/info/...`, `POST /smartplaylist/sort`, `GET /smartplaylist/export/...`, `GET /smartplaylist/log/...` all return HTTP 401 and keep Emby healthy).
2. Check the `explain_rules` API endpoint and all 4 stream/codec `Getter` ABI methods.
3. Check `CollectionMode=Series` roll-up, info API member count, and repeat-run idempotency.
4. Check `CollectionMode=Season` roll-up with exact season IDs.
5. Check `CollectionMode=Item` episode selection with exact episode IDs.
6. Check in-place collection mode switches (`Item -> Season -> Series -> Item`) and stale member removal.
7. Check a playlist with stale `CollectionMode=Series` across three runs (zero duplicates) and rule switches.
8. Check movie `Year` rules (`is`, `is in the range`, `is greater than`, `is less than`) with exact-set oracles.
9. Check string and regex rules (`Movie Name is`, `Name starts with`, `ends with`, `contains`, `does not contain`, `regular expression (match)`, `regular expression (no match)`) with exact-set oracles.
10. Check `Genre` (`is`, `is not`) on movies and `Genre (Tree Crawl)` on TV episodes rolled up to series.
11. Check `Tag` on movies and `Tag (Tree Crawl)` on TV series and episodes (using a temporary tag removed in `finally`).
12. Check `Studio` on movies and `Studio (Tree Crawl)` on TV episodes rolled up to series.
13. Check nested rule groups (`All` with inner `Any`, and `Any` with inner `All`).
14. Check collection (`1 -> 0`) and playlist (`N -> 0`) cleanup when a rule matches zero items.
15. Check item limits (`Limit.MaxItems` with `Added date desc` top-N cutoff) and playlist ordering (`Runtime asc` and `Runtime desc`).
16. Check the scheduled `Sort all Smart Playlists` task (`SortJob`).
17. Check `SourceType=Smart Playlist (Execute)` chaining (plus `SourceType=Collection` and `SourceType=Playlist` when `--user-token` is set).
18. Check mixed media types (`Movie` + `Episode`) in one playlist and repeat-run idempotency.
19. Check user-state `Favorite` on movies and `Favorite (Tree Crawl)` on TV series.
20. Check user-state `Played` (`is true`, `is false`) and `Play Count` (`is greater than 0`).
21. Check `Date Added` (`is`, reversed same-day `is in the range`, and complementary `is in the last` / `is not in the last` partition).
22. Check `Rating (Community)`, `Runtime(minutes)`, `Season` + `Episode`, `Path/Filename`, and `Resolution Height` with exact-set oracles.
23. Check `Director` and `Metadata: Tmdb Id` with exact-set oracles.
24. Check `Stream: Video Codec`, `Stream: Audio Codec`, `Stream: Audio Language`, and `Stream: Subtitle Language` with exact-set oracles.
25. Check the scheduled `Refresh all Smart Playlists and Collections` task with `UpdateType=Daily`.
26. Check editing a rule on an active `Live` playlist without turning `Live` off.
26b. Check `v2.7.0.0` media and audit criteria (`Has Subtitles`, `Has Primary Image`, `Stream: Audio Channels`, `Stream: Video Range` HDR/SDR oracle, and `Library`) with exact-set oracles.
26c. Check `Current Date` with `is in annual period` and `is not in annual period` (in-season, off-season, and negated checks).
26d. Check `NextUpPerSeries` (with `SkipSpecialsInNextUp`) and `Per-Group Cap` (`GroupBy=Series`, `MaxItemsPerGroup=1`) exact oracles.
26e. Check `POST /smartplaylist/preview` dry-run counts, rule breakdown, sample items, and zero Emby writes.
26f. Check `POST /smartplaylist/distribute` admin multi-user creation, idempotent re-sync update, owner skip, and collection rejection.
26g. Check manual `Execute` on an active `Live` playlist advancing `SyncCount` with exact items.
27. Check `Live` incremental sync survival, dynamic addition of a newly favorited movie, and `SourceType` scope isolation.
28. Check teardown across all touched users to confirm that zero temporary `__e2e_sp_` collections or playlists remain and all `Favorite`, `Played`, and `Tag` states are restored.

## How to Run

### Fast Run (Skip Live Queue Wait)

Use `--skip-live` to skip test 27 (which waits for the Live queue):

```bash
EMBY_API_KEY="<your-api-key>" python3 tests/e2e/test_smartplaylist_e2e.py \
  --target "4.11-beta=http://127.0.0.1:20090|4.11.0.27" \
  --skip-live
```

### Full Run (Include Live Sync)

Run all 28 tests against a target server:

```bash
python3 tests/e2e/test_smartplaylist_e2e.py \
  --api-key-file /path/to/config.yaml \
  --ssh-host user@nas-host \
  --target "4.10=http://nas-host:18090|4.10.3.0|/path/to/run_41030/data/smartplaylists" \
  --verify-existing-boxset "All TV"
```

## Command-Line Options

- `--target`: Target definition in the format `label=url[|expected_version][|smartplaylists_dir]`. Repeat this flag to test multiple servers.
- `--api-key`, `--api-key-file`, or `EMBY_API_KEY`: Provide the Emby API key. Do not commit keys to source control.
- `--user-token`: Optional Emby user session token. Enables the plugin `DELETE` API and `SourceType=Collection`/`Playlist` checks.
- `--user-id`: Optional Emby user ID. Defaults to the first administrator account.
- `--ssh-host`: Optional SSH host used to remove temporary `.json`, `.log`, and `.failed` files during headless API-key runs.
- `--skip-live`: Skip test 27 (`Live` incremental sync).
- `--verify-existing-boxset`: Name of an existing collection that must keep its item count after `Live` sync. Repeat as needed.
- `--json-out`: Optional file path to save the full JSON test report.
