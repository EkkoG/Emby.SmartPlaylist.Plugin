#!/usr/bin/env python3
"""End-to-end test suite for Emby.SmartPlaylist.Plugin.

Runs with the Python 3 standard library against one or more live Emby Server
instances (4.8, 4.9, and 4.10). Discovers sample items from each target server,
creates isolated temporary rules prefixed with ``__e2e_sp_``, checks filtering,
roll-up, ordering, limit, sort-job, chaining, user-state, and Live sync
behavior, and removes all temporary artifacts in ``finally``.
"""

from __future__ import annotations

import argparse
import html
import json
import os
import re
import shlex
import subprocess
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from collections import Counter
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any


PREFIX = "__e2e_sp_"
UNSAFE_JSV_CHARS = set(',{}"')


# ---------------------------------------------------------------------------
# Rule and DTO Builders (match SmartPlaylist JsonValueParsers key order)
# ---------------------------------------------------------------------------

def val_string(v: str) -> dict[str, Any]:
    return {"Kind": "string", "Value": v}


def val_number(v: int | float) -> dict[str, Any]:
    return {"Kind": "number", "Value": v}


def val_number_range(lo: int | float, hi: int | float) -> dict[str, Any]:
    return {"Kind": "numberRange", "From": lo, "To": hi}


def val_bool(v: bool) -> dict[str, Any]:
    return {"Kind": "bool", "Value": v}


def val_regex(pattern: str, case_sensitive: bool = False) -> dict[str, Any]:
    # RegexValueParser expects {caseSensitive:(.*),kind:regex,value:(.*)}
    return {"CaseSensitive": case_sensitive, "Kind": "regex", "Value": pattern}


def val_list_map(value: str, mapped: str | None = None) -> dict[str, Any]:
    # ListMapValueParser expects {map:(.*),value:(.*),kind:listMapValue}
    return {"Map": mapped if mapped is not None else value, "Value": value, "Kind": "listMapValue"}


def val_date_range(from_iso: str, to_iso: str) -> dict[str, Any]:
    # DateRangeValueParser expects {kind:dateRange,from:(.*),to:(.*)}
    return {"Kind": "dateRange", "From": from_iso, "To": to_iso}


def val_last_period(value: int, period_type: str) -> dict[str, Any]:
    # LastPeriodValueParser expects {kind:lastPeriod,value:(.*),periodType:(.*)}
    return {"Kind": "lastPeriod", "Value": value, "PeriodType": period_type}


def val_list(value: str) -> dict[str, Any]:
    # ListValueParser expects {kind:listValue,value:(.*)}
    return {"Kind": "listValue", "Value": value}


def make_rule(
    criteria_name: str,
    op_name: str,
    op_type: str,
    value: dict[str, Any],
    user_id: str | None = None,
) -> dict[str, Any]:
    criteria: dict[str, Any] = {
        "Name": criteria_name,
        "Value": value,
        "Operator": {"Name": op_name, "Type": op_type},
    }
    if user_id is not None:
        criteria["UserId"] = user_id
    return {"kind": "rule", "criteria": criteria}


def make_group(match_mode: str, children: list[dict[str, Any]]) -> dict[str, Any]:
    return {"kind": "ruleGroup", "matchMode": match_mode, "children": children}


def compile_rules_tree(root_group: dict[str, Any]) -> list[dict[str, Any]]:
    """Flatten nested group and rule nodes into a SmartPlaylist RulesTree array."""
    nodes: list[dict[str, Any]] = []

    def walk(node: dict[str, Any], level: int, is_root: bool) -> str:
        node_id = str(uuid.uuid4())
        if node["kind"] == "ruleGroup":
            entry: dict[str, Any] = {
                "Id": node_id,
                "IsRoot": is_root,
                "IsExpanded": True,
                "Level": level,
                "Children": [],
                "Data": {
                    "Id": str(uuid.uuid4()),
                    "Kind": "ruleGroup",
                    "MatchMode": node["matchMode"],
                },
            }
            nodes.append(entry)
            entry["Children"] = [walk(ch, level + 1, False) for ch in node["children"]]
        else:
            nodes.append(
                {
                    "Id": node_id,
                    "IsRoot": is_root,
                    "IsExpanded": True,
                    "Level": level,
                    "Children": [],
                    "Data": {
                        "Id": node_id,
                        "Kind": "rule",
                        "Criteria": node["criteria"],
                    },
                }
            )
        return node_id

    walk(root_group, 0, True)
    return nodes


def build_smartplaylist_dto(
    *,
    sp_id: str,
    name: str,
    user_id_nodash: str,
    rules_tree: list[dict[str, Any]],
    smart_type: str = "Collection",
    collection_mode: str = "Item",
    update_type: str = "Live",
    internal_id: int = 0,
    sync_count: int = 0,
    limit: dict[str, Any] | None = None,
    new_item_order: dict[str, Any] | None = None,
    sort_job: dict[str, Any] | None = None,
    source_type: str = "Media Items",
    source: dict[str, Any] | None = None,
    enabled: bool = True,
) -> dict[str, Any]:
    dto: dict[str, Any] = {
        "Id": sp_id,
        "Name": name,
        "RulesTree": rules_tree,
        "UserId": user_id_nodash,
        "Limit": limit or {"HasLimit": False, "MaxItems": 0, "OrderBy": "None"},
        "NewItemOrder": new_item_order or {"HasSort": False, "OrderBy": "None"},
        "LastShuffleUpdate": "2025-01-01T00:00:00.0000000Z",
        "UpdateType": update_type,
        "SmartType": smart_type,
        "InternalId": internal_id,
        "OriginalSmartType": smart_type,
        "ForceCreate": False,
        "CollectionMode": collection_mode,
        "SyncCount": sync_count,
        "LastSyncDuration": 0,
        "Status": "",
        "Enabled": enabled,
        "SourceType": source_type,
        "SortJob": sort_job
        or {
            "Enabled": False,
            "UpdateType": "Daily",
            "OrderBy": "Name",
            "SyncCount": 0,
            "LastSyncDuration": 0,
            "ThenBys": [],
        },
        "MonitorMode": False,
        "UISections": {"Setup": True, "Sort": True, "Rules": True, "Notes": False},
        "Notes": "Automated E2E test",
    }
    if source is not None:
        dto["Source"] = source
    return dto


# ---------------------------------------------------------------------------
# HTTP Client and Library Fixture Discovery
# ---------------------------------------------------------------------------

