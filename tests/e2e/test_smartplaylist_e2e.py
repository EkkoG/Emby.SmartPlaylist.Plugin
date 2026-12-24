#!/usr/bin/env python3
"""End-to-end test suite for Emby.SmartPlaylist.Plugin.

Runs with the Python 3 standard library against one or more live Emby Server
instances (4.8, 4.9, 4.10, and 4.11 beta). Scans the full non-virtual library
from each target server to build exact ground-truth item sets, creates isolated
temporary rules prefixed with ``__e2e_sp_``, verifies exact-set filtering,
roll-up, ordering, limit, sort-job, scheduled refresh, chaining, user-state,
and Live sync behavior, and removes all temporary artifacts in ``finally``.
"""

from __future__ import annotations

import argparse
import html
import json
import os
import re
import shlex
import signal
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from collections import Counter, defaultdict
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field
from datetime import date, datetime, timedelta, timezone
from pathlib import Path
from typing import Any


PREFIX = "__e2e_sp_"
UNSAFE_JSV_CHARS = set(',{}"[]\r\n')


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


def val_date(iso_str: str) -> dict[str, Any]:
    # DateValueParser expects {kind:date,value:(.*)}
    return {"Kind": "date", "Value": iso_str}


def val_date_range(from_iso: str, to_iso: str) -> dict[str, Any]:
    # DateRangeValueParser expects {kind:dateRange,from:(.*),to:(.*)}
    return {"Kind": "dateRange", "From": from_iso, "To": to_iso}


def val_last_period(value: int, period_type: str) -> dict[str, Any]:
    # LastPeriodValueParser expects {kind:lastPeriod,value:(.*),periodType:(.*)}
    return {"Kind": "lastPeriod", "Value": value, "PeriodType": period_type}


def val_list(value: str) -> dict[str, Any]:
    # ListValueParser expects {kind:listValue,value:(.*)}
    return {"Kind": "listValue", "Value": value}


def val_annual_date_range(from_month: int, from_day: int, to_month: int, to_day: int) -> dict[str, Any]:
    return {
        "Kind": "annualDateRange",
        "FromMonth": from_month,
        "FromDay": from_day,
        "ToMonth": to_month,
        "ToDay": to_day,
    }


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
    group_options: dict[str, Any] | None = None,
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
        "GroupOptions": group_options
        or {
            "NextUpPerSeries": False,
            "SkipSpecialsInNextUp": True,
            "GroupBy": "None",
            "MaxItemsPerGroup": 0,
        },
    }
    if source is not None:
        dto["Source"] = source
    return dto


# ---------------------------------------------------------------------------
# HTTP Client and Full-Library Oracle Helpers
# ---------------------------------------------------------------------------

class EmbyClient:
    def __init__(self, base_url: str, api_key: str, user_token: str | None = None):
        self.base_url = base_url.rstrip("/")
        self.api_key = api_key
        self.user_token = user_token
        # Bypass system proxies for direct LAN and localhost access.
        self._opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))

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
        with self._opener.open(req, timeout=timeout) as resp:
            raw = resp.read()
            ct = resp.headers.get("Content-Type", "")
            if not raw:
                return resp.status, None
            if "json" in ct or raw.lstrip().startswith((b"{", b"[")):
                return resp.status, json.loads(raw.decode("utf-8"))
            return resp.status, raw

    def get_all_items(
        self,
        user_id_nodash: str,
        item_type: str,
        fields: str,
        page_size: int = 1000,
    ) -> list[dict[str, Any]]:
        items: list[dict[str, Any]] = []
        start = 0
        while True:
            _, res = self.request(
                f"/emby/Users/{user_id_nodash}/Items?IncludeItemTypes={item_type}"
                f"&Recursive=true&IsVirtualItem=false&Fields={fields}"
                f"&StartIndex={start}&Limit={page_size}",
                timeout=120,
            )
            batch = list(res.get("Items", []))
            items.extend(batch)
            total = int(res.get("TotalRecordCount", len(items)))
            if not batch or len(items) >= total:
                break
            start += len(batch)
        return items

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


def studio_names(item: dict[str, Any]) -> list[str]:
    out: list[str] = []
    for st in item.get("Studios") or []:
        if isinstance(st, dict) and st.get("Name"):
            out.append(str(st["Name"]))
        elif isinstance(st, str) and st:
            out.append(st)
    return out


def director_names(item: dict[str, Any]) -> list[str]:
    return [
        str(p["Name"])
        for p in (item.get("People") or [])
        if p.get("Type") == "Director" and p.get("Name")
    ]


