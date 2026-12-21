# SmartPlaylist End-to-End Test Suite

This directory contains the end-to-end (E2E) test suite for `Emby.SmartPlaylist.Plugin`: [test_smartplaylist_e2e.py](test_smartplaylist_e2e.py).
The script uses only the Python 3 standard library.
You can run the suite against one or more Emby Server instances (4.8, 4.9, and 4.10) in parallel.

## Test Coverage

The suite runs 19 test cases on each target server:

1. Check plugin load state and embedded JS/HTML configuration resources.
2. Check the `explain_rules` API endpoint and all 4 Emby 4.8/4.9/4.10 stream/codec `Getter` methods.
3. Check `CollectionMode=Series` roll-up, direct member count in the info API, and repeat-run idempotency.
4. Check `CollectionMode=Season` roll-up and child item type.
5. Check `CollectionMode=Item` episode selection and repeat-run idempotency.
6. Check collection mode switches (`Item -> Season -> Series -> Item`) and stale member removal.
7. Check a playlist with stale `CollectionMode=Series` across three runs (zero duplicates) and rule updates (clean removal).
8. Check movie `Year` exact match (`is`) and range (`is in the range`) rules.
9. Check `Movie Name` exact match and `Name` regular expression match rules.
10. Check `Genre` on movies and `Genre (Tree Crawl)` on TV episodes rolled up to series.
11. Check nested rule groups (`All` outer group with an `Any` inner group).
12. Check collection cleanup when an updated rule matches zero items.
13. Check item limits (`Limit.MaxItems`) and ordering (`OrderBy`) on collections and playlists.
14. Check the scheduled `Sort all Smart Playlists` task (`SortJob`).
15. Check chained execution (`SourceType=Smart Playlist (Execute)`).
16. Check user-state filtering (`Favorite` toggle on and off).
17. Check `Date Added` calendar-date range and `is in the last` period rules (`16b`).
18. Check `Live` incremental sync survival for collections and playlists, and automatic addition of a newly favorited movie.
19. Check teardown to confirm that zero temporary `__e2e_sp_` collections or playlists remain and all user states are restored.

## How to Run

### Fast Run (Skip Live Queue Wait)

Use `--skip-live` to skip test 18 (which waits about 2 minutes for the live queue):

```bash
EMBY_API_KEY="<your-api-key>" python3 tests/e2e/test_smartplaylist_e2e.py \
  --target "4.10=http://127.0.0.1:18090|4.10.3.0" \
  --skip-live
```

### Full Multi-Version Run (Include Live Sync)

Run all 19 tests across Emby 4.8, 4.9, and 4.10 in parallel:

```bash
python3 tests/e2e/test_smartplaylist_e2e.py \
  --api-key-file /path/to/config.yaml \
  --ssh-host user@nas-host \
  --target "4.8=http://nas-host:17090|4.8.11.0|/path/to/run_4811/data/smartplaylists" \
  --target "4.9=http://nas-host:19090|4.9.5.0|/path/to/run_4950/data/smartplaylists" \
  --target "4.10=http://nas-host:18090|4.10.3.0|/path/to/run_41030/data/smartplaylists" \
  --verify-existing-boxset "All TV"
```

## Command-Line Options

- `--target`: Target definition in the format `label=url[|expected_version][|smartplaylists_dir]`. Repeat this flag to test multiple servers in parallel.
- `--api-key`, `--api-key-file`, or `EMBY_API_KEY`: Provide the Emby API key. Do not commit keys to source control.
- `--user-token`: Optional Emby user session token. When set, the script uses the plugin `DELETE` API to remove temporary rule files without SSH.
- `--user-id`: Optional Emby user ID. Defaults to the first administrator account.
- `--ssh-host`: Optional SSH host used to remove temporary `.json`, `.log`, and `.failed` files during headless API-key runs.
- `--skip-live`: Skip test 18 (`Live` incremental sync).
- `--verify-existing-boxset`: Name of an existing collection that must keep its item count after `Live` sync. Repeat as needed.
- `--json-out`: Optional file path to save the full JSON test report.