class EmbyClient:
    def __init__(self, base_url: str, api_key: str, user_token: str | None = None):
        self.base_url = base_url.rstrip("/")
        self.api_key = api_key
        self.user_token = user_token

    def request(
        self,
        path: str,
        method: str = "GET",
        body: Any = None,
        timeout: int = 30,
        use_user_token: bool = False,
    ) -> tuple[int, Any]:
        token = self.user_token if (use_user_token and self.user_token) else self.api_key
        url = f"{self.base_url}{path}"
        data = None
        headers: dict[str, str] = {"X-Emby-Token": token}
        if body is not None:
            # SmartPlaylist JsonValueParsers require compact JSON without spaces.
            data = json.dumps(body, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
            headers["Content-Type"] = "application/json; charset=utf-8"
        req = urllib.request.Request(url, data=data, headers=headers, method=method)
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            raw = resp.read()
            ct = resp.headers.get("Content-Type", "")
            if not raw:
                return resp.status, None
            if "json" in ct or raw.lstrip().startswith((b"{", b"[")):
                return resp.status, json.loads(raw.decode("utf-8"))
            return resp.status, raw

    def wait_ready(self, max_wait: int = 90) -> dict[str, Any]:
        deadline = time.time() + max_wait
        last_err: Exception | None = None
        while time.time() < deadline:
            try:
                st, info = self.request("/emby/System/Info", timeout=5)
                if st == 200 and isinstance(info, dict) and info.get("Version"):
                    return info
            except Exception as exc:
                last_err = exc
            time.sleep(2)
        raise RuntimeError(f"Emby at {self.base_url} not ready within {max_wait}s: {last_err}")


@dataclass
class LibraryFixtures:
    user_id_nodash: str
    user_id_dash: str
    user_name: str
    series1: dict[str, Any]
    series1_episode_count: int
    series1_season_ids: list[str]
    series2: dict[str, Any]
    series2_episode_count: int
    movie1: dict[str, Any]
    movie1_orig_favorite: bool
    movie2: dict[str, Any]
    movie2_orig_played: bool
    series_genre: str
    movie_genre: str
    total_movies: int


def is_safe_name(name: str) -> bool:
    return bool(name) and len(name) >= 2 and not any(ch in UNSAFE_JSV_CHARS for ch in name)


def discover_fixtures(client: EmbyClient, preferred_user_id: str | None = None) -> LibraryFixtures:
    _, users = client.request("/emby/Users")
    assert isinstance(users, list) and users, "No Emby users found"
    chosen = None
    if preferred_user_id:
        want = preferred_user_id.replace("-", "").lower()
        chosen = next((u for u in users if u["Id"].replace("-", "").lower() == want), None)
    if chosen is None:
        chosen = next((u for u in users if u.get("Policy", {}).get("IsAdministrator")), users[0])

    uid_nodash = chosen["Id"].replace("-", "")
    uid_dash = str(uuid.UUID(uid_nodash))

    # Fetch series to count duplicate names before choosing unique fixtures.
    _, series_res = client.request(
        f"/emby/Users/{uid_nodash}/Items?IncludeItemTypes=Series&Recursive=true&Fields=Genres,ProductionYear&Limit=500",
        timeout=60,
    )
    all_series = series_res.get("Items", [])
    series_name_counts = Counter(s.get("Name", "") for s in all_series)

    series_candidates: list[tuple[dict[str, Any], list[dict[str, Any]], list[str]]] = []
    for s in all_series:
        sname = s.get("Name", "")
        if series_name_counts[sname] != 1 or not is_safe_name(sname):
            continue
        _, ep_res = client.request(
            f"/emby/Users/{uid_nodash}/Items?ParentId={s['Id']}&IncludeItemTypes=Episode&Recursive=true"
            "&IsMissing=false&IsVirtualUnofficial=false&Fields=ParentIndexNumber,IndexNumber,SeriesName,SeriesId&Limit=200"
        )
        eps = [e for e in ep_res.get("Items", []) if not e.get("IsVirtualItem") and e.get("LocationType") != "Virtual"]
        if not eps:
            continue
        # Skip merged multi-folder series whose episodes report multiple SeriesId values.
        ep_series_ids = {str(e.get("SeriesId")) for e in eps if e.get("SeriesId")}
        if len(ep_series_ids) > 1:
            continue
        season_ids = sorted({str(e["SeasonId"]) for e in eps if e.get("SeasonId")})
        if season_ids and 2 <= len(eps) <= 40:
            series_candidates.append((s, eps, season_ids))
        if len(series_candidates) >= 10:
            break

    series_candidates.sort(
        key=lambda tup: (
            1 if tup[0].get("Genres") else 0,
            1 if len(tup[2]) >= 2 else 0,
            -abs(len(tup[1]) - 10),
        ),
        reverse=True,
    )
    assert len(series_candidates) >= 2, f"Need at least 2 unique series with 2..40 episodes, found {len(series_candidates)}"
    s1, s1_eps, s1_seasons = series_candidates[0]
    s2_tup = next((c for c in series_candidates[1:] if c[0]["Name"] != s1["Name"]), None)
    assert s2_tup is not None, "Could not select a second distinct series"
    s2, s2_eps, _ = s2_tup

    series_genre = ""
    for cand_s, _, _ in series_candidates:
        for g in cand_s.get("Genres") or []:
            if is_safe_name(g):
                series_genre = g
                break
        if series_genre:
            break

    # Fetch movies to count duplicate names before choosing unique fixtures.
    _, mov_res = client.request(
        f"/emby/Users/{uid_nodash}/Items?IncludeItemTypes=Movie&Recursive=true&Fields=Genres,ProductionYear,UserData&Limit=500",
        timeout=60,
    )
    total_movies = int(mov_res.get("TotalRecordCount", 0))
    all_movies = mov_res.get("Items", [])
    movie_name_counts = Counter(m.get("Name", "") for m in all_movies)
    movies = [
        m
        for m in all_movies
        if m.get("ProductionYear") and movie_name_counts[m.get("Name", "")] == 1 and is_safe_name(m.get("Name", ""))
    ]
    movies_with_genre = [m for m in movies if any(is_safe_name(g) for g in (m.get("Genres") or []))]
    pool = movies_with_genre if len(movies_with_genre) >= 2 else movies
    assert len(pool) >= 2, f"Need at least 2 unique movies with ProductionYear, found {len(pool)}"

    # Prefer non-favorite movie for movie1 and unplayed movie for movie2.
    m1_sorted = sorted(pool, key=lambda m: (1 if not (m.get("UserData") or {}).get("IsFavorite") else 0), reverse=True)
    m1 = m1_sorted[0]
    m2_pool = [m for m in pool if m["Id"] != m1["Id"] and m["Name"] != m1["Name"]]
    assert m2_pool, "Could not select a second distinct movie"
    m2_pool.sort(key=lambda m: (1 if not (m.get("UserData") or {}).get("Played") else 0), reverse=True)
    m2 = m2_pool[0]

    movie_genre = next((g for g in (m1.get("Genres") or []) if is_safe_name(g)), "")
    if not movie_genre:
        movie_genre = next((g for g in (m2.get("Genres") or []) if is_safe_name(g)), "")

    return LibraryFixtures(
        user_id_nodash=uid_nodash,
        user_id_dash=uid_dash,
        user_name=chosen.get("Name", uid_nodash),
        series1=s1,
        series1_episode_count=len(s1_eps),
        series1_season_ids=s1_seasons,
        series2=s2,
        series2_episode_count=len(s2_eps),
        movie1=m1,
        movie1_orig_favorite=bool((m1.get("UserData") or {}).get("IsFavorite")),
        movie2=m2,
        movie2_orig_played=bool((m2.get("UserData") or {}).get("Played")),
        series_genre=series_genre,
        movie_genre=movie_genre,
        total_movies=total_movies,
    )


# ---------------------------------------------------------------------------
# E2E Test Runner
# ---------------------------------------------------------------------------

@dataclass
class TargetSpec:
    label: str
    url: str
    expected_version: str | None = None
    ssh_host: str | None = None
    smartplaylists_dir: str | None = None


@dataclass
class CaseResult:
    name: str
    passed: bool
    duration_ms: int
    detail: str = ""
    error: str = ""


@dataclass
class TargetReport:
    label: str
    url: str
    emby_version: str = ""
    plugin_version: str = ""
    cases: list[CaseResult] = field(default_factory=list)
    fatal_error: str = ""

    @property
    def passed_count(self) -> int:
        return sum(1 for c in self.cases if c.passed)

    @property
    def failed_count(self) -> int:
        return sum(1 for c in self.cases if not c.passed)


class SmartPlaylistE2ERunner:
    def __init__(
        self,
        spec: TargetSpec,
        api_key: str,
        user_token: str | None = None,
        preferred_user_id: str | None = None,
        skip_live: bool = False,
        verify_existing_boxsets: list[str] | None = None,
    ):
        self.spec = spec
        self.client = EmbyClient(spec.url, api_key, user_token=user_token)
        self.preferred_user_id = preferred_user_id
        self.skip_live = skip_live
        self.verify_existing_boxsets = verify_existing_boxsets or []
        self.report = TargetReport(label=spec.label, url=spec.url)
        self.fx: LibraryFixtures | None = None
        self.created_sp_dtos: dict[str, dict[str, Any]] = {}
        self.created_emby_item_ids: set[str] = set()
        self.favorite_restore_needed = False
        self.played_restore_needed = False
        self.cleanup_warnings: list[str] = []
        self.emby48_delete_needs_user_token = False
        self.run_tag = f"{spec.label}_{uuid.uuid4().hex[:6]}"

    # --- Helpers ---

    def save_sp(self, dto: dict[str, Any]) -> dict[str, Any]:
        # SaveSortJobPlaylist saves to the store and updates the cache without a browser session.
        _, resp = self.client.request("/emby/smartplaylist/sort", method="POST", body=dto)
        if not isinstance(resp, dict) or not resp.get("Success"):
            raise AssertionError(f"Save SmartPlaylist failed for {dto.get('Name')}: {resp}")
        self.created_sp_dtos[dto["Id"]] = dto
        return resp.get("Response") or dto

    def get_info(self, sp_id: str) -> dict[str, Any]:
        _, dto = self.client.request(f"/emby/smartplaylist/info/{sp_id}")
        assert isinstance(dto, dict), f"Unexpected info response for {sp_id}: {dto}"
        return dto

    def execute_and_wait(self, sp_id: str, timeout: int = 45) -> dict[str, Any]:
        prev = self.get_info(sp_id)
        prev_sync = int(prev.get("SyncCount") or 0)
        prev_status = str(prev.get("Status") or "")
        self.client.request(f"/emby/smartplaylist/info/{sp_id}", method="POST")
        deadline = time.time() + timeout
        cur = prev
        while time.time() < deadline:
            time.sleep(1.0)
            cur = self.get_info(sp_id)
            cur_status = str(cur.get("Status") or "")
            if int(cur.get("SyncCount") or 0) > prev_sync:
                iid = cur.get("InternalId")
                if isinstance(iid, int) and iid > 0:
                    self.created_emby_item_ids.add(str(iid))
                if cur_status.startswith("Error"):
                    raise AssertionError(f"SmartPlaylist {sp_id} execution errored: {cur_status}")
                return cur
            # Fail fast if SmartPlaylistUpdater wrote an Error status without incrementing SyncCount.
            if cur_status.startswith("Error") and cur_status != prev_status:
                raise AssertionError(f"SmartPlaylist {sp_id} execution failed: {cur_status}")
        raise AssertionError(
            f"SmartPlaylist {sp_id} did not advance SyncCount (stuck at {prev_sync}, status={cur.get('Status')})"
        )

    def get_children(
        self,
        parent_id: int | str,
        fields: str = "Genres,ProductionYear,SeriesName,SeriesId",
    ) -> list[dict[str, Any]]:
        assert self.fx is not None
        items: list[dict[str, Any]] = []
        start = 0
        page_size = 500
        while True:
            _, res = self.client.request(
                f"/emby/Users/{self.fx.user_id_nodash}/Items?ParentId={parent_id}"
                f"&Fields={fields}&StartIndex={start}&Limit={page_size}"
            )
            batch = list(res.get("Items", []))
            items.extend(batch)
            total = int(res.get("TotalRecordCount", len(items)))
            if not batch or len(items) >= total:
                break
            start += len(batch)
        return items

    def get_boxset_counts(self, names: list[str]) -> dict[str, int]:
        assert self.fx is not None
        wanted = set(names)
        _, res = self.client.request(
            f"/emby/Users/{self.fx.user_id_nodash}/Items?IncludeItemTypes=BoxSet&Recursive=true"
        )
        out: dict[str, int] = {}
        for item in res.get("Items", []):
            if item["Name"] in wanted:
                _, ch = self.client.request(
                    f"/emby/Users/{self.fx.user_id_nodash}/Items?ParentId={item['Id']}&Limit=1"
                )
                out[item["Name"]] = int(ch.get("TotalRecordCount", 0))
        missing = sorted(wanted - set(out.keys()))
        if missing:
            raise AssertionError(f"Requested existing BoxSets not found on server: {missing}")
        return out

    def set_favorite(self, item_id: str, fav: bool) -> None:
        assert self.fx is not None
        method = "POST" if fav else "DELETE"
        self.client.request(f"/emby/Users/{self.fx.user_id_nodash}/FavoriteItems/{item_id}", method=method)

    def set_played(self, item_id: str, played: bool) -> None:
        assert self.fx is not None
        method = "POST" if played else "DELETE"
        self.client.request(f"/emby/Users/{self.fx.user_id_nodash}/PlayedItems/{item_id}", method=method)

    def run_case(self, name: str, fn) -> Any:
        t0 = time.monotonic()
        try:
            detail = fn()
            dt = int((time.monotonic() - t0) * 1000)
            self.report.cases.append(CaseResult(name=name, passed=True, duration_ms=dt, detail=str(detail or "")))
            return detail
        except Exception as exc:
            dt = int((time.monotonic() - t0) * 1000)
            self.report.cases.append(
                CaseResult(name=name, passed=False, duration_ms=dt, error=f"{type(exc).__name__}: {exc}")
            )
            return None

    # --- Teardown ---

    def cleanup(self) -> None:
        # 1. Capture live InternalIds first, then disable all temporary SmartPlaylists
        #    in store/cache so future Live or SortJob triggers cannot resurrect items.
        for sp_id, dto in list(self.created_sp_dtos.items()):
            live_internal_id = int(dto.get("InternalId") or 0)
            try:
                info = self.get_info(sp_id)
                iid = info.get("InternalId")
                if isinstance(iid, int) and iid > 0:
                    live_internal_id = iid
                    self.created_emby_item_ids.add(str(iid))
            except Exception:
                pass
            try:
                disabled = json.loads(json.dumps(dto))
                disabled["InternalId"] = live_internal_id
                disabled["Enabled"] = False
                disabled["UpdateType"] = "Manual"
                disabled["SortJob"] = {
                    "Enabled": False,
                    "UpdateType": "Daily",
                    "OrderBy": "Name",
                    "SyncCount": 0,
                    "LastSyncDuration": 0,
                    "ThenBys": [],
                }
                self.client.request("/emby/smartplaylist/sort", method="POST", body=disabled)
            except Exception as exc:
                self.cleanup_warnings.append(f"disable {sp_id}: {exc}")

        # 2. Restore mutated user data (Favorite on movie1, Played on movie2).
        if self.fx and self.favorite_restore_needed:
            try:
                self.set_favorite(self.fx.movie1["Id"], self.fx.movie1_orig_favorite)
            except Exception as exc:
                self.cleanup_warnings.append(f"restore favorite: {exc}")

        if self.fx and self.played_restore_needed:
            try:
                self.set_played(self.fx.movie2["Id"], self.fx.movie2_orig_played)
            except Exception as exc:
                self.cleanup_warnings.append(f"restore played: {exc}")

        # 3. If a user token is available, call plugin DELETE API to evict cache + delete folder.
        if self.client.user_token:
            for sp_id in list(self.created_sp_dtos.keys()):
                try:
                    self.client.request(
                        f"/emby/smartplaylist/{sp_id}/false", method="DELETE", use_user_token=True
                    )
                except Exception as exc:
                    self.cleanup_warnings.append(f"delete api {sp_id}: {exc}")

        # 4. Sweep any remaining __e2e_sp_ BoxSets or Playlists and delete via Emby API.
        if self.fx:
            for item_type in ("BoxSet", "Playlist"):
                try:
                    _, res = self.client.request(
                        f"/emby/Users/{self.fx.user_id_nodash}/Items?IncludeItemTypes={item_type}&Recursive=true"
                    )
                    for it in res.get("Items", []):
                        if str(it.get("Name", "")).startswith(PREFIX):
                            self.created_emby_item_ids.add(str(it["Id"]))
                except Exception:
                    pass

        if self.created_emby_item_ids:
            sorted_ids = sorted(self.created_emby_item_ids)
            use_utok = bool(self.client.user_token)
            batch_failed = False
            try:
                # Batch DELETE avoids per-BoxSet cache rebuild latency on Emby 4.9/4.10.
                self.client.request(
                    f"/emby/Items?Ids={','.join(sorted_ids)}",
                    method="DELETE",
                    use_user_token=use_utok,
                    timeout=120,
                )
            except urllib.error.HTTPError as exc:
                err_body = ""
                try:
                    err_body = exc.read().decode("utf-8", errors="replace")
                except Exception:
                    pass
                if exc.code == 400 and not use_utok and "Parameter 'user'" in html.unescape(err_body):
                    # Emby 4.8 DeleteItems requires a logged-in user session token.
                    self.emby48_delete_needs_user_token = True
                else:
                    batch_failed = True
            except Exception:
                batch_failed = True

            if batch_failed:
                # Fallback to single-item deletes so one missing ID or batch error does not skip the rest.
                for iid in sorted_ids:
                    try:
                        self.client.request(
                            f"/emby/Items?Ids={iid}",
                            method="DELETE",
                            use_user_token=use_utok,
                            timeout=60,
                        )
                    except urllib.error.HTTPError as inner_exc:
                        if inner_exc.code != 404:
                            self.cleanup_warnings.append(f"delete item {iid}: {inner_exc}")
                    except Exception as inner_exc:
                        self.cleanup_warnings.append(f"delete item {iid}: {inner_exc}")

        # 5. Remove disk files for headless API-key runs when smartplaylists_dir is given.
        if self.fx and self.spec.smartplaylists_dir and self.created_sp_dtos:
            user_dir = f"{self.spec.smartplaylists_dir.rstrip('/')}/{self.fx.user_id_dash}"
            sp_ids = list(self.created_sp_dtos.keys())
            if self.spec.ssh_host:
                quoted = " ".join(
                    shlex.quote(f"{user_dir}/{sid}.{ext}")
                    for sid in sp_ids
                    for ext in ("json", "log", "failed")
                )
                proc = subprocess.run(
                    ["ssh", "-o", "BatchMode=yes", "--", self.spec.ssh_host, f"rm -f -- {quoted}"],
                    capture_output=True,
                    text=True,
                    timeout=30,
                    check=False,
                )
                if proc.returncode != 0:
                    self.cleanup_warnings.append(f"ssh cleanup failed (rc={proc.returncode}): {proc.stderr.strip()}")
            else:
                for sid in sp_ids:
                    for ext in ("json", "log", "failed"):
                        p = Path(user_dir) / f"{sid}.{ext}"
                        try:
                            if p.exists():
                                p.unlink(missing_ok=True)
                        except OSError as exc:
                            self.cleanup_warnings.append(f"unlink {p}: {exc}")

    # --- Test Suite ---

    def run_all(self) -> TargetReport:
        try:
            sys_info = self.client.wait_ready()
            self.report.emby_version = str(sys_info.get("Version", ""))

            # Test 01: Plugin load state and embedded JS/HTML resources
            def t01():
                if self.spec.expected_version:
                    assert self.report.emby_version == self.spec.expected_version, (
                        f"Expected Emby {self.spec.expected_version}, got {self.report.emby_version}"
                    )
                _, plugins = self.client.request("/emby/Plugins")
                sp = next((p for p in plugins if p.get("Name") == "Smart Playlist"), None)
                assert sp is not None, "Smart Playlist plugin not loaded"
                ver = str(sp.get("Version", ""))
                self.report.plugin_version = ver
                js_st, js_bytes = self.client.request(f"/web/configurationpage?name=smartplaylist.{ver}.js")
                assert js_st == 200 and isinstance(js_bytes, bytes) and len(js_bytes) > 100_000, (
                    f"Invalid embedded JS: status={js_st}, size={len(js_bytes) if isinstance(js_bytes, bytes) else 0}"
                )
                assert b"__smartPlaylistRoots" in js_bytes, "Embedded JS missing __smartPlaylistRoots fix"
                html_st, html_bytes = self.client.request(f"/web/configurationpage?name=smartplaylist.{ver}.html")
                assert html_st == 200 and f"smartplaylist.{ver}.js".encode("utf-8") in html_bytes, (
                    "Embedded HTML missing matching data-controller JS reference"
                )
                return f"Emby {self.report.emby_version}, plugin {ver}, js={len(js_bytes)}B"

            self.run_case("01_plugin_and_embedded_ui", t01)

            self.fx = discover_fixtures(self.client, self.preferred_user_id)
            fx = self.fx

            # Test 02: Explain rules API (also exercises Emby 4.8/4.9/4.10 Getter stream/codec ABI)
            def t02():
                rules = compile_rules_tree(
                    make_group(
                        "All",
                        [
                            make_rule("Media Type", "is", "listMapValue", val_list_map("Episode")),
                            make_rule("Series", "is", "string", val_string(fx.series1["Name"])),
                            make_rule("Stream: Audio Language", "is", "listValue", val_list("eng")),
                            make_rule("Stream: Subtitle Language", "is", "listValue", val_list("eng")),
                            make_rule("Stream: Audio Codec", "is", "listValue", val_list("aac")),
                            make_rule("Stream: Video Codec", "is", "listValue", val_list("h264")),
                        ],
                    )
                )
                dto = build_smartplaylist_dto(
                    sp_id=str(uuid.uuid4()),
                    name=f"{PREFIX}explain",
                    user_id_nodash=fx.user_id_nodash,
                    rules_tree=rules,
                )
                _, resp = self.client.request("/emby/smartplaylist/explain_rules", method="POST", body=dto)
                assert isinstance(resp, dict) and resp.get("Success"), f"explain_rules failed: {resp}"
                return f"WHERE tree + 4 stream/codec Getter ABI checks passed"

            self.run_case("02_explain_rules_api", t02)

            s1_ep_rules = compile_rules_tree(
                make_group(
                    "All",
                    [
                        make_rule("Media Type", "is", "listMapValue", val_list_map("Episode")),
                        make_rule("Series", "is", "string", val_string(fx.series1["Name"])),
                    ],
                )
            )

            live_series_sp_id = str(uuid.uuid4())
            live_season_sp_id = str(uuid.uuid4())
            live_item_sp_id = str(uuid.uuid4())
            live_stale_pl_sp_id = str(uuid.uuid4())

            # Test 03: CollectionMode=Series, PlaylistInfoService count, and idempotency
            def t03():
                dto = build_smartplaylist_dto(
                    sp_id=live_series_sp_id,
                    name=f"{PREFIX}col_series_{self.run_tag}",
                    user_id_nodash=fx.user_id_nodash,
                    rules_tree=s1_ep_rules,
                    smart_type="Collection",
                    collection_mode="Series",
                    update_type="Live",
                )
                self.save_sp(dto)
                r1 = self.execute_and_wait(live_series_sp_id)
                r2 = self.execute_and_wait(live_series_sp_id)
                children = self.get_children(r2["InternalId"])
                types = sorted({c.get("Type") for c in children})
                assert types == ["Series"], f"Expected ['Series'], got {types}"
                assert len(children) == 1 and str(children[0]["Id"]) == str(fx.series1["Id"]), (
                    f"Expected Series1 {fx.series1['Name']}, got {[c['Name'] for c in children]}"
                )
                assert len(r2.get("Items") or []) == 1, f"Info API Items should be 1 Series, got {len(r2.get('Items') or [])}"
                assert "Removed: 0 Added: 0" in str(r2.get("Status")), f"2nd run not idempotent: {r2.get('Status')}"
                return f"Series={fx.series1['Name']}, run1={r1['Status']}, run2={r2['Status']}"

            self.run_case("03_collection_mode_series_and_idempotency", t03)

            # Test 04: CollectionMode=Season
            def t04():
                dto = build_smartplaylist_dto(
                    sp_id=live_season_sp_id,
                    name=f"{PREFIX}col_season_{self.run_tag}",
                    user_id_nodash=fx.user_id_nodash,
                    rules_tree=s1_ep_rules,
                    smart_type="Collection",
                    collection_mode="Season",
                    update_type="Live",
                )
                self.save_sp(dto)
                self.execute_and_wait(live_season_sp_id)
                r2 = self.execute_and_wait(live_season_sp_id)
                children = self.get_children(r2["InternalId"])
                types = sorted({c.get("Type") for c in children})
                assert types == ["Season"], f"Expected ['Season'], got {types}"
                assert len(children) == len(fx.series1_season_ids), (
                    f"Expected {len(fx.series1_season_ids)} seasons, got {len(children)}"
                )
                assert "Removed: 0 Added: 0" in str(r2.get("Status")), f"2nd run not idempotent: {r2.get('Status')}"
                return f"seasons={len(children)}, status={r2['Status']}"

            self.run_case("04_collection_mode_season", t04)

            # Test 05: CollectionMode=Item (Episodes)
            def t05():
                dto = build_smartplaylist_dto(
                    sp_id=live_item_sp_id,
                    name=f"{PREFIX}col_item_{self.run_tag}",
                    user_id_nodash=fx.user_id_nodash,
                    rules_tree=s1_ep_rules,
                    smart_type="Collection",
                    collection_mode="Item",
                    update_type="Live",
                )
                self.save_sp(dto)
                self.execute_and_wait(live_item_sp_id)
                r2 = self.execute_and_wait(live_item_sp_id)
                children = self.get_children(r2["InternalId"])
                types = sorted({c.get("Type") for c in children})
                assert types == ["Episode"], f"Expected ['Episode'], got {types}"
                assert len(children) == fx.series1_episode_count, (
                    f"Expected {fx.series1_episode_count} episodes, got {len(children)}"
                )
                assert "Removed: 0 Added: 0" in str(r2.get("Status")), f"2nd run not idempotent: {r2.get('Status')}"
                return f"episodes={len(children)}, status={r2['Status']}"

            self.run_case("05_collection_mode_item_episodes", t05)

            # Test 06: In-place CollectionMode switch Item -> Season -> Series -> Item
            def t06():
                sp_id = str(uuid.uuid4())
                name = f"{PREFIX}col_switch_{self.run_tag}"
                transitions = [
                    ("Item", ["Episode"], fx.series1_episode_count),
                    ("Season", ["Season"], len(fx.series1_season_ids)),
                    ("Series", ["Series"], 1),
                    ("Item", ["Episode"], fx.series1_episode_count),
                ]
                orig_internal = 0
                cur_sync = 0
                for mode, exp_types, exp_cnt in transitions:
                    dto = build_smartplaylist_dto(
                        sp_id=sp_id,
                        name=name,
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=s1_ep_rules,
                        smart_type="Collection",
                        collection_mode=mode,
                        update_type="Manual",
                        internal_id=orig_internal,
                        sync_count=cur_sync,
                    )
                    self.save_sp(dto)
                    res = self.execute_and_wait(sp_id)
                    got_internal = int(res["InternalId"])
                    if orig_internal == 0:
                        orig_internal = got_internal
                    else:
                        assert got_internal == orig_internal, (
                            f"Mode switch recreated collection: {orig_internal} -> {got_internal}"
                        )
                    cur_sync = int(res["SyncCount"])
                    ch = self.get_children(got_internal)
                    got_types = sorted({c.get("Type") for c in ch})
                    assert got_types == exp_types and len(ch) == exp_cnt, (
                        f"Mode={mode}: expected {exp_types} x {exp_cnt}, got {got_types} x {len(ch)}"
                    )
                return f"in-place BoxSet {orig_internal}: Item->Season->Series->Item verified"

            self.run_case("06_collection_mode_switching_cleanup", t06)

            # Test 07: Playlist with stale CollectionMode=Series (2ee618a P0 regression)
            def t07():
                dto = build_smartplaylist_dto(
                    sp_id=live_stale_pl_sp_id,
                    name=f"{PREFIX}pl_stale_{self.run_tag}",
                    user_id_nodash=fx.user_id_nodash,
                    rules_tree=s1_ep_rules,
                    smart_type="Playlist",
                    collection_mode="Series",
                    update_type="Live",
                )
                self.save_sp(dto)
                self.execute_and_wait(live_stale_pl_sp_id)
                r2 = self.execute_and_wait(live_stale_pl_sp_id)
                r3 = self.execute_and_wait(live_stale_pl_sp_id)
                ch3 = self.get_children(r3["InternalId"])
                assert len(ch3) == fx.series1_episode_count, (
                    f"Expected {fx.series1_episode_count} episodes (0 dupes), got {len(ch3)}"
                )
                assert all(c.get("Type") == "Episode" and str(c.get("SeriesId")) == str(fx.series1["Id"]) for c in ch3)
                assert "Removed: 0 Added: 0" in str(r2.get("Status")) and "Removed: 0 Added: 0" in str(r3.get("Status")), (
                    f"Stale-mode playlist not idempotent: r2={r2.get('Status')}, r3={r3.get('Status')}"
                )

                # Switch rule to Series2 and verify actual member identity changed.
                s2_rules = compile_rules_tree(
                    make_group(
                        "All",
                        [
                            make_rule("Media Type", "is", "listMapValue", val_list_map("Episode")),
                            make_rule("Series", "is", "string", val_string(fx.series2["Name"])),
                        ],
                    )
                )
                dto_s2 = build_smartplaylist_dto(
                    sp_id=live_stale_pl_sp_id,
                    name=f"{PREFIX}pl_stale_{self.run_tag}",
                    user_id_nodash=fx.user_id_nodash,
                    rules_tree=s2_rules,
                    smart_type="Playlist",
                    collection_mode="Series",
                    update_type="Live",
                    internal_id=int(r3["InternalId"]),
                    sync_count=int(r3["SyncCount"]),
                )
                self.save_sp(dto_s2)
                r_sw = self.execute_and_wait(live_stale_pl_sp_id)
                ch_sw = self.get_children(r_sw["InternalId"])
                assert len(ch_sw) == fx.series2_episode_count, (
                    f"After rule switch, expected {fx.series2_episode_count}, got {len(ch_sw)}"
                )
                assert all(
                    c.get("Type") == "Episode"
                    and (
                        str(c.get("SeriesId")) == str(fx.series2["Id"])
                        or str(c.get("SeriesName")) == str(fx.series2["Name"])
                    )
                    for c in ch_sw
                ), "Playlist still contains non-Series2 items after rule switch"

                # Switch back to Series1 for Live test.
                dto_back = build_smartplaylist_dto(
                    sp_id=live_stale_pl_sp_id,
                    name=f"{PREFIX}pl_stale_{self.run_tag}",
                    user_id_nodash=fx.user_id_nodash,
                    rules_tree=s1_ep_rules,
                    smart_type="Playlist",
                    collection_mode="Series",
                    update_type="Live",
                    internal_id=int(r_sw["InternalId"]),
                    sync_count=int(r_sw["SyncCount"]),
                )
                self.save_sp(dto_back)
                r_back = self.execute_and_wait(live_stale_pl_sp_id)
                ch_back = self.get_children(r_back["InternalId"])
                assert len(ch_back) == fx.series1_episode_count
                return f"3x idempotent ({fx.series1_episode_count} eps) + rule switch ({fx.series2_episode_count} eps) verified"

            self.run_case("07_playlist_stale_collection_mode_regression", t07)

            # Test 08: Movie Year exact match and range filter (paginated)
            def t08():
                y = int(fx.movie1["ProductionYear"])
                sp_a = str(uuid.uuid4())
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_a,
                        name=f"{PREFIX}year_is_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=compile_rules_tree(
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                    make_rule("Year", "is", "number", val_number(y)),
                                ],
                            )
                        ),
                        update_type="Manual",
                    )
                )
                ra = self.execute_and_wait(sp_a)
                ch_a = self.get_children(ra["InternalId"])
                assert any(str(c["Id"]) == str(fx.movie1["Id"]) for c in ch_a), f"Movie1 missing from Year=={y}"
                assert all(c.get("Type") == "Movie" and int(c.get("ProductionYear") or 0) == y for c in ch_a), (
                    f"Year=={y} returned non-matching item"
                )

                sp_b = str(uuid.uuid4())
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_b,
                        name=f"{PREFIX}year_rng_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=compile_rules_tree(
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                    make_rule("Year", "is in the range", "numberRange", val_number_range(y - 1, y)),
                                ],
                            )
                        ),
                        update_type="Manual",
                    )
                )
                rb = self.execute_and_wait(sp_b)
                ch_b = self.get_children(rb["InternalId"])
                assert len(ch_b) >= len(ch_a), f"Range [{y-1},{y}] count {len(ch_b)} < Year=={y} count {len(ch_a)}"
                assert all(y - 1 <= int(c.get("ProductionYear") or 0) <= y for c in ch_b), (
                    f"Range [{y-1},{y}] returned out-of-range year"
                )
                return f"year=={y}: {len(ch_a)} movies, range[{y-1}..{y}]: {len(ch_b)} movies"

            self.run_case("08_movie_year_and_range_filters", t08)

            # Test 09: String operators (Movie Name exact match and Regex match)
            def t09():
                m1_name = fx.movie1["Name"]
                sp_a = str(uuid.uuid4())
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_a,
                        name=f"{PREFIX}str_exact_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=compile_rules_tree(
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                    make_rule("Movie Name", "is", "string", val_string(m1_name)),
                                ],
                            )
                        ),
                        update_type="Manual",
                    )
                )
                ra = self.execute_and_wait(sp_a)
                ch_a = self.get_children(ra["InternalId"])
                assert len(ch_a) == 1 and str(ch_a[0]["Id"]) == str(fx.movie1["Id"])

                sp_b = str(uuid.uuid4())
                pat = f"^{re.escape(m1_name)}$"
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_b,
                        name=f"{PREFIX}str_regex_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=compile_rules_tree(
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                    make_rule("Name", "regular expression (match)", "regex", val_regex(pat, False)),
                                ],
                            )
                        ),
                        update_type="Manual",
                    )
                )
                rb = self.execute_and_wait(sp_b)
                ch_b = self.get_children(rb["InternalId"])
                assert any(str(c["Id"]) == str(fx.movie1["Id"]) for c in ch_b), f"Regex {pat} missed Movie1"
                return f"exact={len(ch_a)}, regex={len(ch_b)} for '{m1_name}'"

            self.run_case("09_string_and_regex_filters", t09)

            # Test 10: Genre (Tree Crawl) on TV Series and Genre on Movies
            def t10():
                details = []
                assert fx.series_genre or fx.movie_genre, "Library has no safe genre metadata to verify"
                if fx.series_genre:
                    sp_s = str(uuid.uuid4())
                    self.save_sp(
                        build_smartplaylist_dto(
                            sp_id=sp_s,
                            name=f"{PREFIX}genre_tv_{self.run_tag}",
                            user_id_nodash=fx.user_id_nodash,
                            rules_tree=compile_rules_tree(
                                make_group(
                                    "All",
                                    [
                                        make_rule("Media Type", "is", "listMapValue", val_list_map("Episode")),
                                        make_rule("Genre (Tree Crawl)", "contains", "string", val_string(fx.series_genre)),
                                    ],
                                )
                            ),
                            smart_type="Collection",
                            collection_mode="Series",
                            update_type="Manual",
                        )
                    )
                    rs = self.execute_and_wait(sp_s)
                    ch_s = self.get_children(rs["InternalId"])
                    assert len(ch_s) >= 1, f"Genre (Tree Crawl) '{fx.series_genre}' matched 0 series"
                    assert all(c.get("Type") == "Series" for c in ch_s)
                    assert all(
                        any(fx.series_genre.lower() in g.lower() for g in (c.get("Genres") or []))
                        for c in ch_s
                    ), f"Series missing genre '{fx.series_genre}'"
                    details.append(f"tv_genre({fx.series_genre})={len(ch_s)}")
                if fx.movie_genre:
                    sp_m = str(uuid.uuid4())
                    self.save_sp(
                        build_smartplaylist_dto(
                            sp_id=sp_m,
                            name=f"{PREFIX}genre_mv_{self.run_tag}",
                            user_id_nodash=fx.user_id_nodash,
                            rules_tree=compile_rules_tree(
                                make_group(
                                    "All",
                                    [
                                        make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                        make_rule("Genre", "contains", "string", val_string(fx.movie_genre)),
                                    ],
                                )
                            ),
                            smart_type="Collection",
                            collection_mode="Item",
                            update_type="Manual",
                        )
                    )
                    rm = self.execute_and_wait(sp_m)
                    ch_m = self.get_children(rm["InternalId"])
                    assert len(ch_m) >= 1, f"Movie Genre '{fx.movie_genre}' matched 0 movies"
                    assert all(
                        any(fx.movie_genre.lower() in g.lower() for g in (c.get("Genres") or []))
                        for c in ch_m
                    ), f"Movie missing genre '{fx.movie_genre}'"
                    details.append(f"movie_genre({fx.movie_genre})={len(ch_m)}")
                return ", ".join(details)

            self.run_case("10_genre_tree_crawl_and_movie_genre", t10)

            # Test 11: Nested RuleGroup (Any inside All)
            nested_col_sp_id = str(uuid.uuid4())

            def t11():
                rules = compile_rules_tree(
                    make_group(
                        "All",
                        [
                            make_rule("Media Type", "is", "listMapValue", val_list_map("Episode")),
                            make_group(
                                "Any",
                                [
                                    make_rule("Series", "is", "string", val_string(fx.series1["Name"])),
                                    make_rule("Series", "is", "string", val_string(fx.series2["Name"])),
                                ],
                            ),
                        ],
                    )
                )
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=nested_col_sp_id,
                        name=f"{PREFIX}nested_any_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=rules,
                        smart_type="Collection",
                        collection_mode="Series",
                        update_type="Manual",
                    )
                )
                res = self.execute_and_wait(nested_col_sp_id)
                ch = self.get_children(res["InternalId"])
                got_ids = {str(c["Id"]) for c in ch}
                want_ids = {str(fx.series1["Id"]), str(fx.series2["Id"])}
                assert got_ids == want_ids, f"Expected {want_ids}, got {got_ids}"
                return f"matched 2 series: {fx.series1['Name']} + {fx.series2['Name']}"

            self.run_case("11_nested_rule_group_all_and_any", t11)

            # Test 12: Shrink existing collection to 0 items
            def t12():
                sp_id = str(uuid.uuid4())
                name = f"{PREFIX}shrink_zero_{self.run_tag}"
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_id,
                        name=name,
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=s1_ep_rules,
                        smart_type="Collection",
                        collection_mode="Series",
                        update_type="Manual",
                    )
                )
                r1 = self.execute_and_wait(sp_id)
                assert len(self.get_children(r1["InternalId"])) == 1
                empty_rules = compile_rules_tree(
                    make_group(
                        "All",
                        [
                            make_rule("Media Type", "is", "listMapValue", val_list_map("Episode")),
                            make_rule("Series", "is", "string", val_string("__nonexistent_e2e_series_99999__")),
                        ],
                    )
                )
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_id,
                        name=name,
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=empty_rules,
                        smart_type="Collection",
                        collection_mode="Series",
                        update_type="Manual",
                        internal_id=int(r1["InternalId"]),
                        sync_count=int(r1["SyncCount"]),
                    )
                )
                r2 = self.execute_and_wait(sp_id)
                ch2 = self.get_children(r2["InternalId"])
                assert len(ch2) == 0, f"Expected 0 items after shrink, got {len(ch2)}"
                return f"1 -> 0 clean shrink ({r2['Status']})"

            self.run_case("12_shrink_collection_to_empty", t12)

            # Test 13: Limit & Ordering (Collection Limit + Playlist NewItemOrder)
            def t13():
                max_n = min(5, max(1, fx.total_movies - 1)) if fx.total_movies > 2 else fx.total_movies
                assert max_n >= 2
                all_movies_rule = compile_rules_tree(
                    make_group("All", [make_rule("Media Type", "is", "listMapValue", val_list_map("Movie"))])
                )
                sp_col = str(uuid.uuid4())
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_col,
                        name=f"{PREFIX}limit_col_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=all_movies_rule,
                        smart_type="Collection",
                        collection_mode="Item",
                        update_type="Manual",
                        limit={"HasLimit": True, "MaxItems": max_n, "OrderBy": "Added date desc"},
                    )
                )
                self.execute_and_wait(sp_col)
                rc2 = self.execute_and_wait(sp_col)
                ch_c = self.get_children(rc2["InternalId"])
                assert len(ch_c) == max_n, f"Limited collection expected {max_n}, got {len(ch_c)}"

                # Playlist with locale-independent numeric NewItemOrder=Runtime asc on Series1 episodes
                sp_pl = str(uuid.uuid4())
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_pl,
                        name=f"{PREFIX}order_pl_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=s1_ep_rules,
                        smart_type="Playlist",
                        collection_mode="Item",
                        update_type="Manual",
                        new_item_order={"HasSort": True, "OrderBy": "Runtime asc"},
                    )
                )
                rp = self.execute_and_wait(sp_pl)
                ch_p = self.get_children(rp["InternalId"], fields="RunTimeTicks")
                assert len(ch_p) == fx.series1_episode_count, (
                    f"Ordered playlist expected {fx.series1_episode_count}, got {len(ch_p)}"
                )
                rt_keys = [-1 if c.get("RunTimeTicks") is None else int(c["RunTimeTicks"]) for c in ch_p]
                assert rt_keys == sorted(rt_keys), f"Playlist NewItemOrder=Runtime asc not sorted: {rt_keys}"
                return f"collection={len(ch_c)}/{max_n}, playlist runtime-sorted={len(ch_p)} eps"

            self.run_case("13_limit_and_ordering", t13)

            # Test 14: SortJob scheduled task execution on Playlist (Runtime desc -> Runtime asc)
            def t14():
                sp_id = str(uuid.uuid4())
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_id,
                        name=f"{PREFIX}sortjob_pl_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=s1_ep_rules,
                        smart_type="Playlist",
                        collection_mode="Series",
                        update_type="Manual",
                        new_item_order={"HasSort": True, "OrderBy": "Runtime desc"},
                        sort_job={
                            "Enabled": True,
                            "UpdateType": "Daily",
                            "OrderBy": "Runtime asc",
                            "SyncCount": 0,
                            "LastSyncDuration": 0,
                            "NextUpdate": "2020-01-01T00:00:00.0000000Z",
                            "ThenBys": [],
                        },
                    )
                )
                r1 = self.execute_and_wait(sp_id)
                assert len(r1.get("Items") or []) == fx.series1_episode_count

                _, tasks = self.client.request("/emby/ScheduledTasks")
                sort_task = next((t for t in tasks if t.get("Name") == "Sort all Smart Playlists"), None)
                assert sort_task is not None, "Scheduled task 'Sort all Smart Playlists' not found"
                self.client.request(f"/emby/ScheduledTasks/Running/{sort_task['Id']}", method="POST")

                deadline = time.time() + 45
                sorted_info = r1
                while time.time() < deadline:
                    time.sleep(1.5)
                    sorted_info = self.get_info(sp_id)
                    sj = sorted_info.get("SortJob") or {}
                    if int(sj.get("SyncCount") or 0) > 0:
                        break
                sj = sorted_info.get("SortJob") or {}
                assert int(sj.get("SyncCount") or 0) > 0, f"SortJob did not run: {sj}"
                assert str(sj.get("Status") or "").startswith("Sorted "), f"SortJob failed: {sj}"
                ch_after = self.get_children(sorted_info["InternalId"], fields="RunTimeTicks")
                assert len(ch_after) == fx.series1_episode_count, (
                    f"SortJob changed item count: {len(ch_after)} != {fx.series1_episode_count}"
                )
                rt_after = [-1 if c.get("RunTimeTicks") is None else int(c["RunTimeTicks"]) for c in ch_after]
                assert rt_after == sorted(rt_after), f"SortJob Runtime asc not sorted: {rt_after}"
                return f"SortJob status='{sj.get('Status')}', sorted items={len(ch_after)}"

            self.run_case("14_sort_job_execution", t14)

            # Test 15: Chained execution (SourceType=Smart Playlist (Execute))
            def t15():
                prev_parent_sync = int(self.get_info(nested_col_sp_id).get("SyncCount") or 0)
                chain_id = str(uuid.uuid4())
                # Filter "Series is not series2": against the full library this would match
                # dozens of series, so matching ONLY series1 proves chaining scoped to nested_col_sp_id.
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=chain_id,
                        name=f"{PREFIX}chain_sp_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=compile_rules_tree(
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Episode")),
                                    make_rule("Series", "is not", "string", val_string(fx.series2["Name"])),
                                ],
                            )
                        ),
                        smart_type="Collection",
                        collection_mode="Series",
                        update_type="Manual",
                        source_type="Smart Playlist (Execute)",
                        source={"Id": nested_col_sp_id, "Name": f"{PREFIX}nested_any_{self.run_tag}"},
                    )
                )
                rc = self.execute_and_wait(chain_id, timeout=60)
                parent_after_sync = int(self.get_info(nested_col_sp_id).get("SyncCount") or 0)
                assert parent_after_sync > prev_parent_sync, (
                    f"Linked parent SmartPlaylist did not execute: SyncCount stayed at {prev_parent_sync}"
                )
                ch = self.get_children(rc["InternalId"])
                assert len(ch) == 1 and str(ch[0]["Id"]) == str(fx.series1["Id"]), (
                    f"Chained SmartPlaylist expected only Series1, got {[c['Name'] for c in ch]}"
                )
                return f"chained Smart Playlist (Execute) 2 -> 1 ({fx.series1['Name']}), parent SyncCount +1"

            self.run_case("15_smart_playlist_chaining", t15)

            # Test 16: User-state Favorite filter (toggle on and off)
            live_fav_sp_id = str(uuid.uuid4())

            def t16():
                self.favorite_restore_needed = True
                fav_rules = compile_rules_tree(
                    make_group(
                        "All",
                        [
                            make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                            make_rule("Movie Name", "is", "string", val_string(fx.movie1["Name"])),
                            make_rule("Favorite", "is", "listValue", val_list("Favorite")),
                        ],
                    )
                )
                self.set_favorite(fx.movie1["Id"], True)
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=live_fav_sp_id,
                        name=f"{PREFIX}fav_live_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=fav_rules,
                        smart_type="Collection",
                        collection_mode="Item",
                        update_type="Live",
                    )
                )
                r_on = self.execute_and_wait(live_fav_sp_id)
                ch_on = self.get_children(r_on["InternalId"])
                assert len(ch_on) == 1 and str(ch_on[0]["Id"]) == str(fx.movie1["Id"]), (
                    f"Favorite=true expected Movie1, got {len(ch_on)}"
                )
                self.set_favorite(fx.movie1["Id"], False)
                r_off = self.execute_and_wait(live_fav_sp_id)
                ch_off = self.get_children(r_off["InternalId"])
                assert len(ch_off) == 0, f"Favorite=false expected 0, got {len(ch_off)}"
                return f"Favorite toggle 1 -> 0 verified on '{fx.movie1['Name']}'"

            self.run_case("16_user_data_favorite_filter", t16)

            # Test 16b: Date Added range and Last Period (Bazzu85 p.25 regression)
            def t16b():
                _, m1_full = self.client.request(f"/emby/Users/{fx.user_id_nodash}/Items/{fx.movie1['Id']}")
                dc = str(m1_full.get("DateCreated") or "")
                assert len(dc) >= 10, f"Movie1 missing DateCreated: {dc}"
                day_str = dc[:10]
                sp_dr = str(uuid.uuid4())
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_dr,
                        name=f"{PREFIX}date_rng_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=compile_rules_tree(
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                    make_rule("Movie Name", "is", "string", val_string(fx.movie1["Name"])),
                                    make_rule(
                                        "Date Added",
                                        "is in the range",
                                        "dateRange",
                                        val_date_range(f"{day_str}T23:55:00Z", f"{day_str}T00:05:00Z"),
                                    ),
                                ],
                            )
                        ),
                        update_type="Manual",
                    )
                )
                r_dr = self.execute_and_wait(sp_dr)
                ch_dr = self.get_children(r_dr["InternalId"])
                assert len(ch_dr) == 1 and str(ch_dr[0]["Id"]) == str(fx.movie1["Id"]), (
                    f"Date Added same-day range failed for {day_str}: got {len(ch_dr)}"
                )

                sp_lp = str(uuid.uuid4())
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_lp,
                        name=f"{PREFIX}last_period_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=compile_rules_tree(
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                    make_rule("Movie Name", "is", "string", val_string(fx.movie1["Name"])),
                                    make_rule("Date Added", "is in the last", "lastPeriod", val_last_period(240, "months")),
                                ],
                            )
                        ),
                        update_type="Manual",
                    )
                )
                r_lp = self.execute_and_wait(sp_lp)
                ch_lp = self.get_children(r_lp["InternalId"])
                assert len(ch_lp) == 1 and str(ch_lp[0]["Id"]) == str(fx.movie1["Id"]), (
                    f"Date Added is in the last 240 months missed Movie1"
                )
                return f"Date Added range ({day_str}) and lastPeriod (240 months) matched Movie1"

            self.run_case("16b_date_added_range_and_last_period", t16b)

            # Test 17: Live incremental sync (survival of all 4 + dynamic addition of newly favorited movie)
            if not self.skip_live:
                def t17():
                    existing_before = (
                        self.get_boxset_counts(self.verify_existing_boxsets)
                        if self.verify_existing_boxsets
                        else {}
                    )
                    tracked_ids = [
                        live_series_sp_id,
                        live_season_sp_id,
                        live_item_sp_id,
                        live_stale_pl_sp_id,
                        live_fav_sp_id,
                    ]
                    prev_syncs = {sid: int(self.get_info(sid).get("SyncCount") or 0) for sid in tracked_ids}

                    self.favorite_restore_needed = True
                    self.played_restore_needed = True
                    self.set_favorite(fx.movie1["Id"], True)
                    self.set_played(fx.movie2["Id"], not fx.movie2_orig_played)
                    self.set_played(fx.movie2["Id"], fx.movie2_orig_played)

                    # Exceeds Const.UpdatedItemsQueueConfig.AbsoluteDequeueTime (300s).
                    deadline = time.time() + 330
                    fired = False
                    while time.time() < deadline:
                        time.sleep(5)
                        if all(int(self.get_info(sid).get("SyncCount") or 0) > prev_syncs[sid] for sid in tracked_ids):
                            fired = True
                            break
                    assert fired, "Live AutoDequeueQueue did not advance all 5 tracked SmartPlaylists within 330s"

                    s_info = self.get_info(live_series_sp_id)
                    sn_info = self.get_info(live_season_sp_id)
                    it_info = self.get_info(live_item_sp_id)
                    pl_info = self.get_info(live_stale_pl_sp_id)
                    fav_info = self.get_info(live_fav_sp_id)

                    assert len(s_info.get("Items") or []) == 1, f"Live wiped Series col: {s_info.get('Status')}"
                    assert len(sn_info.get("Items") or []) == len(fx.series1_season_ids), (
                        f"Live wiped Season col: {sn_info.get('Status')}"
                    )
                    assert len(it_info.get("Items") or []) == fx.series1_episode_count, (
                        f"Live changed Item col: {it_info.get('Status')}"
                    )
                    assert len(pl_info.get("Items") or []) == fx.series1_episode_count, (
                        f"Live changed stale-mode Playlist: {pl_info.get('Status')}"
                    )
                    assert len(fav_info.get("Items") or []) == 1, (
                        f"Live failed to dynamically add Favorite Movie1: {fav_info.get('Status')}"
                    )

                    if existing_before:
                        existing_after = self.get_boxset_counts(self.verify_existing_boxsets)
                        for bname, bcnt in existing_before.items():
                            acnt = existing_after[bname]
                            assert abs(acnt - bcnt) <= 2, f"Live degraded existing BoxSet '{bname}': {bcnt} -> {acnt}"

                    return (
                        f"live fired (5/5): Series=1, Season={len(sn_info['Items'])}, "
                        f"Item={len(it_info['Items'])}, Playlist={len(pl_info['Items'])}, FavAdded=1"
                    )

                self.run_case("17_live_incremental_sync_survival_and_addition", t17)

        except Exception as exc:
            self.report.fatal_error = f"{type(exc).__name__}: {exc}"
        finally:
            self.cleanup()

        # Test 18: Verify zero leftover temporary items and restored user states
        if self.fx:
            def t18():
                assert not self.cleanup_warnings, f"Cleanup reported warnings: {self.cleanup_warnings}"
                if not self.emby48_delete_needs_user_token:
                    leftovers = []
                    for item_type in ("BoxSet", "Playlist"):
                        _, res = self.client.request(
                            f"/emby/Users/{self.fx.user_id_nodash}/Items?IncludeItemTypes={item_type}&Recursive=true"
                        )
                        for it in res.get("Items", []):
                            if str(it.get("Name", "")).startswith(PREFIX):
                                leftovers.append(f"{item_type}:{it['Name']}")
                    assert not leftovers, f"Leftover E2E items after cleanup: {leftovers}"

                _, m1_now = self.client.request(f"/emby/Users/{self.fx.user_id_nodash}/Items/{self.fx.movie1['Id']}")
                fav_now = bool((m1_now.get("UserData") or {}).get("IsFavorite"))
                assert fav_now == self.fx.movie1_orig_favorite, (
                    f"Movie1 IsFavorite not restored: {fav_now} != {self.fx.movie1_orig_favorite}"
                )

                _, m2_now = self.client.request(f"/emby/Users/{self.fx.user_id_nodash}/Items/{self.fx.movie2['Id']}")
                played_now = bool((m2_now.get("UserData") or {}).get("Played"))
                assert played_now == self.fx.movie2_orig_played, (
                    f"Movie2 Played not restored: {played_now} != {self.fx.movie2_orig_played}"
                )
                if self.emby48_delete_needs_user_token:
                    return (
                        "Emby 4.8 API-key DeleteItems requires --user-token; "
                        "all temporary rules disabled and removed, Favorite and Played states restored"
                    )
                return "0 leftover E2E items, Favorite and Played states restored"

            self.run_case("18_clean_teardown_verification", t18)

        return self.report