def runtime_minutes(item: dict[str, Any]) -> int | None:
    ticks = item.get("RunTimeTicks")
    if ticks is None:
        return None
    # Matches C# (int)TimeSpan.FromTicks(ticks).TotalMinutes
    return int(int(ticks) // 600_000_000)


def stream_values(item: dict[str, Any], stream_type: str, field_name: str) -> set[str]:
    vals: set[str] = set()
    for st in item.get("MediaStreams") or []:
        if st.get("Type") == stream_type and st.get(field_name):
            vals.add(str(st[field_name]).lower())
    return vals


def parse_item_date_day(item: dict[str, Any]) -> date | None:
    dc = str(item.get("DateCreated") or "")
    if len(dc) < 10:
        return None
    try:
        return date.fromisoformat(dc[:10])
    except ValueError:
        return None


def parse_item_timestamp(item: dict[str, Any]) -> datetime:
    raw = str(item.get("DateCreated") or "").strip()
    if not raw:
        return datetime.min.replace(tzinfo=timezone.utc)
    normalized = raw[:-1] + "+00:00" if raw.endswith("Z") else raw
    # Truncate fractional seconds to 6 digits for Python < 3.11 compatibility.
    normalized = re.sub(r"(\.\d{6})\d+", r"\1", normalized)
    try:
        dt = datetime.fromisoformat(normalized)
        return dt if dt.tzinfo is not None else dt.replace(tzinfo=timezone.utc)
    except ValueError:
        return datetime.min.replace(tzinfo=timezone.utc)


def assert_exact_ids(label: str, actual: set[str], expected: set[str]) -> None:
    if actual != expected:
        missing = sorted(expected - actual)
        extra = sorted(actual - expected)
        raise AssertionError(
            f"{label}: exact-set mismatch (actual={len(actual)}, expected={len(expected)}, "
            f"missing={missing[:10]}, extra={extra[:10]})"
        )


def is_safe_name(name: str) -> bool:
    return bool(name) and len(name) >= 2 and name == name.strip() and not any(ch in UNSAFE_JSV_CHARS for ch in name)


@dataclass
class LibraryFixtures:
    user_id_nodash: str
    user_id_dash: str
    user_name: str
    all_movies: list[dict[str, Any]]
    all_episodes: list[dict[str, Any]]
    all_series_by_id: dict[str, dict[str, Any]]
    series_ids_with_episodes: set[str]
    series_episode_genres: dict[str, set[str]]
    series_episode_studios: dict[str, set[str]]
    series1: dict[str, Any]
    series1_orig_favorite: bool
    series1_episodes: list[dict[str, Any]]
    series1_episode_ids: set[str]
    series1_season_ids: list[str]
    series2: dict[str, Any]
    series2_episode_ids: set[str]
    movie1: dict[str, Any]
    movie1_orig_favorite: bool
    movie2: dict[str, Any]
    movie2_orig_played: bool
    series_genre: str
    movie_genre: str
    movie_studio: str
    series_studio: str
    movie_director: str
    total_movies: int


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

    # Fetch the full non-virtual Movie, Series, and Episode index for exact-set oracles.
    movie_fields = (
        "Genres,ProductionYear,DateCreated,CommunityRating,OfficialRating,"
        "RunTimeTicks,Path,Studios,Tags,People,ProviderIds,MediaStreams,UserData"
    )
    all_movies = client.get_all_items(uid_nodash, "Movie", movie_fields, page_size=500)
    all_series = client.get_all_items(
        uid_nodash,
        "Series",
        "Genres,ProductionYear,Studios,Tags,UserData",
        page_size=500,
    )
    all_episodes = client.get_all_items(
        uid_nodash,
        "Episode",
        "SeriesId,SeriesName,SeasonId,ParentIndexNumber,IndexNumber,PremiereDate,Genres,Studios,UserData",
        page_size=2000,
    )

    all_series_by_id = {str(s["Id"]): s for s in all_series}
    eps_by_series_id: dict[str, list[dict[str, Any]]] = defaultdict(list)
    series_ep_genres: dict[str, set[str]] = defaultdict(set)
    series_ep_studios: dict[str, set[str]] = defaultdict(set)
    for ep in all_episodes:
        sid = str(ep.get("SeriesId") or "")
        if not sid:
            continue
        eps_by_series_id[sid].append(ep)
        for g in ep.get("Genres") or []:
            series_ep_genres[sid].add(str(g))
        for st in studio_names(ep):
            series_ep_studios[sid].add(st)

    series_ids_with_episodes = {sid for sid in eps_by_series_id if sid in all_series_by_id}
    series_name_counts = Counter(str(s.get("Name", "")).lower() for s in all_series)

    series_candidates: list[tuple[dict[str, Any], list[dict[str, Any]], list[str]]] = []
    for s in all_series:
        sid = str(s["Id"])
        sname = s.get("Name", "")
        if series_name_counts[sname.lower()] != 1 or not is_safe_name(sname):
            continue
        eps = eps_by_series_id.get(sid, [])
        if not (2 <= len(eps) <= 40):
            continue
        # Ensure episodes do not span merged series IDs under the same name.
        season_ids = sorted({str(e["SeasonId"]) for e in eps if e.get("SeasonId")})
        if season_ids:
            series_candidates.append((s, eps, season_ids))

    series_candidates.sort(
        key=lambda tup: (
            1 if not (tup[0].get("UserData") or {}).get("IsFavorite") else 0,
            1 if tup[0].get("Genres") else 0,
            1 if studio_names(tup[0]) else 0,
            1 if len(tup[2]) >= 2 else 0,
            -abs(len(tup[1]) - 10),
        ),
        reverse=True,
    )
    assert len(series_candidates) >= 2, (
        f"Need at least 2 unique series with 2..40 episodes, found {len(series_candidates)}"
    )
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

    series_studio = ""
    for sid in series_ids_with_episodes:
        s_obj = all_series_by_id[sid]
        for st in studio_names(s_obj):
            if is_safe_name(st):
                series_studio = st
                break
        if series_studio:
            break

    movie_name_counts = Counter(str(m.get("Name", "")).lower() for m in all_movies)
    movies = [
        m
        for m in all_movies
        if m.get("ProductionYear")
        and movie_name_counts[str(m.get("Name", "")).lower()] == 1
        and is_safe_name(m.get("Name", ""))
    ]
    movies_with_genre = [m for m in movies if any(is_safe_name(g) for g in (m.get("Genres") or []))]
    pool = movies_with_genre if len(movies_with_genre) >= 2 else movies
    assert len(pool) >= 2, f"Need at least 2 unique movies with ProductionYear, found {len(pool)}"

    # Prefer a non-favorite movie with rich metadata for movie1, and an unplayed movie for movie2.
    m1_sorted = sorted(
        pool,
        key=lambda m: (
            1 if not (m.get("UserData") or {}).get("IsFavorite") else 0,
            1 if (m.get("ProviderIds") or {}).get("Tmdb") else 0,
            1 if m.get("Path") else 0,
            1 if studio_names(m) else 0,
        ),
        reverse=True,
    )
    m1 = m1_sorted[0]
    m2_pool = [m for m in pool if m["Id"] != m1["Id"] and m["Name"] != m1["Name"]]
    assert m2_pool, "Could not select a second distinct movie"
    m2_pool.sort(key=lambda m: (1 if not (m.get("UserData") or {}).get("Played") else 0), reverse=True)
    m2 = m2_pool[0]

    movie_genre = next((g for g in (m1.get("Genres") or []) if is_safe_name(g)), "")
    if not movie_genre:
        movie_genre = next((g for g in (m2.get("Genres") or []) if is_safe_name(g)), "")

    movie_studio = next((st for st in studio_names(m1) if is_safe_name(st)), "")
    if not movie_studio:
        for mv in all_movies:
            st = next((x for x in studio_names(mv) if is_safe_name(x)), "")
            if st:
                movie_studio = st
                break

    movie_director = next((d for d in director_names(m1) if is_safe_name(d)), "")
    if not movie_director:
        for mv in all_movies:
            d = next((x for x in director_names(mv) if is_safe_name(x)), "")
            if d:
                movie_director = d
                break

    return LibraryFixtures(
        user_id_nodash=uid_nodash,
        user_id_dash=uid_dash,
        user_name=chosen.get("Name", uid_nodash),
        all_movies=all_movies,
        all_episodes=all_episodes,
        all_series_by_id=all_series_by_id,
        series_ids_with_episodes=series_ids_with_episodes,
        series_episode_genres=dict(series_ep_genres),
        series_episode_studios=dict(series_ep_studios),
        series1=s1,
        series1_orig_favorite=bool((s1.get("UserData") or {}).get("IsFavorite")),
        series1_episodes=s1_eps,
        series1_episode_ids={str(e["Id"]) for e in s1_eps},
        series1_season_ids=s1_seasons,
        series2=s2,
        series2_episode_ids={str(e["Id"]) for e in s2_eps},
        movie1=m1,
        movie1_orig_favorite=bool((m1.get("UserData") or {}).get("IsFavorite")),
        movie2=m2,
        movie2_orig_played=bool((m2.get("UserData") or {}).get("Played")),
        series_genre=series_genre,
        movie_genre=movie_genre,
        movie_studio=movie_studio,
        series_studio=series_studio,
        movie_director=movie_director,
        total_movies=len(all_movies),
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
        self.series_favorite_restore_needed = False
        self.played_restore_needed = False
        self.tags_to_remove: list[tuple[str, str]] = []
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
            if cur_status.startswith("Error") and cur_status != prev_status:
                raise AssertionError(f"SmartPlaylist {sp_id} execution failed: {cur_status}")
        raise AssertionError(
            f"SmartPlaylist {sp_id} did not advance SyncCount (stuck at {prev_sync}, status={cur.get('Status')})"
        )

    def create_and_run_manual(
        self,
        suffix: str,
        rules_tree: list[dict[str, Any]],
        *,
        smart_type: str = "Collection",
        collection_mode: str = "Item",
        limit: dict[str, Any] | None = None,
        new_item_order: dict[str, Any] | None = None,
        source_type: str = "Media Items",
        source: dict[str, Any] | None = None,
        timeout: int = 45,
    ) -> tuple[str, dict[str, Any], list[dict[str, Any]]]:
        assert self.fx is not None
        sp_id = str(uuid.uuid4())
        self.save_sp(
            build_smartplaylist_dto(
                sp_id=sp_id,
                name=f"{PREFIX}{suffix}_{self.run_tag}",
                user_id_nodash=self.fx.user_id_nodash,
                rules_tree=rules_tree,
                smart_type=smart_type,
                collection_mode=collection_mode,
                update_type="Manual",
                limit=limit,
                new_item_order=new_item_order,
                source_type=source_type,
                source=source,
            )
        )
        res = self.execute_and_wait(sp_id, timeout=timeout)
        iid = int(res.get("InternalId") or 0)
        ch = self.get_children(iid) if iid > 0 else []
        return sp_id, res, ch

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
                f"&Fields={fields}&StartIndex={start}&Limit={page_size}",
                timeout=90,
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

    def add_tag(self, item_id: str, tag_name: str) -> None:
        # Record rollback tracking before mutation so timed-out requests still clean up.
        self.tags_to_remove.append((item_id, tag_name))
        self.client.request(
            f"/emby/Items/{item_id}/Tags/Add",
            method="POST",
            body={"Tags": [{"Name": tag_name}]},
        )

    def remove_tag(self, item_id: str, tag_name: str) -> None:
        self.client.request(
            f"/emby/Items/{item_id}/Tags/Delete",
            method="POST",
            body={"Tags": [{"Name": tag_name}]},
        )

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
        if getattr(self, "_cleanup_done", False):
            return
        self._cleanup_done = True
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

        # 2. Restore mutated user data and temporary item tags.
        if self.fx and self.favorite_restore_needed:
            try:
                self.set_favorite(self.fx.movie1["Id"], self.fx.movie1_orig_favorite)
            except Exception as exc:
                self.cleanup_warnings.append(f"restore movie1 favorite: {exc}")

        if self.fx and self.series_favorite_restore_needed:
            try:
                self.set_favorite(self.fx.series1["Id"], self.fx.series1_orig_favorite)
            except Exception as exc:
                self.cleanup_warnings.append(f"restore series1 favorite: {exc}")

        if self.fx and self.played_restore_needed:
            try:
                self.set_played(self.fx.movie2["Id"], self.fx.movie2_orig_played)
            except Exception as exc:
                self.cleanup_warnings.append(f"restore movie2 played: {exc}")

        for item_id, tag_name in reversed(self.tags_to_remove):
            try:
                self.remove_tag(item_id, tag_name)
            except Exception as exc:
                self.cleanup_warnings.append(f"remove tag {tag_name} on {item_id}: {exc}")

        # 3. Call plugin DELETE API to evict cache + delete folder (works with either user token or admin API key).
        use_utok_delete = bool(self.client.user_token)
        for sp_id in list(self.created_sp_dtos.keys()):
            try:
                self.client.request(
                    f"/emby/smartplaylist/{sp_id}/false",
                    method="DELETE",
                    use_user_token=use_utok_delete,
                    timeout=90,
                )
            except urllib.error.HTTPError as exc:
                if exc.code != 404:
                    self.cleanup_warnings.append(f"delete api {sp_id}: {exc}")
            except Exception as exc:
                self.cleanup_warnings.append(f"delete api {sp_id}: {exc}")

        # 4. Sweep any remaining BoxSets or Playlists created by THIS run_tag across all touched users.
        touched_users_nodash: set[str] = set()
        if self.fx:
            touched_users_nodash.add(self.fx.user_id_nodash)
        for dto in self.created_sp_dtos.values():
            uid = str(dto.get("UserId") or "").replace("-", "")
            if uid:
                touched_users_nodash.add(uid)

        for owner_uid in sorted(touched_users_nodash):
            for item_type in ("BoxSet", "Playlist"):
                try:
                    _, res = self.client.request(
                        f"/emby/Users/{owner_uid}/Items?IncludeItemTypes={item_type}&Recursive=true"
                    )
                    for it in res.get("Items", []):
                        name = str(it.get("Name", ""))
                        if name.startswith(PREFIX) and self.run_tag in name:
                            self.created_emby_item_ids.add(str(it["Id"]))
                except Exception:
                    pass

        if self.created_emby_item_ids:
            sorted_ids = sorted(self.created_emby_item_ids)
            use_utok = bool(self.client.user_token)
            batch_failed = False
            try:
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
                    self.emby48_delete_needs_user_token = True
                else:
                    batch_failed = True
            except Exception:
                batch_failed = True

            if batch_failed:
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

        # 5. Remove disk files for headless API-key runs when smartplaylists_dir is given (per owner user dir).
        if self.fx and self.spec.smartplaylists_dir and self.created_sp_dtos:
            base_sp_dir = self.spec.smartplaylists_dir.rstrip("/")
            target_paths: list[str] = []
            for sid, dto in self.created_sp_dtos.items():
                raw_uid = str(dto.get("UserId") or self.fx.user_id_nodash).replace("-", "")
                try:
                    owner_dash = str(uuid.UUID(raw_uid))
                except ValueError:
                    owner_dash = self.fx.user_id_dash
                for ext in ("json", "log", "failed"):
                    target_paths.append(f"{base_sp_dir}/{owner_dash}/{sid}.{ext}")

            if self.spec.ssh_host:
                quoted = " ".join(shlex.quote(p) for p in target_paths)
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
                for p_str in target_paths:
                    p = Path(p_str)
                    try:
                        if p.exists():
                            p.unlink(missing_ok=True)
                    except OSError as exc:
                            self.cleanup_warnings.append(f"unlink {p}: {exc}")

    # --- Test Suite ---

    def run_all(self) -> TargetReport:
        temp_tag_name = f"{PREFIX}tag_{self.run_tag}"
        try:
            sys_info = self.client.wait_ready()
            self.report.emby_version = str(sys_info.get("Version", ""))

            # Test 01: Plugin load state and embedded AMD JS/HTML resources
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
                assert js_bytes.lstrip().startswith(b"define("), (
                    "Embedded JS must export an AMD module (define(...)) for Emby 4.9/4.10/4.11 viewmanager.js"
                )
                for marker in (b"__smartPlaylistRoots", b"viewshow", b"viewhide", b"viewdestroy", b"destroy"):
                    assert marker in js_bytes, f"Embedded JS missing controller symbol {marker!r}"
                assert b".prototype.onResume" not in js_bytes and b".prototype.onPause" not in js_bytes, (
                    "Embedded JS must not define prototype.onResume/onPause so Emby 4.9+ mixes in BaseView"
                )
                html_st, html_bytes = self.client.request(f"/web/configurationpage?name=smartplaylist.{ver}.html")
                assert html_st == 200 and f"smartplaylist.{ver}.js".encode("utf-8") in html_bytes, (
                    "Embedded HTML missing matching data-controller JS reference"
                )
                assert b"<<div" not in html_bytes, "Embedded HTML contains malformed <<div markup"
                return f"Emby {self.report.emby_version}, plugin {ver}, AMD js={len(js_bytes)}B"

            self.run_case("01_plugin_and_embedded_ui", t01)

            # Test 01b: Unauthenticated API security guard (all routes must return HTTP 401 and keep Emby healthy)
            def t01b():
                probes = [
                    ("POST", "/emby/smartplaylist/info/not-a-guid"),
                    ("GET", "/emby/smartplaylist/info/00000000-0000-0000-0000-000000000000"),
                    ("POST", "/emby/smartplaylist/sort"),
                    ("POST", "/emby/smartplaylist/preview"),
                    ("POST", "/emby/smartplaylist/distribute"),
                    ("GET", "/emby/smartplaylist/export/YWJj"),
                    ("GET", "/emby/smartplaylist/log/..%2Ftest"),
                ]
                for method, path in probes:
                    url = f"{self.client.base_url}{path}"
                    data = b"{}" if method == "POST" else None
                    headers = {"Content-Type": "application/json"} if method == "POST" else {}
                    req = urllib.request.Request(url, data=data, headers=headers, method=method)
                    try:
                        self.client._opener.open(req, timeout=10)
                        raise AssertionError(f"Unauthenticated {method} {path} unexpectedly succeeded")
                    except urllib.error.HTTPError as exc:
                        assert exc.code == 401, f"Unauthenticated {method} {path} returned HTTP {exc.code}, expected 401"
                st, _ = self.client.request("/emby/System/Info", timeout=10)
                assert st == 200, "Emby unhealthy after unauthenticated probes"
                return f"{len(probes)}/{len(probes)} unauthenticated probes rejected with HTTP 401"

            self.run_case("01b_unauthenticated_api_security_guard", t01b)

            self.fx = discover_fixtures(self.client, self.preferred_user_id)
            fx = self.fx

            # Test 02: Explain rules API (also exercises Emby 4.8-4.11 Getter stream/codec ABI)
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
                return "WHERE tree + 4 stream/codec Getter ABI checks passed"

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
            live_scoped_chain_sp_id = str(uuid.uuid4())
            live_fav_sp_id = str(uuid.uuid4())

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
                assert_exact_ids("CollectionMode=Series", {str(c["Id"]) for c in children}, {str(fx.series1["Id"])})
                assert len(r2.get("Items") or []) == 1, f"Info API Items should be 1 Series, got {len(r2.get('Items') or [])}"
                assert "Removed: 0 Added: 0" in str(r2.get("Status")), f"2nd run not idempotent: {r2.get('Status')}"
                return f"Series={fx.series1['Name']}, run1={r1['Status']}, run2={r2['Status']}"

            self.run_case("03_collection_mode_series_and_idempotency", t03)

            # Test 04: CollectionMode=Season exact-set check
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
                assert_exact_ids("CollectionMode=Season", {str(c["Id"]) for c in children}, set(fx.series1_season_ids))
                assert "Removed: 0 Added: 0" in str(r2.get("Status")), f"2nd run not idempotent: {r2.get('Status')}"
                return f"seasons={len(children)} exact IDs, status={r2['Status']}"

            self.run_case("04_collection_mode_season", t04)

            # Test 05: CollectionMode=Item (Episodes) exact-set check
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
                assert_exact_ids("CollectionMode=Item", {str(c["Id"]) for c in children}, fx.series1_episode_ids)
                assert "Removed: 0 Added: 0" in str(r2.get("Status")), f"2nd run not idempotent: {r2.get('Status')}"
                return f"episodes={len(children)} exact IDs, status={r2['Status']}"

            self.run_case("05_collection_mode_item_episodes", t05)

            # Test 06: In-place CollectionMode switch Item -> Season -> Series -> Item
            def t06():
                sp_id = str(uuid.uuid4())
                name = f"{PREFIX}col_switch_{self.run_tag}"
                transitions = [
                    ("Item", ["Episode"], fx.series1_episode_ids),
                    ("Season", ["Season"], set(fx.series1_season_ids)),
                    ("Series", ["Series"], {str(fx.series1["Id"])}),
                    ("Item", ["Episode"], fx.series1_episode_ids),
                ]
                orig_internal = 0
                cur_sync = 0
                for mode, exp_types, exp_ids in transitions:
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
                    assert got_types == exp_types, f"Mode={mode}: expected types {exp_types}, got {got_types}"
                    assert_exact_ids(f"Mode={mode}", {str(c["Id"]) for c in ch}, exp_ids)
                return f"in-place BoxSet {orig_internal}: Item->Season->Series->Item exact IDs"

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
                assert len(ch3) == len(fx.series1_episode_ids), (
                    f"Expected {len(fx.series1_episode_ids)} episodes (0 dupes), got {len(ch3)}"
                )
                assert_exact_ids("Stale Playlist S1", {str(c["Id"]) for c in ch3}, fx.series1_episode_ids)
                assert "Removed: 0 Added: 0" in str(r2.get("Status")) and "Removed: 0 Added: 0" in str(r3.get("Status")), (
                    f"Stale-mode playlist not idempotent: r2={r2.get('Status')}, r3={r3.get('Status')}"
                )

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
                assert_exact_ids("Stale Playlist S2", {str(c["Id"]) for c in ch_sw}, fx.series2_episode_ids)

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
                assert_exact_ids("Stale Playlist S1 restore", {str(c["Id"]) for c in ch_back}, fx.series1_episode_ids)
                return f"3x idempotent ({len(fx.series1_episode_ids)} eps) + rule switch ({len(fx.series2_episode_ids)} eps)"

            self.run_case("07_playlist_stale_collection_mode_regression", t07)

            # Test 08: Movie Year exact-set oracle (is, is in the range, is greater than, is less than)
            def t08():
                years = sorted({int(m["ProductionYear"]) for m in fx.all_movies if m.get("ProductionYear")})
                y = int(fx.movie1["ProductionYear"])
                pivot = years[len(years) // 2]

                # Year is y
                exp_eq = {str(m["Id"]) for m in fx.all_movies if m.get("ProductionYear") == y}
                _, _, ch_eq = self.create_and_run_manual(
                    "year_is",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Year", "is", "number", val_number(y)),
                            ],
                        )
                    ),
                )
                assert_exact_ids(f"Year=={y}", {str(c["Id"]) for c in ch_eq}, exp_eq)

                # Year is in the range [y-1, y]
                exp_rng = {
                    str(m["Id"])
                    for m in fx.all_movies
                    if m.get("ProductionYear") is not None and (y - 1) <= int(m["ProductionYear"]) <= y
                }
                _, _, ch_rng = self.create_and_run_manual(
                    "year_rng",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Year", "is in the range", "numberRange", val_number_range(y - 1, y)),
                            ],
                        )
                    ),
                )
                assert_exact_ids(f"Year in [{y-1},{y}]", {str(c["Id"]) for c in ch_rng}, exp_rng)

                # Year is greater than pivot
                exp_gt = {
                    str(m["Id"])
                    for m in fx.all_movies
                    if m.get("ProductionYear") is not None and int(m["ProductionYear"]) > pivot
                }
                _, _, ch_gt = self.create_and_run_manual(
                    "year_gt",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Year", "is greater than", "number", val_number(pivot)),
                            ],
                        )
                    ),
                )
                assert_exact_ids(f"Year>{pivot}", {str(c["Id"]) for c in ch_gt}, exp_gt)

                # Year is less than pivot
                exp_lt = {
                    str(m["Id"])
                    for m in fx.all_movies
                    if m.get("ProductionYear") is not None and int(m["ProductionYear"]) < pivot
                }
                _, _, ch_lt = self.create_and_run_manual(
                    "year_lt",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Year", "is less than", "number", val_number(pivot)),
                            ],
                        )
                    ),
                )
                assert_exact_ids(f"Year<{pivot}", {str(c["Id"]) for c in ch_lt}, exp_lt)

                return (
                    f"exact sets: =={y} ({len(exp_eq)}), [{y-1}..{y}] ({len(exp_rng)}), "
                    f">{pivot} ({len(exp_gt)}), <{pivot} ({len(exp_lt)})"
                )

            self.run_case("08_movie_year_exact_range_and_comparisons_oracle", t08)

            # Test 09: String and regex operators exact-set oracle
            def t09():
                m1_name = fx.movie1["Name"]
                prefix = m1_name[:2]
                suffix = m1_name[-2:]
                substr = m1_name[1:-1] if len(m1_name) >= 4 else m1_name[:2]

                # Movie Name is
                exp_exact = {str(m["Id"]) for m in fx.all_movies if str(m.get("Name", "")).lower() == m1_name.lower()}
                _, _, ch_exact = self.create_and_run_manual(
                    "str_exact",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Movie Name", "is", "string", val_string(m1_name)),
                            ],
                        )
                    ),
                )
                assert_exact_ids("Movie Name is", {str(c["Id"]) for c in ch_exact}, exp_exact)

                # Name starts with
                exp_sw = {str(m["Id"]) for m in fx.all_movies if str(m.get("Name", "")).lower().startswith(prefix.lower())}
                _, _, ch_sw = self.create_and_run_manual(
                    "str_sw",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Name", "starts with", "string", val_string(prefix)),
                            ],
                        )
                    ),
                )
                assert_exact_ids(f"Name starts with '{prefix}'", {str(c["Id"]) for c in ch_sw}, exp_sw)

                # Name ends with
                exp_ew = {str(m["Id"]) for m in fx.all_movies if str(m.get("Name", "")).lower().endswith(suffix.lower())}
                _, _, ch_ew = self.create_and_run_manual(
                    "str_ew",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Name", "ends with", "string", val_string(suffix)),
                            ],
                        )
                    ),
                )
                assert_exact_ids(f"Name ends with '{suffix}'", {str(c["Id"]) for c in ch_ew}, exp_ew)

                # Name contains
                exp_ct = {str(m["Id"]) for m in fx.all_movies if substr.lower() in str(m.get("Name", "")).lower()}
                _, _, ch_ct = self.create_and_run_manual(
                    "str_ct",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Name", "contains", "string", val_string(substr)),
                            ],
                        )
                    ),
                )
                assert_exact_ids(f"Name contains '{substr}'", {str(c["Id"]) for c in ch_ct}, exp_ct)

                # Regex match and regex no match (scoped to {movie1, movie2})
                pat = f"^{re.escape(m1_name)}$"
                _, _, ch_rx = self.create_and_run_manual(
                    "str_rx",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Name", "regular expression (match)", "regex", val_regex(pat, False)),
                            ],
                        )
                    ),
                )
                assert_exact_ids("Name regex match", {str(c["Id"]) for c in ch_rx}, exp_exact)

                _, _, ch_rx_no = self.create_and_run_manual(
                    "str_rx_no",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_group(
                                    "Any",
                                    [
                                        make_rule("Movie Name", "is", "string", val_string(m1_name)),
                                        make_rule("Movie Name", "is", "string", val_string(fx.movie2["Name"])),
                                    ],
                                ),
                                make_rule("Name", "regular expression (no match)", "regex", val_regex(pat, False)),
                            ],
                        )
                    ),
                )
                assert_exact_ids("Name regex no match", {str(c["Id"]) for c in ch_rx_no}, {str(fx.movie2["Id"])})

                # Does not contain (scoped to {movie1, movie2})
                _, _, ch_dnc = self.create_and_run_manual(
                    "str_dnc",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_group(
                                    "Any",
                                    [
                                        make_rule("Movie Name", "is", "string", val_string(m1_name)),
                                        make_rule("Movie Name", "is", "string", val_string(fx.movie2["Name"])),
                                    ],
                                ),
                                make_rule("Name", "does not contain", "string", val_string(m1_name)),
                            ],
                        )
                    ),
                )
                exp_dnc = {
                    str(m["Id"])
                    for m in (fx.movie1, fx.movie2)
                    if m1_name.lower() not in str(m.get("Name", "")).lower()
                }
                assert_exact_ids("Name does not contain", {str(c["Id"]) for c in ch_dnc}, exp_dnc)

                return (
                    f"exact={len(exp_exact)}, startsWith={len(exp_sw)}, endsWith={len(exp_ew)}, "
                    f"contains={len(exp_ct)}, doesNotContain={len(exp_dnc)}, regexMatch={len(exp_exact)}, regexNoMatch=1"
                )

            self.run_case("09_string_and_regex_operators_oracle", t09)

            # Test 10: Genre (is / is not) on Movies and Genre (Tree Crawl) on TV Series
            def t10():
                details = []
                assert fx.series_genre or fx.movie_genre, "Library has no safe genre metadata to verify"
                if fx.movie_genre:
                    mg = fx.movie_genre.lower()
                    exp_is = {
                        str(m["Id"])
                        for m in fx.all_movies
                        if any(str(g).lower() == mg for g in (m.get("Genres") or []))
                    }
                    _, _, ch_is = self.create_and_run_manual(
                        "genre_mv_is",
                        compile_rules_tree(
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                    make_rule("Genre", "is", "string", val_string(fx.movie_genre)),
                                ],
                            )
                        ),
                    )
                    assert_exact_ids(f"Movie Genre is '{fx.movie_genre}'", {str(c["Id"]) for c in ch_is}, exp_is)

                    # Genre is not must return the exact complement of Genre is across all movies.
                    exp_is_not = {str(m["Id"]) for m in fx.all_movies} - exp_is
                    _, _, ch_not = self.create_and_run_manual(
                        "genre_mv_not",
                        compile_rules_tree(
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                    make_rule("Genre", "is not", "string", val_string(fx.movie_genre)),
                                ],
                            )
                        ),
                    )
                    assert_exact_ids(f"Movie Genre is not '{fx.movie_genre}'", {str(c["Id"]) for c in ch_not}, exp_is_not)
                    details.append(f"movie_genre({fx.movie_genre}): is={len(exp_is)}, isNot={len(exp_is_not)}")

                if fx.series_genre:
                    sg = fx.series_genre.lower()
                    exp_tv = set()
                    for sid in fx.series_ids_with_episodes:
                        s_genres = set(fx.all_series_by_id[sid].get("Genres") or []) | fx.series_episode_genres.get(sid, set())
                        if any(sg in str(g).lower() for g in s_genres):
                            exp_tv.add(sid)
                    _, _, ch_tv = self.create_and_run_manual(
                        "genre_tv",
                        compile_rules_tree(
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Episode")),
                                    make_rule("Genre (Tree Crawl)", "contains", "string", val_string(fx.series_genre)),
                                ],
                            )
                        ),
                        collection_mode="Series",
                    )
                    assert_exact_ids(f"TV Genre (Tree Crawl) '{fx.series_genre}'", {str(c["Id"]) for c in ch_tv}, exp_tv)
                    details.append(f"tv_genre_crawl({fx.series_genre})={len(exp_tv)}")
                return ", ".join(details)

            self.run_case("10_genre_and_genre_tree_crawl_oracle", t10)

            # Test 11: Tag on Movie and Tag (Tree Crawl) on TV Series + Episodes
            def t11():
                self.add_tag(str(fx.movie1["Id"]), temp_tag_name)
                self.add_tag(str(fx.series1["Id"]), temp_tag_name)

                _, _, ch_mv = self.create_and_run_manual(
                    "tag_mv",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Tag", "is", "string", val_string(temp_tag_name)),
                            ],
                        )
                    ),
                )
                assert_exact_ids("Movie Tag is", {str(c["Id"]) for c in ch_mv}, {str(fx.movie1["Id"])})

                _, _, ch_tv_s = self.create_and_run_manual(
                    "tag_tv_s",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Episode")),
                                make_rule("Tag (Tree Crawl)", "is", "string", val_string(temp_tag_name)),
                            ],
                        )
                    ),
                    collection_mode="Series",
                )
                assert_exact_ids("TV Tag (Tree Crawl) Series", {str(c["Id"]) for c in ch_tv_s}, {str(fx.series1["Id"])})

                _, _, ch_tv_ep = self.create_and_run_manual(
                    "tag_tv_ep",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Episode")),
                                make_rule("Tag (Tree Crawl)", "is", "string", val_string(temp_tag_name)),
                            ],
                        )
                    ),
                    collection_mode="Item",
                )
                assert_exact_ids("TV Tag (Tree Crawl) Item", {str(c["Id"]) for c in ch_tv_ep}, fx.series1_episode_ids)
                return f"tag '{temp_tag_name}': movie=1, series=1, crawled_episodes={len(ch_tv_ep)}"

            self.run_case("11_tag_and_tag_tree_crawl_oracle", t11)

            # Test 12: Studio on Movie and Studio (Tree Crawl) on TV Series
            def t12():
                details = []
                assert fx.movie_studio or fx.series_studio, "Library has no safe studio metadata"
                if fx.movie_studio:
                    ms = fx.movie_studio.lower()
                    exp_ms = {
                        str(m["Id"])
                        for m in fx.all_movies
                        if any(st.lower() == ms for st in studio_names(m))
                    }
                    _, _, ch_ms = self.create_and_run_manual(
                        "studio_mv",
                        compile_rules_tree(
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                    make_rule("Studio", "is", "string", val_string(fx.movie_studio)),
                                ],
                            )
                        ),
                    )
                    assert_exact_ids(f"Movie Studio '{fx.movie_studio}'", {str(c["Id"]) for c in ch_ms}, exp_ms)
                    details.append(f"movie_studio({fx.movie_studio})={len(exp_ms)}")

                if fx.series_studio:
                    ss = fx.series_studio.lower()
                    exp_ss = set()
                    for sid in fx.series_ids_with_episodes:
                        st_all = set(studio_names(fx.all_series_by_id[sid])) | fx.series_episode_studios.get(sid, set())
                        if any(st.lower() == ss for st in st_all):
                            exp_ss.add(sid)
                    _, _, ch_ss = self.create_and_run_manual(
                        "studio_tv",
                        compile_rules_tree(
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Episode")),
                                    make_rule("Studio (Tree Crawl)", "is", "string", val_string(fx.series_studio)),
                                ],
                            )
                        ),
                        collection_mode="Series",
                    )
                    assert_exact_ids(f"TV Studio (Tree Crawl) '{fx.series_studio}'", {str(c["Id"]) for c in ch_ss}, exp_ss)
                    details.append(f"tv_studio_crawl({fx.series_studio})={len(exp_ss)}")
                return ", ".join(details)

            self.run_case("12_studio_and_studio_tree_crawl_oracle", t12)

            # Test 13: Nested RuleGroups (All+Any and Any+All) exact-set oracle
            nested_col_sp_id = str(uuid.uuid4())

            def t13():
                rules_all_any = compile_rules_tree(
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
                        rules_tree=rules_all_any,
                        smart_type="Collection",
                        collection_mode="Series",
                        update_type="Manual",
                    )
                )
                res_aa = self.execute_and_wait(nested_col_sp_id)
                ch_aa = self.get_children(res_aa["InternalId"])
                assert_exact_ids(
                    "Nested All+Any",
                    {str(c["Id"]) for c in ch_aa},
                    {str(fx.series1["Id"]), str(fx.series2["Id"])},
                )

                rules_any_all = compile_rules_tree(
                    make_group(
                        "Any",
                        [
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                    make_rule("Movie Name", "is", "string", val_string(fx.movie1["Name"])),
                                ],
                            ),
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                    make_rule("Movie Name", "is", "string", val_string(fx.movie2["Name"])),
                                ],
                            ),
                        ],
                    )
                )
                _, _, ch_ya = self.create_and_run_manual("nested_any_all", rules_any_all)
                assert_exact_ids(
                    "Nested Any+All",
                    {str(c["Id"]) for c in ch_ya},
                    {str(fx.movie1["Id"]), str(fx.movie2["Id"])},
                )
                return "All+Any (2 series) and Any+All (2 movies) exact IDs verified"

            self.run_case("13_nested_rule_groups_oracle", t13)

            # Test 14: Shrink existing Collection (1 -> 0) and Playlist (N -> 0)
            def t14():
                empty_rules = compile_rules_tree(
                    make_group(
                        "All",
                        [
                            make_rule("Media Type", "is", "listMapValue", val_list_map("Episode")),
                            make_rule("Series", "is", "string", val_string("__nonexistent_e2e_series_99999__")),
                        ],
                    )
                )
                # Collection 1 -> 0
                sp_col = str(uuid.uuid4())
                col_name = f"{PREFIX}shrink_col_{self.run_tag}"
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_col,
                        name=col_name,
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=s1_ep_rules,
                        smart_type="Collection",
                        collection_mode="Series",
                        update_type="Manual",
                    )
                )
                r1 = self.execute_and_wait(sp_col)
                assert len(self.get_children(r1["InternalId"])) == 1
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_col,
                        name=col_name,
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=empty_rules,
                        smart_type="Collection",
                        collection_mode="Series",
                        update_type="Manual",
                        internal_id=int(r1["InternalId"]),
                        sync_count=int(r1["SyncCount"]),
                    )
                )
                r2 = self.execute_and_wait(sp_col)
                assert len(self.get_children(r2["InternalId"])) == 0, "Collection did not shrink to 0"

                # Playlist N -> 0
                sp_pl = str(uuid.uuid4())
                pl_name = f"{PREFIX}shrink_pl_{self.run_tag}"
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_pl,
                        name=pl_name,
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=s1_ep_rules,
                        smart_type="Playlist",
                        collection_mode="Item",
                        update_type="Manual",
                    )
                )
                rp1 = self.execute_and_wait(sp_pl)
                assert len(self.get_children(rp1["InternalId"])) == len(fx.series1_episode_ids)
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_pl,
                        name=pl_name,
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=empty_rules,
                        smart_type="Playlist",
                        collection_mode="Item",
                        update_type="Manual",
                        internal_id=int(rp1["InternalId"]),
                        sync_count=int(rp1["SyncCount"]),
                    )
                )
                rp2 = self.execute_and_wait(sp_pl)
                assert len(self.get_children(rp2["InternalId"])) == 0, "Playlist did not shrink to 0"
                return f"Collection 1->0 and Playlist {len(fx.series1_episode_ids)}->0 verified"

            self.run_case("14_shrink_collection_and_playlist_to_empty", t14)

            # Test 15: Limit & Ordering exact oracle (Added date desc top-N + Runtime asc & desc)
            def t15():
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
                ch_c = self.get_children(rc2["InternalId"], fields="DateCreated")
                assert len(ch_c) == max_n, f"Limited collection expected {max_n}, got {len(ch_c)}"

                # Verify returned items are genuine top-N by DateCreated (allowing ties at the cutoff).
                sorted_dates = sorted(
                    (parse_item_timestamp(m) for m in fx.all_movies),
                    reverse=True,
                )
                cutoff_date = sorted_dates[max_n - 1]
                for item in ch_c:
                    item_dc = parse_item_timestamp(item)
                    assert item_dc >= cutoff_date, (
                        f"Limited collection included item older than top-{max_n} cutoff: {item_dc} < {cutoff_date}"
                    )

                # Playlist Runtime asc
                _, rp_asc, _ = self.create_and_run_manual(
                    "order_asc",
                    s1_ep_rules,
                    smart_type="Playlist",
                    new_item_order={"HasSort": True, "OrderBy": "Runtime asc"},
                )
                ch_asc = self.get_children(rp_asc["InternalId"], fields="RunTimeTicks")
                assert_exact_ids("Order asc members", {str(c["Id"]) for c in ch_asc}, fx.series1_episode_ids)
                rt_asc = [-1 if c.get("RunTimeTicks") is None else int(c["RunTimeTicks"]) for c in ch_asc]
                assert rt_asc == sorted(rt_asc), f"Playlist Runtime asc not sorted: {rt_asc}"

                # Playlist Runtime desc
                _, rp_desc, _ = self.create_and_run_manual(
                    "order_desc",
                    s1_ep_rules,
                    smart_type="Playlist",
                    new_item_order={"HasSort": True, "OrderBy": "Runtime desc"},
                )
                ch_desc = self.get_children(rp_desc["InternalId"], fields="RunTimeTicks")
                assert_exact_ids("Order desc members", {str(c["Id"]) for c in ch_desc}, fx.series1_episode_ids)
                rt_desc = [-1 if c.get("RunTimeTicks") is None else int(c["RunTimeTicks"]) for c in ch_desc]
                assert rt_desc == sorted(rt_desc, reverse=True), f"Playlist Runtime desc not sorted: {rt_desc}"

                return f"limit={max_n} top-N cutoff verified, Runtime asc/desc ({len(ch_asc)} eps) verified"

            self.run_case("15_limit_and_ordering_oracle", t15)

            # Test 16: SortJob scheduled task execution on Playlist (Runtime desc -> Runtime asc)
            def t16():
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
                assert len(r1.get("Items") or []) == len(fx.series1_episode_ids)
                ch_before = self.get_children(r1["InternalId"], fields="RunTimeTicks")
                rt_before = [-1 if c.get("RunTimeTicks") is None else int(c["RunTimeTicks"]) for c in ch_before]
                assert rt_before == sorted(rt_before, reverse=True), f"Pre-SortJob Runtime desc not sorted: {rt_before}"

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
                assert_exact_ids("SortJob members", {str(c["Id"]) for c in ch_after}, fx.series1_episode_ids)
                rt_after = [-1 if c.get("RunTimeTicks") is None else int(c["RunTimeTicks"]) for c in ch_after]
                assert rt_after == sorted(rt_after), f"SortJob Runtime asc not sorted: {rt_after}"
                if len(set(rt_after)) >= 2:
                    assert rt_after != rt_before, "SortJob did not change order from Runtime desc to Runtime asc"
                return f"SortJob status='{sj.get('Status')}', sorted items={len(ch_after)}"

            self.run_case("16_sort_job_execution", t16)

            # Test 17: Chained execution (Smart Playlist (Execute)) + Collection/Playlist source scopes
            def t17():
                prev_parent_sync = int(self.get_info(nested_col_sp_id).get("SyncCount") or 0)
                # Create as Live so test 27 also verifies Live scope isolation (unrelated Movie1 must not leak in).
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=live_scoped_chain_sp_id,
                        name=f"{PREFIX}chain_sp_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=compile_rules_tree(
                            make_group(
                                "Any",
                                [
                                    make_group(
                                        "All",
                                        [
                                            make_rule("Media Type", "is", "listMapValue", val_list_map("Episode")),
                                            make_rule("Series", "is not", "string", val_string(fx.series2["Name"])),
                                        ],
                                    ),
                                    # Would match Movie1 if Live event leaked outside nested_col_sp_id!
                                    make_rule("Movie Name", "is", "string", val_string(fx.movie1["Name"])),
                                ],
                            )
                        ),
                        smart_type="Collection",
                        collection_mode="Series",
                        update_type="Live",
                        source_type="Smart Playlist (Execute)",
                        source={"Id": nested_col_sp_id, "Name": f"{PREFIX}nested_any_{self.run_tag}"},
                    )
                )
                rc = self.execute_and_wait(live_scoped_chain_sp_id, timeout=60)
                parent_after_sync = int(self.get_info(nested_col_sp_id).get("SyncCount") or 0)
                assert parent_after_sync > prev_parent_sync, (
                    f"Linked parent SmartPlaylist did not execute: SyncCount stayed at {prev_parent_sync}"
                )
                ch = self.get_children(rc["InternalId"])
                assert_exact_ids("Chained Smart Playlist (Execute)", {str(c["Id"]) for c in ch}, {str(fx.series1["Id"])})

                extra_note = ""
                if self.client.user_token:
                    # Also verify SourceType=Collection and SourceType=Playlist via appData Sources GUIDs.
                    _, app_data = self.client.request("/emby/smartplaylist/appData", use_user_token=True)
                    sources = app_data.get("Sources") or []
                    col_src = next(
                        (s for s in sources if s.get("Type") == "Collection" and s.get("Name") == f"{PREFIX}nested_any_{self.run_tag}"),
                        None,
                    )
                    pl_src = next(
                        (s for s in sources if s.get("Type") == "Playlist" and s.get("Name") == f"{PREFIX}pl_stale_{self.run_tag}"),
                        None,
                    )
                    assert col_src is not None, "appData Sources missing temporary Collection"
                    assert pl_src is not None, "appData Sources missing temporary Playlist"

                    _, _, ch_src_col = self.create_and_run_manual(
                        "src_col",
                        compile_rules_tree(
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Episode")),
                                    make_rule("Series", "is not", "string", val_string(fx.series2["Name"])),
                                ],
                            )
                        ),
                        collection_mode="Series",
                        source_type="Collection",
                        source={"Id": col_src["Id"], "Name": col_src["Name"]},
                    )
                    assert_exact_ids("SourceType=Collection", {str(c["Id"]) for c in ch_src_col}, {str(fx.series1["Id"])})

                    _, _, ch_src_pl = self.create_and_run_manual(
                        "src_pl",
                        compile_rules_tree(
                            make_group(
                                "All",
                                [make_rule("Media Type", "is", "listMapValue", val_list_map("Episode"))],
                            )
                        ),
                        smart_type="Playlist",
                        source_type="Playlist",
                        source={"Id": pl_src["Id"], "Name": pl_src["Name"]},
                    )
                    assert_exact_ids("SourceType=Playlist", {str(c["Id"]) for c in ch_src_pl}, fx.series1_episode_ids)
                    extra_note = " + SourceType=Collection & Playlist verified"

                return f"chained Smart Playlist (Execute) 2->1 ({fx.series1['Name']}), parent SyncCount +1{extra_note}"

            self.run_case("17_smart_playlist_chaining_and_source_scopes", t17)

            # Test 18: Mixed Media Types (Movie + Episode) in a single Playlist
            def t18():
                mixed_rules = compile_rules_tree(
                    make_group(
                        "Any",
                        [
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                    make_rule("Movie Name", "is", "string", val_string(fx.movie1["Name"])),
                                ],
                            ),
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Episode")),
                                    make_rule("Series", "is", "string", val_string(fx.series1["Name"])),
                                ],
                            ),
                        ],
                    )
                )
                sp_id, r1, ch1 = self.create_and_run_manual("mixed_pl", mixed_rules, smart_type="Playlist")
                r2 = self.execute_and_wait(sp_id)
                ch2 = self.get_children(r2["InternalId"])
                expected = {str(fx.movie1["Id"])} | fx.series1_episode_ids
                assert_exact_ids("Mixed Playlist run1", {str(c["Id"]) for c in ch1}, expected)
                assert_exact_ids("Mixed Playlist run2", {str(c["Id"]) for c in ch2}, expected)
                assert "Removed: 0 Added: 0" in str(r2.get("Status")), f"Mixed playlist not idempotent: {r2.get('Status')}"
                return f"1 movie + {len(fx.series1_episode_ids)} episodes = {len(ch2)} items, 2x idempotent"

            self.run_case("18_mixed_media_types_playlist_oracle", t18)

            # Test 19: User-state Favorite (Movie) and Favorite (Tree Crawl) (Series)
            def t19():
                self.favorite_restore_needed = True
                self.series_favorite_restore_needed = True

                # Movie Favorite (kept as Live for test 27 dynamic addition)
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
                assert_exact_ids("Movie Favorite=on", {str(c["Id"]) for c in self.get_children(r_on["InternalId"])}, {str(fx.movie1["Id"])})
                self.set_favorite(fx.movie1["Id"], False)
                r_off = self.execute_and_wait(live_fav_sp_id)
                assert_exact_ids("Movie Favorite=off", {str(c["Id"]) for c in self.get_children(r_off["InternalId"])}, set())

                # Series Favorite (Tree Crawl)
                self.set_favorite(fx.series1["Id"], True)
                fav_tree_rules = compile_rules_tree(
                    make_group(
                        "All",
                        [
                            make_rule("Media Type", "is", "listMapValue", val_list_map("Episode")),
                            make_rule("Series", "is", "string", val_string(fx.series1["Name"])),
                            make_rule("Favorite (Tree Crawl)", "is", "listValue", val_list("Favorite")),
                        ],
                    )
                )
                sp_ft, r_ft_on, ch_ft_on = self.create_and_run_manual(
                    "fav_tree", fav_tree_rules, collection_mode="Series"
                )
                assert_exact_ids("Series Favorite (Tree Crawl)=on", {str(c["Id"]) for c in ch_ft_on}, {str(fx.series1["Id"])})
                self.set_favorite(fx.series1["Id"], False)
                r_ft_off = self.execute_and_wait(sp_ft)
                assert_exact_ids(
                    "Series Favorite (Tree Crawl)=off",
                    {str(c["Id"]) for c in self.get_children(r_ft_off["InternalId"])},
                    set(),
                )
                return f"Movie Favorite (1->0) and Series Favorite (Tree Crawl) (1->0) verified"

            self.run_case("19_user_data_favorite_and_favorite_tree_crawl", t19)

            # Test 20: User-state Played (is true / is false) and Play Count (> 0)
            def t20():
                self.played_restore_needed = True
                self.set_played(fx.movie2["Id"], True)

                rules_played_true = compile_rules_tree(
                    make_group(
                        "All",
                        [
                            make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                            make_rule("Movie Name", "is", "string", val_string(fx.movie2["Name"])),
                            make_rule("Played", "is true", "bool", val_bool(True)),
                        ],
                    )
                )
                sp_pt, _, ch_pt = self.create_and_run_manual("played_true", rules_played_true)
                assert_exact_ids("Played is true (on)", {str(c["Id"]) for c in ch_pt}, {str(fx.movie2["Id"])})

                rules_play_count = compile_rules_tree(
                    make_group(
                        "All",
                        [
                            make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                            make_rule("Movie Name", "is", "string", val_string(fx.movie2["Name"])),
                            make_rule("Play Count", "is greater than", "number", val_number(0)),
                        ],
                    )
                )
                _, _, ch_pc = self.create_and_run_manual("play_count_gt0", rules_play_count)
                assert_exact_ids("Play Count > 0 (on)", {str(c["Id"]) for c in ch_pc}, {str(fx.movie2["Id"])})

                self.set_played(fx.movie2["Id"], False)
                r_pt_off = self.execute_and_wait(sp_pt)
                assert_exact_ids(
                    "Played is true (off)",
                    {str(c["Id"]) for c in self.get_children(r_pt_off["InternalId"])},
                    set(),
                )

                rules_played_false = compile_rules_tree(
                    make_group(
                        "All",
                        [
                            make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                            make_rule("Movie Name", "is", "string", val_string(fx.movie2["Name"])),
                            make_rule("Played", "is false", "bool", val_bool(False)),
                        ],
                    )
                )
                _, _, ch_pf = self.create_and_run_manual("played_false", rules_played_false)
                assert_exact_ids("Played is false (off)", {str(c["Id"]) for c in ch_pf}, {str(fx.movie2["Id"])})

                # Restore original played state immediately so library remains clean for later tests.
                self.set_played(fx.movie2["Id"], fx.movie2_orig_played)
                return f"Played is true/false and Play Count > 0 verified on '{fx.movie2['Name']}'"

            self.run_case("20_user_data_played_and_play_count", t20)

            # Test 21: Date Added exact-set oracle (is, is in the range, is in the last, is not in the last)
            def t21():
                m1_day = parse_item_date_day(fx.movie1)
                assert m1_day is not None, f"Movie1 missing valid DateCreated: {fx.movie1.get('DateCreated')}"
                day_str = m1_day.isoformat()
                exp_day_ids = {str(m["Id"]) for m in fx.all_movies if parse_item_date_day(m) == m1_day}

                # Date Added is (single calendar day across full library)
                _, _, ch_is = self.create_and_run_manual(
                    "date_is",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Date Added", "is", "date", val_date(f"{day_str}T15:30:00Z")),
                            ],
                        )
                    ),
                )
                assert_exact_ids(f"Date Added is {day_str}", {str(c["Id"]) for c in ch_is}, exp_day_ids)

                # Date Added is in the range (reversed same-day timestamps: Bazzu85 p.25 regression)
                _, _, ch_rng = self.create_and_run_manual(
                    "date_rng",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule(
                                    "Date Added",
                                    "is in the range",
                                    "dateRange",
                                    val_date_range(f"{day_str}T23:55:00Z", f"{day_str}T00:05:00Z"),
                                ),
                            ],
                        )
                    ),
                )
                assert_exact_ids(f"Date Added same-day range {day_str}", {str(c["Id"]) for c in ch_rng}, exp_day_ids)

                # Date Added is in the last / is not in the last complementary partition check
                period_days = 180
                _, _, ch_in = self.create_and_run_manual(
                    "date_in_last",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Date Added", "is in the last", "lastPeriod", val_last_period(period_days, "days")),
                            ],
                        )
                    ),
                )
                _, _, ch_not_in = self.create_and_run_manual(
                    "date_not_in_last",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Date Added", "is not in the last", "lastPeriod", val_last_period(period_days, "days")),
                            ],
                        )
                    ),
                )
                in_ids = {str(c["Id"]) for c in ch_in}
                not_in_ids = {str(c["Id"]) for c in ch_not_in}
                all_movie_ids = {str(m["Id"]) for m in fx.all_movies}
                assert in_ids.isdisjoint(not_in_ids), (
                    f"is in the last and is not in the last overlapped on {len(in_ids & not_in_ids)} movies"
                )
                assert_exact_ids("Date Added lastPeriod partition union", in_ids | not_in_ids, all_movie_ids)

                # Verify items strictly inside/outside a 2-day safety margin around the UTC cutoff.
                utc_today = datetime.now(timezone.utc).date()
                cutoff = utc_today - timedelta(days=period_days)
                definitely_in = {
                    str(m["Id"])
                    for m in fx.all_movies
                    if (d := parse_item_date_day(m)) is not None and (cutoff + timedelta(days=2)) <= d <= (utc_today - timedelta(days=1))
                }
                definitely_out = {
                    str(m["Id"])
                    for m in fx.all_movies
                    if (d := parse_item_date_day(m)) is not None and d <= (cutoff - timedelta(days=2))
                }
                assert definitely_in.issubset(in_ids), (
                    f"is in the last {period_days}d missed {len(definitely_in - in_ids)} strictly-inside movies"
                )
                assert definitely_out.issubset(not_in_ids), (
                    f"is not in the last {period_days}d missed {len(definitely_out - not_in_ids)} strictly-older movies"
                )
                return (
                    f"day {day_str} exact={len(exp_day_ids)}, "
                    f"last {period_days}d partition={len(in_ids)}+{len(not_in_ids)}={len(all_movie_ids)}"
                )

            self.run_case("21_date_added_exact_range_and_last_period_oracle", t21)

            # Test 22: Numeric Rating (Community), Runtime(minutes), Season+Episode, and Path/Filename
            def t22():
                # Rating (Community) > 7.5 (exact IEEE-754 float32 == float64)
                rating_thresh = 7.5
                exp_rating = {
                    str(m["Id"])
                    for m in fx.all_movies
                    if m.get("CommunityRating") is not None and float(m["CommunityRating"]) > rating_thresh
                }
                assert exp_rating, "Expected at least 1 movie with CommunityRating > 7.5"
                _, _, ch_rat = self.create_and_run_manual(
                    "rating_gt",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Rating (Community)", "is greater than", "number", val_number(rating_thresh)),
                            ],
                        )
                    ),
                )
                assert_exact_ids(f"Rating (Community) > {rating_thresh}", {str(c["Id"]) for c in ch_rat}, exp_rating)

                # Runtime(minutes) in [90, 120]
                exp_rt = {
                    str(m["Id"])
                    for m in fx.all_movies
                    if (rm := runtime_minutes(m)) is not None and 90 <= rm <= 120
                }
                assert exp_rt, "Expected at least 1 movie with runtime in [90, 120] minutes"
                _, _, ch_rt = self.create_and_run_manual(
                    "runtime_rng",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Runtime(minutes)", "is in the range", "numberRange", val_number_range(90, 120)),
                            ],
                        )
                    ),
                )
                assert_exact_ids("Runtime(minutes) [90,120]", {str(c["Id"]) for c in ch_rt}, exp_rt)

                # Season + Episode on Series1
                sample_ep = next(
                    (
                        e
                        for e in fx.series1_episodes
                        if e.get("ParentIndexNumber") is not None and e.get("IndexNumber") is not None
                    ),
                    None,
                )
                assert sample_ep is not None, "Series1 has no episode with Season and Episode numbers"
                s_num = int(sample_ep["ParentIndexNumber"])
                e_num = int(sample_ep["IndexNumber"])
                exp_ep = {
                    str(e["Id"])
                    for e in fx.series1_episodes
                    if e.get("ParentIndexNumber") == s_num and e.get("IndexNumber") == e_num
                }
                _, _, ch_ep = self.create_and_run_manual(
                    "season_ep",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Episode")),
                                make_rule("Series", "is", "string", val_string(fx.series1["Name"])),
                                make_rule("Season", "is", "number", val_number(s_num)),
                                make_rule("Episode", "is", "number", val_number(e_num)),
                            ],
                        )
                    ),
                )
                assert_exact_ids(f"Season {s_num} Episode {e_num}", {str(c["Id"]) for c in ch_ep}, exp_ep)

                # Path/Filename contains
                m1_path = str(fx.movie1.get("Path") or "")
                fname = Path(m1_path).name if m1_path else ""
                path_token = fname if is_safe_name(fname) else ""
                if not path_token:
                    for mv in fx.all_movies:
                        cand = Path(str(mv.get("Path") or "")).name
                        if is_safe_name(cand):
                            path_token = cand
                            break
                assert path_token, "No movie with a safe Path/Filename found"
                exp_path = {
                    str(m["Id"])
                    for m in fx.all_movies
                    if path_token.lower() in str(m.get("Path") or "").lower()
                }
                _, _, ch_path = self.create_and_run_manual(
                    "path_ct",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Path/Filename", "contains", "string", val_string(path_token)),
                            ],
                        )
                    ),
                )
                assert_exact_ids(f"Path/Filename contains '{path_token}'", {str(c["Id"]) for c in ch_path}, exp_path)

                # Resolution Height > 1000 (verifies NumberOperators support ArrayValue<NumberValue>)
                exp_res = {
                    str(m["Id"])
                    for m in fx.all_movies
                    if any(
                        st.get("Type") == "Video" and (st.get("Height") or 0) > 1000
                        for st in (m.get("MediaStreams") or [])
                    )
                }
                res_detail = ""
                if exp_res:
                    _, _, ch_res = self.create_and_run_manual(
                        "res_h_gt1000",
                        compile_rules_tree(
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                    make_rule("Resolution Height", "is greater than", "number", val_number(1000)),
                                ],
                            )
                        ),
                    )
                    assert_exact_ids("Resolution Height > 1000", {str(c["Id"]) for c in ch_res}, exp_res)
                    res_detail = f", resH>1000={len(exp_res)}"

                return (
                    f"rating>{rating_thresh}={len(exp_rating)}, runtime[90..120]={len(exp_rt)}, "
                    f"S{s_num}E{e_num}={len(exp_ep)}, path={len(exp_path)}{res_detail}"
                )

            self.run_case("22_numeric_rating_runtime_season_episode_path_oracle", t22)

            # Test 23: People (Director) and Metadata: Tmdb Id exact-set oracle
            def t23():
                assert fx.movie_director, "Library has no safe movie Director metadata"
                dl = fx.movie_director.lower()
                exp_dir = {
                    str(m["Id"])
                    for m in fx.all_movies
                    if any(d.lower() == dl for d in director_names(m))
                }
                _, _, ch_dir = self.create_and_run_manual(
                    "director_is",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Director", "is", "string", val_string(fx.movie_director)),
                            ],
                        )
                    ),
                )
                assert_exact_ids(f"Director is '{fx.movie_director}'", {str(c["Id"]) for c in ch_dir}, exp_dir)

                tmdb_movie = next(
                    (m for m in [fx.movie1, *fx.all_movies] if (m.get("ProviderIds") or {}).get("Tmdb")),
                    None,
                )
                assert tmdb_movie is not None, "Library has no movie with Tmdb ProviderId"
                tmdb_id = str(tmdb_movie["ProviderIds"]["Tmdb"])
                exp_tmdb = {
                    str(m["Id"])
                    for m in fx.all_movies
                    if str((m.get("ProviderIds") or {}).get("Tmdb") or "").lower() == tmdb_id.lower()
                }
                _, _, ch_tmdb = self.create_and_run_manual(
                    "tmdb_is",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Metadata: Tmdb Id", "is", "string", val_string(tmdb_id)),
                            ],
                        )
                    ),
                )
                assert_exact_ids(f"Metadata: Tmdb Id is {tmdb_id}", {str(c["Id"]) for c in ch_tmdb}, exp_tmdb)
                return f"Director({fx.movie_director})={len(exp_dir)}, TmdbId({tmdb_id})={len(exp_tmdb)}"

            self.run_case("23_people_director_and_metadata_tmdb_id_oracle", t23)

            # Test 24: MediaStreams (Video Codec, Audio Codec, Audio Language, Subtitle Language)
            def t24():
                specs = [
                    ("Stream: Video Codec", "Video", "Codec", "vcodec"),
                    ("Stream: Audio Codec", "Audio", "Codec", "acodec"),
                    ("Stream: Audio Language", "Audio", "Language", "alang"),
                    ("Stream: Subtitle Language", "Subtitle", "Language", "slang"),
                ]
                parts: list[str] = []
                for criteria_name, st_type, field_name, suffix in specs:
                    counts: Counter[str] = Counter()
                    for m in fx.all_movies:
                        for v in stream_values(m, st_type, field_name):
                            if is_safe_name(v):
                                counts[v] += 1
                    assert counts, f"No movies with safe {criteria_name} metadata"
                    target_val = counts.most_common(1)[0][0]
                    exp_ids = {
                        str(m["Id"])
                        for m in fx.all_movies
                        if target_val in stream_values(m, st_type, field_name)
                    }
                    _, _, ch = self.create_and_run_manual(
                        suffix,
                        compile_rules_tree(
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                    make_rule(criteria_name, "is", "listValue", val_list(target_val)),
                                ],
                            )
                        ),
                    )
                    assert_exact_ids(f"{criteria_name}='{target_val}'", {str(c["Id"]) for c in ch}, exp_ids)
                    parts.append(f"{suffix}={target_val}({len(exp_ids)})")
                return ", ".join(parts)

            self.run_case("24_media_streams_codec_language_oracle", t24)

            # Test 25: Scheduled task 'Refresh all Smart Playlists and Collections' with UpdateType=Daily
            def t25():
                sp_id = str(uuid.uuid4())
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_id,
                        name=f"{PREFIX}daily_task_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=compile_rules_tree(
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                    make_rule("Movie Name", "is", "string", val_string(fx.movie1["Name"])),
                                ],
                            )
                        ),
                        smart_type="Collection",
                        collection_mode="Item",
                        update_type="Daily",
                    )
                )
                _, tasks = self.client.request("/emby/ScheduledTasks")
                refresh_task = next(
                    (t for t in tasks if t.get("Name") == "Refresh all Smart Playlists and Collections"),
                    None,
                )
                assert refresh_task is not None, "Scheduled task 'Refresh all Smart Playlists and Collections' not found"
                self.client.request(f"/emby/ScheduledTasks/Running/{refresh_task['Id']}", method="POST")

                deadline = time.time() + 90
                cur = self.get_info(sp_id)
                while time.time() < deadline:
                    time.sleep(2.0)
                    cur = self.get_info(sp_id)
                    if int(cur.get("SyncCount") or 0) > 0:
                        break
                assert int(cur.get("SyncCount") or 0) > 0, (
                    f"Daily SmartPlaylist did not run via scheduled task: status={cur.get('Status')}"
                )
                # Wait for the scheduled task to become Idle so background syncs do not race with test 27.
                while time.time() < deadline:
                    _, cur_tasks = self.client.request("/emby/ScheduledTasks")
                    task_now = next((t for t in cur_tasks if t.get("Id") == refresh_task["Id"]), None)
                    if not task_now or task_now.get("State") == "Idle":
                        break
                    time.sleep(1.5)
                iid = cur.get("InternalId")
                if isinstance(iid, int) and iid > 0:
                    self.created_emby_item_ids.add(str(iid))
                ch = self.get_children(cur["InternalId"])
                assert_exact_ids("Daily scheduled task", {str(c["Id"]) for c in ch}, {str(fx.movie1["Id"])})
                return f"Daily task SyncCount={cur['SyncCount']}, matched Movie1 ({cur.get('Status')})"

            self.run_case("25_scheduled_update_daily_task", t25)

            # Test 26: Edit rule on active Live Playlist without toggling Live off
            def t26():
                sp_id = str(uuid.uuid4())
                pl_name = f"{PREFIX}live_edit_{self.run_tag}"
                r_m1 = compile_rules_tree(
                    make_group(
                        "All",
                        [
                            make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                            make_rule("Movie Name", "is", "string", val_string(fx.movie1["Name"])),
                        ],
                    )
                )
                r_m2 = compile_rules_tree(
                    make_group(
                        "All",
                        [
                            make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                            make_rule("Movie Name", "is", "string", val_string(fx.movie2["Name"])),
                        ],
                    )
                )
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_id,
                        name=pl_name,
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=r_m1,
                        smart_type="Playlist",
                        collection_mode="Item",
                        update_type="Live",
                    )
                )
                res1 = self.execute_and_wait(sp_id)
                assert_exact_ids("Live edit initial", {str(c["Id"]) for c in self.get_children(res1["InternalId"])}, {str(fx.movie1["Id"])})

                # Keep UpdateType=Live while changing rule from Movie1 to Movie2.
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_id,
                        name=pl_name,
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=r_m2,
                        smart_type="Playlist",
                        collection_mode="Item",
                        update_type="Live",
                        internal_id=int(res1["InternalId"]),
                        sync_count=int(res1["SyncCount"]),
                    )
                )
                res2 = self.execute_and_wait(sp_id)
                assert_exact_ids("Live edit swapped", {str(c["Id"]) for c in self.get_children(res2["InternalId"])}, {str(fx.movie2["Id"])})
                return f"Live playlist swapped Movie1 -> Movie2 without toggling Live off"

            self.run_case("26_live_playlist_rule_edit_without_toggle", t26)

            # Test 26b: v2.7.0.0 new media & audit criteria (Has Subtitles, Has Primary Image, Audio Channels, Video Range, Library)
            def t26b():
                details = []
                # Has Subtitles exact oracle on all movies
                exp_has_sub = {
                    str(m["Id"])
                    for m in fx.all_movies
                    if any((s.get("Type") or "").lower() == "subtitle" for s in (m.get("MediaStreams") or []))
                }
                _, _, ch_sub = self.create_and_run_manual(
                    "v270_has_subs",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Has Subtitles", "is true", "bool", val_bool(True)),
                            ],
                        )
                    ),
                )
                assert_exact_ids("Has Subtitles is true", {str(c["Id"]) for c in ch_sub}, exp_has_sub)
                details.append(f"hasSubs={len(exp_has_sub)}")

                # Has Primary Image exact oracle on all movies (non-vacuous check)
                exp_has_img = {
                    str(m["Id"])
                    for m in fx.all_movies
                    if bool((m.get("ImageTags") or {}).get("Primary"))
                }
                assert len(exp_has_img) > 0, "Test library has 0 movies with Primary image; cannot validate Has Primary Image"
                _, _, ch_img = self.create_and_run_manual(
                    "v270_has_img",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Has Primary Image", "is true", "bool", val_bool(True)),
                            ],
                        )
                    ),
                )
                assert_exact_ids("Has Primary Image is true", {str(c["Id"]) for c in ch_img}, exp_has_img)
                details.append(f"hasImg={len(exp_has_img)}")

                # Stream: Audio Channels >= 2 exact oracle on all movies
                exp_ch2 = {
                    str(m["Id"])
                    for m in fx.all_movies
                    if any(
                        (s.get("Type") or "").lower() == "audio" and int(s.get("Channels") or 0) > 1
                        for s in (m.get("MediaStreams") or [])
                    )
                }
                _, _, ch_aud = self.create_and_run_manual(
                    "v270_audio_ch",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Stream: Audio Channels", "is greater than", "number", val_number(1)),
                            ],
                        )
                    ),
                )
                assert_exact_ids("Stream: Audio Channels > 1", {str(c["Id"]) for c in ch_aud}, exp_ch2)
                details.append(f"audioCh>1={len(exp_ch2)}")

                # Stream: Video Range partition & HDR oracle
                _, _, ch_hdr = self.create_and_run_manual(
                    "v270_vrange_hdr",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Stream: Video Range", "is", "listValue", val_list("HDR")),
                            ],
                        )
                    ),
                )
                _, _, ch_sdr = self.create_and_run_manual(
                    "v270_vrange_sdr",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Stream: Video Range", "is", "listValue", val_list("SDR")),
                            ],
                        )
                    ),
                )
                attached_pic_codecs = {"mjpeg", "png", "bmp", "gif", "webp", "tiff", "image2"}

                def _movie_real_video_streams(mv: dict[str, Any]) -> list[dict[str, Any]]:
                    all_v = [s for s in (mv.get("MediaStreams") or []) if (s.get("Type") or "").lower() == "video"]
                    real_v = [s for s in all_v if (s.get("Codec") or "").strip().lower() not in attached_pic_codecs]
                    return real_v if real_v else all_v

                def _stream_is_hdr(s: dict[str, Any]) -> bool:
                    ext = str(s.get("ExtendedVideoType") or "").lower()
                    vr = str(s.get("VideoRange") or "").lower()
                    vrt = str(s.get("VideoRangeType") or "").lower()
                    ct = str(s.get("ColorTransfer") or "").lower()
                    dt = str(s.get("DisplayTitle") or "").lower()
                    return (
                        "dolbyvision" in ext or "hdr" in ext or "hyperloggamma" in ext
                        or "hdr" in vr or "dolby" in vr
                        or "dovi" in vrt or "hdr" in vrt or "hlg" in vrt
                        or ct in ("smpte2084", "arib-std-b67")
                        or "hdr" in dt or "dolby vision" in dt or "dovi" in dt or "hlg" in dt
                    )

                with_vid = {str(m["Id"]) for m in fx.all_movies if _movie_real_video_streams(m)}
                exp_hdr = {
                    str(m["Id"])
                    for m in fx.all_movies
                    if any(_stream_is_hdr(s) for s in _movie_real_video_streams(m))
                }
                got_hdr = {str(c["Id"]) for c in ch_hdr}
                got_sdr = {str(c["Id"]) for c in ch_sdr}
                assert_exact_ids("Video Range HDR exact oracle", got_hdr, exp_hdr)
                assert_exact_ids("Video Range HDR U SDR == movies with video stream", got_hdr | got_sdr, with_vid)
                details.append(f"HDR={len(got_hdr)}, SDR={len(got_sdr)}")

                # Library criterion against Emby VirtualFolders
                _, vfolders = self.client.request("/emby/Library/VirtualFolders")
                movie_lib = next(
                    (
                        vf for vf in (vfolders or [])
                        if vf.get("Name") and is_safe_name(str(vf.get("Name")))
                        and (vf.get("CollectionType") or "").lower() in ("movies", "")
                        and any(
                            str(fx.movie1.get("Path") or "").replace("\\", "/").lower().startswith(
                                str(loc).replace("\\", "/").rstrip("/").lower() + "/"
                            )
                            for loc in (vf.get("Locations") or [])
                        )
                    ),
                    None,
                )
                if movie_lib is not None:
                    lib_name = str(movie_lib["Name"])
                    _, _, ch_lib = self.create_and_run_manual(
                        "v270_library",
                        compile_rules_tree(
                            make_group(
                                "All",
                                [
                                    make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                    make_rule("Library", "is", "listValue", val_list(lib_name)),
                                    make_rule("Movie Name", "is", "string", val_string(fx.movie1["Name"])),
                                ],
                            )
                        ),
                    )
                    assert_exact_ids(f"Library '{lib_name}' + Movie1", {str(c["Id"]) for c in ch_lib}, {str(fx.movie1["Id"])})
                    details.append(f"library({lib_name})=1")
                else:
                    details.append("library=skipped")

                return ", ".join(details)

            self.run_case("26b_v270_new_media_and_audit_criteria_oracle", t26b)

            # Test 26c: Current Date + is in annual period / is not in annual period (including wrap-around)
            def t26c():
                today = date.today()
                # Window guaranteed to include today (even across year boundary)
                d_start = today - timedelta(days=5)
                d_end = today + timedelta(days=5)
                # Window guaranteed to exclude today (6 months away)
                off_start = today + timedelta(days=170)
                off_end = today + timedelta(days=185)

                _, _, ch_in = self.create_and_run_manual(
                    "v270_annual_in",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Movie Name", "is", "string", val_string(fx.movie1["Name"])),
                                make_rule(
                                    "Current Date",
                                    "is in annual period",
                                    "annualDateRange",
                                    val_annual_date_range(d_start.month, d_start.day, d_end.month, d_end.day),
                                ),
                            ],
                        )
                    ),
                )
                assert_exact_ids("Annual period in-season", {str(c["Id"]) for c in ch_in}, {str(fx.movie1["Id"])})

                _, _, ch_out = self.create_and_run_manual(
                    "v270_annual_out",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Movie Name", "is", "string", val_string(fx.movie1["Name"])),
                                make_rule(
                                    "Current Date",
                                    "is in annual period",
                                    "annualDateRange",
                                    val_annual_date_range(off_start.month, off_start.day, off_end.month, off_end.day),
                                ),
                            ],
                        )
                    ),
                )
                assert_exact_ids("Annual period off-season", {str(c["Id"]) for c in ch_out}, set())

                _, _, ch_not_in = self.create_and_run_manual(
                    "v270_annual_not_in",
                    compile_rules_tree(
                        make_group(
                            "All",
                            [
                                make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                                make_rule("Movie Name", "is", "string", val_string(fx.movie1["Name"])),
                                make_rule(
                                    "Current Date",
                                    "is not in annual period",
                                    "annualDateRange",
                                    val_annual_date_range(off_start.month, off_start.day, off_end.month, off_end.day),
                                ),
                            ],
                        )
                    ),
                )
                assert_exact_ids("Annual period not-in off-season", {str(c["Id"]) for c in ch_not_in}, {str(fx.movie1["Id"])})
                return f"in={len(ch_in)}, out={len(ch_out)}, notIn={len(ch_not_in)}"

            self.run_case("26c_v270_current_date_annual_period_oracle", t26c)

            # Test 26d: NextUpPerSeries & Per-Group Cap exact oracles
            def t26d():
                two_series_rules = compile_rules_tree(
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
                # Compute exact NextUp oracle for Series1 & Series2 (SkipSpecialsInNextUp=True)
                exp_next_up = set()
                for s_obj in (fx.series1, fx.series2):
                    sid = str(s_obj["Id"])
                    eps = [
                        e for e in fx.all_episodes
                        if str(e.get("SeriesId") or "") == sid and e.get("ParentIndexNumber") != 0
                    ]
                    eps.sort(key=lambda e: (
                        int(e.get("ParentIndexNumber") if e.get("ParentIndexNumber") is not None else 999999),
                        int(e.get("IndexNumber") if e.get("IndexNumber") is not None else 999999),
                        str(e.get("PremiereDate") or "9999-12-31"),
                        str(e.get("Name") or "").lower(),
                    ))
                    played_flags = [bool((e.get("UserData") or {}).get("Played")) for e in eps]
                    last_w = -1
                    last_w_num: tuple[int, int] | None = None
                    has_num = False
                    for i, e in enumerate(eps):
                        is_num = e.get("ParentIndexNumber") is not None and e.get("IndexNumber") is not None
                        if is_num:
                            has_num = True
                        if played_flags[i]:
                            if is_num:
                                last_w_num = (int(e["ParentIndexNumber"]), int(e["IndexNumber"]))
                                last_w = i
                            elif not has_num:
                                last_w = i

                    pick = None
                    if last_w_num is not None:
                        for i in range(last_w + 1, len(eps)):
                            if played_flags[i]:
                                continue
                            cand = eps[i]
                            if (
                                cand.get("ParentIndexNumber") is not None
                                and cand.get("IndexNumber") is not None
                                and (int(cand["ParentIndexNumber"]), int(cand["IndexNumber"])) == last_w_num
                            ):
                                continue
                            pick = str(cand["Id"])
                            break
                    else:
                        start_i = last_w + 1 if last_w >= 0 else 0
                        for i in range(start_i, len(eps)):
                            if not played_flags[i]:
                                pick = str(eps[i]["Id"])
                                break
                    if pick is not None:
                        exp_next_up.add(pick)

                sp_nu = str(uuid.uuid4())
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_nu,
                        name=f"{PREFIX}v270_nextup_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=two_series_rules,
                        smart_type="Playlist",
                        collection_mode="Item",
                        update_type="Manual",
                        group_options={"NextUpPerSeries": True, "SkipSpecialsInNextUp": True, "GroupBy": "None", "MaxItemsPerGroup": 0},
                    )
                )
                r_nu = self.execute_and_wait(sp_nu)
                ch_nu = self.get_children(r_nu["InternalId"])
                assert_exact_ids("NextUpPerSeries (2 shows)", {str(c["Id"]) for c in ch_nu}, exp_next_up)

                # Per-Group Cap: max 1 episode per Series across Series1 + Series2
                sp_cap = str(uuid.uuid4())
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_cap,
                        name=f"{PREFIX}v270_groupcap_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=two_series_rules,
                        smart_type="Playlist",
                        collection_mode="Item",
                        update_type="Manual",
                        limit={"HasLimit": True, "MaxItems": 2, "OrderBy": "Name"},
                        group_options={"NextUpPerSeries": False, "SkipSpecialsInNextUp": True, "GroupBy": "Series", "MaxItemsPerGroup": 1},
                    )
                )
                r_cap = self.execute_and_wait(sp_cap)
                ch_cap = self.get_children(r_cap["InternalId"], fields="SeriesId")
                assert len(ch_cap) == 2, f"Per-group cap expected 2 episodes (1 per series), got {len(ch_cap)}"
                got_series = {str(c.get("SeriesId") or "") for c in ch_cap}
                assert got_series == {str(fx.series1["Id"]), str(fx.series2["Id"])}, (
                    f"Per-group cap did not pick 1 from each series: {got_series}"
                )
                return f"NextUp={len(exp_next_up)} exact, PerGroupCap(Series, max=1)=2 distinct series"

            self.run_case("26d_v270_next_up_and_per_group_cap_oracle", t26d)

            # Test 26e: Dry-Run Preview API (exact counts, breakdown, and zero Emby writes)
            def t26e():
                preview_name = f"{PREFIX}v270_preview_only_{self.run_tag}"
                rules = compile_rules_tree(
                    make_group(
                        "All",
                        [
                            make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                            make_group(
                                "Any",
                                [
                                    make_rule("Movie Name", "is", "string", val_string(fx.movie1["Name"])),
                                    make_rule("Movie Name", "is", "string", val_string(fx.movie2["Name"])),
                                ],
                            ),
                        ],
                    )
                )
                dto = build_smartplaylist_dto(
                    sp_id=str(uuid.uuid4()),
                    name=preview_name,
                    user_id_nodash=fx.user_id_nodash,
                    rules_tree=rules,
                    smart_type="Playlist",
                    collection_mode="Item",
                    update_type="Manual",
                    limit={"HasLimit": True, "MaxItems": 1, "OrderBy": "Name"},
                )
                st, resp = self.client.request("/emby/smartplaylist/preview", method="POST", body=dto)
                assert st == 200 and isinstance(resp, dict) and resp.get("Success"), f"preview failed: {resp}"
                data = resp.get("Response") or {}
                assert int(data.get("MatchedBeforeGrouping") or 0) == 2, f"Expected 2 matched, got {data}"
                assert int(data.get("FinalCount") or 0) == 1, f"Expected final 1 after Limit, got {data}"
                assert len(data.get("Items") or []) == 1, f"Expected 1 sample item, got {data}"
                assert len(data.get("RuleBreakdown") or []) == 3, f"Expected 3 leaf rules in breakdown, got {data}"

                # Confirm zero Emby playlist created with preview_name
                _, pl_res = self.client.request(
                    f"/emby/Users/{fx.user_id_nodash}/Items?IncludeItemTypes=Playlist&Recursive=true"
                )
                assert not any(it.get("Name") == preview_name for it in (pl_res.get("Items") or [])), (
                    "Preview unexpectedly created an Emby playlist!"
                )
                return f"candidates={data.get('TotalCandidates')}, matched=2, final=1, breakdown=3, 0 side-effects"

            self.run_case("26e_v270_dry_run_preview_zero_side_effects", t26e)

            # Test 26f: Admin Distribute to Users (idempotent create + sync + collection rejection + cleanup)
            def t26f():
                # 1) Create a Playlist template owned by admin
                tpl_id = str(uuid.uuid4())
                tpl_rules = compile_rules_tree(
                    make_group(
                        "All",
                        [
                            make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                            make_rule("Movie Name", "is", "string", val_string(fx.movie1["Name"])),
                        ],
                    )
                )
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=tpl_id,
                        name=f"{PREFIX}v270_tpl_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=tpl_rules,
                        smart_type="Playlist",
                        collection_mode="Item",
                        update_type="Manual",
                    )
                )

                # 2) Check all Emby users to find a second user if available
                _, users_list = self.client.request("/emby/Users")
                other_user = next(
                    (u for u in (users_list or []) if str(u.get("Id") or "").replace("-", "").lower() != fx.user_id_nodash.lower()),
                    None,
                )
                if other_user is not None:
                    other_uid = str(other_user["Id"])
                    _, r1 = self.client.request(
                        "/emby/smartplaylist/distribute",
                        method="POST",
                        body={
                            "SourcePlaylistId": tpl_id,
                            "TargetUserIds": [fx.user_id_nodash, other_uid],
                            "NameTemplate": f"{{Name}} ({{User}})",
                            "ExecuteImmediately": True,
                        },
                    )
                    assert isinstance(r1, dict) and r1.get("Success"), f"distribute pass 1 failed: {r1}"
                    d1 = r1["Response"]
                    assert d1["CreatedCount"] == 1 and d1["SkippedCount"] == 1, f"Unexpected pass 1 counts: {d1}"
                    created_target = next(t for t in d1["Targets"] if t["Action"] == "created")
                    child_id = created_target["PlaylistId"]
                    # Track child playlist for teardown (under target user's ID)
                    other_uid_nodash = other_uid.replace("-", "")
                    self.created_sp_dtos[child_id] = build_smartplaylist_dto(
                        sp_id=child_id,
                        name=created_target["PlaylistName"],
                        user_id_nodash=other_uid_nodash,
                        rules_tree=tpl_rules,
                        smart_type="Playlist",
                        update_type="Manual",
                    )
                    # Wait for ExecuteImmediately background run to complete without firing a duplicate execute
                    deadline = time.time() + 45
                    child_info = None
                    while time.time() < deadline:
                        time.sleep(1.0)
                        info = self.get_info(child_id)
                        status_str = str(info.get("Status") or "")
                        if status_str.startswith("Error"):
                            raise AssertionError(f"Distributed child {child_id} execution errored: {status_str}")
                        if int(info.get("SyncCount") or 0) >= 1:
                            child_info = info
                            break
                    assert child_info is not None, f"Distributed child {child_id} did not finish ExecuteImmediately within 45s"
                    assert str(child_info.get("UserId") or "").replace("-", "").lower() == other_uid_nodash.lower(), (
                        f"Distributed child UserId mismatch: {child_info.get('UserId')} != {other_uid_nodash}"
                    )
                    child_iid = int(child_info.get("InternalId") or 0)
                    if child_iid > 0:
                        self.created_emby_item_ids.add(str(child_iid))
                        self.created_sp_dtos[child_id]["InternalId"] = child_iid
                        _, child_items_res = self.client.request(
                            f"/emby/Users/{other_uid_nodash}/Items?ParentId={child_iid}&Limit=50"
                        )
                        child_item_ids = {str(it["Id"]) for it in (child_items_res.get("Items") or [])}
                        # Verify child playlist either contains Movie1 (if target user has library access) or synced cleanly
                        _, other_m1_res = self.client.request(
                            f"/emby/Users/{other_uid_nodash}/Items?Ids={fx.movie1['Id']}"
                        )
                        if other_m1_res.get("Items"):
                            assert_exact_ids("Distributed child items", child_item_ids, {str(fx.movie1["Id"])})

                    # Re-distribute -> idempotent update (UpdatedCount == 1, same PlaylistId)
                    _, r2 = self.client.request(
                        "/emby/smartplaylist/distribute",
                        method="POST",
                        body={
                            "SourcePlaylistId": tpl_id,
                            "TargetUserIds": [other_uid],
                            "NameTemplate": f"{{Name}} ({{User}})",
                            "ExecuteImmediately": False,
                        },
                    )
                    assert isinstance(r2, dict) and r2.get("Success"), f"distribute pass 2 failed: {r2}"
                    d2 = r2["Response"]
                    assert d2["UpdatedCount"] == 1 and d2["CreatedCount"] == 0, f"Expected idempotent update: {d2}"
                    assert d2["Targets"][0]["PlaylistId"] == child_id
                    detail = f"distributed to {other_user.get('Name')} (create=1, re-sync update=1)"
                else:
                    # Single-user server: self-skip returns SkippedCount=1
                    _, r1 = self.client.request(
                        "/emby/smartplaylist/distribute",
                        method="POST",
                        body={
                            "SourcePlaylistId": tpl_id,
                            "TargetUserIds": [fx.user_id_nodash],
                            "NameTemplate": "{Name}",
                            "ExecuteImmediately": False,
                        },
                    )
                    assert isinstance(r1, dict) and r1.get("Success"), f"distribute self-skip failed: {r1}"
                    assert r1["Response"]["SkippedCount"] == 1 and r1["Response"]["CreatedCount"] == 0
                    detail = "single-user server: self-owner skip verified"

                # 3) Verify distributing a Collection is rejected cleanly
                col_id = str(uuid.uuid4())
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=col_id,
                        name=f"{PREFIX}v270_col_nodist_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=tpl_rules,
                        smart_type="Collection",
                        update_type="Manual",
                    )
                )
                _, r_col = self.client.request(
                    "/emby/smartplaylist/distribute",
                    method="POST",
                    body={
                        "SourcePlaylistId": col_id,
                        "TargetUserIds": [fx.user_id_nodash],
                        "NameTemplate": "{Name}",
                        "ExecuteImmediately": False,
                    },
                )
                assert isinstance(r_col, dict) and not r_col.get("Success"), f"Collection distribute should fail: {r_col}"
                return f"{detail}; collection reject verified"

            self.run_case("26f_v270_admin_distribute_to_users", t26f)

            # Test 26g: Manual Execute on a Live Playlist succeeds and updates items
            def t26g():
                sp_id = str(uuid.uuid4())
                rules = compile_rules_tree(
                    make_group(
                        "All",
                        [
                            make_rule("Media Type", "is", "listMapValue", val_list_map("Movie")),
                            make_rule("Movie Name", "is", "string", val_string(fx.movie1["Name"])),
                        ],
                    )
                )
                self.save_sp(
                    build_smartplaylist_dto(
                        sp_id=sp_id,
                        name=f"{PREFIX}v270_live_exec_{self.run_tag}",
                        user_id_nodash=fx.user_id_nodash,
                        rules_tree=rules,
                        smart_type="Playlist",
                        collection_mode="Item",
                        update_type="Live",
                    )
                )
                r1 = self.execute_and_wait(sp_id)
                r2 = self.execute_and_wait(sp_id)
                assert int(r2["SyncCount"]) > int(r1["SyncCount"]), "Manual Execute did not advance Live SyncCount"
                assert_exact_ids("Live manual Execute", {str(c["Id"]) for c in self.get_children(r2["InternalId"])}, {str(fx.movie1["Id"])})
                return f"Live manual Execute SyncCount {r1['SyncCount']}->{r2['SyncCount']}, exact match"

            self.run_case("26g_v270_live_playlist_manual_execute", t26g)

            # Test 27: Live incremental sync (survival, dynamic addition, and SourceType scope isolation)
            if not self.skip_live:
                def t27():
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
                        live_scoped_chain_sp_id,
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
                            # Require live_fav_sp_id to contain Movie1 so an earlier queued sync cannot end the wait early.
                            fav_now = self.get_info(live_fav_sp_id)
                            if len(fav_now.get("Items") or []) == 1:
                                fired = True
                                break
                    assert fired, "Live AutoDequeueQueue did not advance all 6 tracked SmartPlaylists with Movie1 within 330s"

                    s_info = self.get_info(live_series_sp_id)
                    sn_info = self.get_info(live_season_sp_id)
                    it_info = self.get_info(live_item_sp_id)
                    pl_info = self.get_info(live_stale_pl_sp_id)
                    fav_info = self.get_info(live_fav_sp_id)
                    sc_info = self.get_info(live_scoped_chain_sp_id)

                    assert_exact_ids("Live Series", {str(c["Id"]) for c in self.get_children(s_info["InternalId"])}, {str(fx.series1["Id"])})
                    assert_exact_ids("Live Season", {str(c["Id"]) for c in self.get_children(sn_info["InternalId"])}, set(fx.series1_season_ids))
                    assert_exact_ids("Live Item", {str(c["Id"]) for c in self.get_children(it_info["InternalId"])}, fx.series1_episode_ids)
                    assert_exact_ids("Live Stale Playlist", {str(c["Id"]) for c in self.get_children(pl_info["InternalId"])}, fx.series1_episode_ids)
                    assert_exact_ids("Live Fav Added", {str(c["Id"]) for c in self.get_children(fav_info["InternalId"])}, {str(fx.movie1["Id"])})
                    # Movie1 MUST NOT leak into live_scoped_chain_sp_id (SourceType != Media Items).
                    assert_exact_ids(
                        "Live Source Scope Isolation",
                        {str(c["Id"]) for c in self.get_children(sc_info["InternalId"])},
                        {str(fx.series1["Id"])},
                    )

                    if existing_before:
                        existing_after = self.get_boxset_counts(self.verify_existing_boxsets)
                        for bname, bcnt in existing_before.items():
                            acnt = existing_after[bname]
                            assert abs(acnt - bcnt) <= 2, f"Live degraded existing BoxSet '{bname}': {bcnt} -> {acnt}"

                    return (
                        f"live fired (6/6): Series=1, Season={len(fx.series1_season_ids)}, "
                        f"Item={len(fx.series1_episode_ids)}, Playlist={len(fx.series1_episode_ids)}, "
                        f"FavAdded=1, ScopedChain=1 (0 leak)"
                    )

                self.run_case("27_live_incremental_sync_survival_and_scope", t27)

        except Exception as exc:
            self.report.fatal_error = f"{type(exc).__name__}: {exc}"
        finally:
            self.cleanup()

        # Test 28: Verify zero leftover temporary items and restored user/tag states
        if self.fx:
            def t28():
                assert not self.cleanup_warnings, f"Cleanup reported warnings: {self.cleanup_warnings}"
                if not self.emby48_delete_needs_user_token:
                    leftovers = []
                    check_users = {self.fx.user_id_nodash}
                    for dto in self.created_sp_dtos.values():
                        uid = str(dto.get("UserId") or "").replace("-", "")
                        if uid:
                            check_users.add(uid)
                    for owner_uid in sorted(check_users):
                        for item_type in ("BoxSet", "Playlist"):
                            _, res = self.client.request(
                                f"/emby/Users/{owner_uid}/Items?IncludeItemTypes={item_type}&Recursive=true"
                            )
                            for it in res.get("Items", []):
                                name = str(it.get("Name", ""))
                                if name.startswith(PREFIX) and self.run_tag in name:
                                    leftovers.append(f"{owner_uid}:{item_type}:{name}")
                    assert not leftovers, f"Leftover E2E items after cleanup: {leftovers}"

                _, m1_now = self.client.request(f"/emby/Users/{self.fx.user_id_nodash}/Items/{self.fx.movie1['Id']}")
                fav_now = bool((m1_now.get("UserData") or {}).get("IsFavorite"))
                assert fav_now == self.fx.movie1_orig_favorite, (
                    f"Movie1 IsFavorite not restored: {fav_now} != {self.fx.movie1_orig_favorite}"
                )
                m1_tags = [str(t) for t in (m1_now.get("Tags") or [])] + [
                    str(ti.get("Name") or "") for ti in (m1_now.get("TagItems") or [])
                ]
                assert temp_tag_name not in m1_tags, f"Temporary tag left on Movie1: {m1_tags}"

                _, s1_now = self.client.request(f"/emby/Users/{self.fx.user_id_nodash}/Items/{self.fx.series1['Id']}")
                s1_fav_now = bool((s1_now.get("UserData") or {}).get("IsFavorite"))
                assert s1_fav_now == self.fx.series1_orig_favorite, (
                    f"Series1 IsFavorite not restored: {s1_fav_now} != {self.fx.series1_orig_favorite}"
                )
                s1_tags = [str(t) for t in (s1_now.get("Tags") or [])] + [
                    str(ti.get("Name") or "") for ti in (s1_now.get("TagItems") or [])
                ]
                assert temp_tag_name not in s1_tags, f"Temporary tag left on Series1: {s1_tags}"

                _, m2_now = self.client.request(f"/emby/Users/{self.fx.user_id_nodash}/Items/{self.fx.movie2['Id']}")
                played_now = bool((m2_now.get("UserData") or {}).get("Played"))
                assert played_now == self.fx.movie2_orig_played, (
                    f"Movie2 Played not restored: {played_now} != {self.fx.movie2_orig_played}"
                )
                if self.emby48_delete_needs_user_token:
                    return (
                        "Emby 4.8 API-key DeleteItems requires --user-token; "
                        "temporary rules disabled/removed, Favorite/Played/Tag states restored"
                    )
                return "0 leftover E2E items, Favorite, Played, and Tag states restored"

            self.run_case("28_clean_teardown_verification", t28)

        return self.report