# ---------------------------------------------------------------------------
# CLI Entrypoint
# ---------------------------------------------------------------------------

def load_api_key(args: argparse.Namespace) -> str:
    if args.api_key:
        return args.api_key
    if args.api_key_file:
        text = Path(args.api_key_file).read_text(encoding="utf-8")
        m = re.search(r"^\s*(?:emby_)?api_key\s*:\s*['\"]?([^'\"\s#]+)", text, re.MULTILINE)
        if m:
            return m.group(1)
        return text.strip()
    env_key = os.environ.get("EMBY_API_KEY", "").strip()
    if env_key:
        return env_key
    raise SystemExit("Missing API key: pass --api-key, --api-key-file, or set EMBY_API_KEY")


def parse_target(raw: str, ssh_host: str | None) -> TargetSpec:
    # Format: label=http://host:port[|expected_version][|smartplaylists_dir]
    if "=" in raw:
        label, rest = raw.split("=", 1)
    else:
        label, rest = raw, raw
    parts = rest.split("|")
    url = parts[0]
    exp_ver = parts[1] if len(parts) > 1 and parts[1] else None
    sp_dir = parts[2] if len(parts) > 2 and parts[2] else None
    return TargetSpec(label=label, url=url, expected_version=exp_ver, ssh_host=ssh_host, smartplaylists_dir=sp_dir)


def print_summary(reports: list[TargetReport]) -> None:
    print("\n=== SmartPlaylist E2E Test Summary ===")
    for r in reports:
        status = "PASS" if (not r.fatal_error and r.failed_count == 0) else "FAIL"
        print(
            f"\n[{status}] {r.label} ({r.url}) — Emby {r.emby_version or '?'}, "
            f"Plugin {r.plugin_version or '?'} ({r.passed_count}/{len(r.cases)} passed)"
        )
        if r.fatal_error:
            print(f"  FATAL: {r.fatal_error}")
        for c in r.cases:
            mark = "PASS" if c.passed else "FAIL"
            info = c.detail if c.passed else c.error
            print(f"  [{mark}] {c.name} ({c.duration_ms}ms) — {info}")


def main() -> int:
    parser = argparse.ArgumentParser(description="End-to-end test suite for Emby.SmartPlaylist.Plugin")
    parser.add_argument(
        "--target",
        action="append",
        required=True,
        help="Target Emby spec: label=http://host:port[|expected_version][|smartplaylists_dir]. Repeatable.",
    )
    parser.add_argument("--api-key", default=None, help="Emby API key (prefer EMBY_API_KEY env var)")
    parser.add_argument("--api-key-file", default=None, help="Path to YAML/text file containing emby_api_key")
    parser.add_argument("--user-token", default=os.environ.get("EMBY_USER_TOKEN"), help="Optional Emby user token for HTTP DELETE")
    parser.add_argument("--user-id", default=None, help="Optional Emby UserId (defaults to first administrator)")
    parser.add_argument("--ssh-host", default=None, help="Optional SSH host for cleaning headless .json files")
    parser.add_argument("--skip-live", action="store_true", help="Skip the 2-minute Live AutoDequeueQueue test")
    parser.add_argument(
        "--verify-existing-boxset",
        action="append",
        default=[],
        help="Existing BoxSet name that must keep its count after Live sync (repeatable)",
    )
    parser.add_argument("--json-out", default=None, help="Optional file path to write JSON report")
    args = parser.parse_args()

    api_key = load_api_key(args)
    specs = [parse_target(t, args.ssh_host) for t in args.target]

    def _run(spec: TargetSpec) -> TargetReport:
        runner = SmartPlaylistE2ERunner(
            spec=spec,
            api_key=api_key,
            user_token=args.user_token,
            preferred_user_id=args.user_id,
            skip_live=args.skip_live,
            verify_existing_boxsets=args.verify_existing_boxset,
        )
        return runner.run_all()

    with ThreadPoolExecutor(max_workers=len(specs)) as pool:
        reports = list(pool.map(_run, specs))

    print_summary(reports)

    if args.json_out:
        payload = [
            {
                "label": r.label,
                "url": r.url,
                "emby_version": r.emby_version,
                "plugin_version": r.plugin_version,
                "passed": r.passed_count,
                "failed": r.failed_count,
                "fatal_error": r.fatal_error,
                "cases": [c.__dict__ for c in r.cases],
            }
            for r in reports
        ]
        Path(args.json_out).write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding="utf-8")

    any_failed = any(r.fatal_error or r.failed_count > 0 for r in reports)
    return 1 if any_failed else 0


if __name__ == "__main__":
    raise SystemExit(main())