# ---------------------------------------------------------------------------
# CLI Entrypoint
# ---------------------------------------------------------------------------

def load_api_key(args: argparse.Namespace) -> str:
    if args.api_key:
        return args.api_key
    if args.api_key_file:
        p = Path(args.api_key_file)
        text = p.read_text(encoding="utf-8")
        m = re.search(r"^\s*(?:emby_)?api_key\s*:\s*['\"]?([^'\"\s#]+)", text, re.MULTILINE)
        if m:
            return m.group(1)
        if p.suffix.lower() in (".yaml", ".yml") or "\n" in text.strip() or ":" in text:
            raise SystemExit(f"Could not find api_key/emby_api_key entry in {p}")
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
    parser.add_argument("--user-token", default=os.environ.get("EMBY_USER_TOKEN"), help="Optional Emby user token for HTTP DELETE and appData")
    parser.add_argument("--user-id", default=None, help="Optional Emby UserId (defaults to first administrator)")
    parser.add_argument("--ssh-host", default=None, help="Optional SSH host for cleaning headless .json files")
    parser.add_argument("--skip-live", action="store_true", help="Skip the Live AutoDequeueQueue test (up to 5.5 min)")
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

    active_runners: list[SmartPlaylistE2ERunner] = []

    def _handle_signal(signum: int, _frame: Any) -> None:
        print(f"\nReceived signal {signum}; cleaning up temporary E2E artifacts...", file=sys.stderr)
        for runner in list(active_runners):
            try:
                runner.cleanup()
            except Exception:
                pass
        raise SystemExit(128 + signum)

    signal.signal(signal.SIGTERM, _handle_signal)
    signal.signal(signal.SIGINT, _handle_signal)

    def _run(spec: TargetSpec) -> TargetReport:
        runner = SmartPlaylistE2ERunner(
            spec=spec,
            api_key=api_key,
            user_token=args.user_token,
            preferred_user_id=args.user_id,
            skip_live=args.skip_live,
            verify_existing_boxsets=args.verify_existing_boxset,
        )
        active_runners.append(runner)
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
