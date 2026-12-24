# Emby.SmartPlaylist.Plugin

[English](README.md) | [简体中文](README.zh-CN.md)

[![Build](https://github.com/EkkoG/Emby.SmartPlaylist.Plugin/actions/workflows/build.yml/badge.svg)](https://github.com/EkkoG/Emby.SmartPlaylist.Plugin/actions/workflows/build.yml)
[![Release](https://img.shields.io/github/v/release/EkkoG/Emby.SmartPlaylist.Plugin?color=52b54b)](https://github.com/EkkoG/Emby.SmartPlaylist.Plugin/releases)
[![Emby](https://img.shields.io/badge/Emby%20Server-4.8%20--%204.11-52b54b)](https://emby.media/)
[![Target](https://img.shields.io/badge/.NET-netstandard2.0-512bd4)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/github/license/EkkoG/Emby.SmartPlaylist.Plugin)](LICENSE)

面向 **Emby Server 4.8、4.9、4.10 与 4.11 beta** 的规则驱动 **智能播放列表** 与 **智能合集** 插件。

通过组合媒体元数据、个人观看状态和音视频流信息等条件规则，让 Emby 自动维护播放列表和合集，支持实时增量同步（`Live`）、按周期定时增量更新，以及定时随机洗牌。

> 本仓库基于原版 SmartPlaylist 插件（原作者 `ppankiewicz`、`shane pennicott`）持续维护，补齐了 Emby 4.8–4.11 服务端与前端页面兼容性、多用户权限隔离、并发与存储安全加固，以及完整的单元测试和多版本端到端测试。完整更新记录见 [CHANGELOG.md](CHANGELOG.md)。

---

## 主要功能

- **同时支持播放列表与合集**：可输出为 Emby 播放列表（`Playlist`）或合集（`Collection`），覆盖电影、剧集单集、音乐、MV 和家庭视频。
- **剧集合集自动归并（`CollectionMode`）**：当合集规则命中剧集单集时，可选择按单集（`Item`）、按季（`Season`）或按整部剧集（`Series`）自动向上归并，不产生重复条目。
- **多层嵌套规则树（`All` / `Any`）与内置模板**：支持任意层级嵌套“满足全部”与“满足任一”条件组，内置 60 余项字段，涵盖基础元数据、所属媒体库、每年固定时段（`Current Date`）、个人观看状态、向上继承的 **Tree Crawl** 字段以及画质/全景声/字幕/片头核查字段；同时提供 7 套开箱即用的起步模板。
- **追剧下一集与分组数量上限**：支持每部剧集只保留下一集未看单集（可选跳过第 0 季特别篇），也支持按剧集、专辑、歌手、导演、类型或制片厂限制每组最多保留条数（先排序再限组，再截断总上限）。
- **保存前实时预览与管理员多用户分发**：编辑规则时可直接在线试跑预览匹配总数、逐条规则命中数与前 50 条样片，不写入 Emby；管理员可将播放列表模板一键分发并同步给指定用户，自动重绑个人观看状态条件。
- **多种数据源与链式组合**：可扫描全库（`Media Items`）、在已有播放列表或合集内二次筛选，或通过 `Smart Playlist (Execute)` 先执行另一条智能规则再继续过滤（自带循环引用检测）。
- **8 种更新模式**：支持 `Live` 实时同步（同样支持手动立即执行）、`Manual` 手动执行、`Daily` / `Weekly` / `Monthly` 定时增量更新，以及 `ShuffleDaily` / `ShuffleWeekly` / `ShuffleMonthly` 定时重建洗牌（洗牌模式可选开 `MonitorMode`，在两次洗牌间隙继续实时监听新增/变更）。
- **数量上限与多级排序**：可按 24 种排序方式截断上限（`Limit`）、对新增条目排序，或为播放列表配置定时多级排序任务（`OrderBy` + `ThenBy`）。*（Emby 合集本身不支持自定义排序。）*
- **多用户隔离与安全防护**：全部 HTTP 接口均要求登录认证（`[Authenticated]`），严格校验归属用户与合集权限、隔离用户维度数据，防 Zip Slip / Zip Bomb、路径穿越与备注 XSS。
- **实用管理能力**：支持 `.zip` 批量导入/导出备份、一键复制规则、生成可读规则结构树（`Explain Rules`）、添加备注以及下载单条规则的执行日志。

---

## 版本兼容性

| Emby Server 版本 | 状态 | 说明 |
|---|---|---|
| 4.8.x | 已验证 | 268 项单元测试 + 35 项全库精确比对 E2E 测试 |
| 4.9.x | 已验证 | 适配 AMD `BaseView` 配置页生命周期 + 35 项 E2E 测试 |
| 4.10.x | 已验证 | 268 项单元测试 + 35 项全库精确比对 E2E 测试 |
| 4.11 beta | 已验证 | 268 项单元测试 + 35 项 E2E 测试 + 真机浏览器页面验收 |

---

## 安装与升级

1. 前往 [GitHub Releases](https://github.com/EkkoG/Emby.SmartPlaylist.Plugin/releases) 下载 `SmartPlaylist.dll`（或 `SmartPlaylist-<版本号>.zip`）。
   可选校验文件完整性：
   ```bash
   sha256sum -c SHA256SUMS.txt
   ```
2. 将 `SmartPlaylist.dll` 放入 Emby Server 的 `plugins/` 目录（Docker 环境通常为 `/config/plugins/`）。
   Linux 环境下更新已运行插件时，不要原地直接覆盖正在加载的 DLL，建议先拷到临时文件再原子替换：
   ```bash
   cp /tmp/SmartPlaylist.dll /path/to/emby/plugins/SmartPlaylist.dll.new
   mv -f /path/to/emby/plugins/SmartPlaylist.dll.new /path/to/emby/plugins/SmartPlaylist.dll
   ```
3. 重启 Emby Server。
4. 进入 **Emby 后台 -> 插件 -> SmartPlaylist** 即可创建和管理规则。

规则 JSON 文件与运行日志保存在 `<emby配置目录>/data/smartplaylists/` 下。

---

## 快速上手

1. 打开 **SmartPlaylist** 管理页，点击新增规则。
2. 选择 **输出类型（Type）**：
   - `Playlist`（播放列表）：支持数量上限与定时排序。
   - `Collection`（合集）：支持 `CollectionMode`（`Item` / `Season` / `Series`）。
3. 选择 **数据源（Source）**：
   - `Media Items`：从当前用户可见的 Emby 媒体库中筛选。
   - `Playlist` / `Collection`：从指定播放列表或合集中二次筛选。
   - `Smart Playlist (Execute)`：先运行前置智能列表，再对其结果过滤。
4. 选择 **更新方式（Update Type）**，在 **Rules** 中添加条件或条件组。
5. 保存配置。非 `Live` 模式的规则可在列表菜单中点 **Execute** 立即跑一次，或等待计划任务自动执行。

### 常见规则示例

- **未看的 4K HDR 电影（播放列表，`Daily`）**：
  - 满足全部（`All`）：
    - `Media Type` `is` `Movie`
    - `Played` `is false`
    - `Resolution Height` `is greater than` `2000`
    - `Stream: Video Display Title` `contains` `HDR`
- **收藏剧集合集（合集，`CollectionMode = Series`，`Live`）**：
  - 满足全部（`All`）：
    - `Media Type` `is` `Episode`
    - `Favorite (Tree Crawl)` `is true`
- **近 30 天入库的高分电影（播放列表，`Limit = 30` 按 `Added date desc`，`Daily`）**：
  - 满足全部（`All`）：
    - `Media Type` `is` `Movie`
    - `Date Added` `is in the last` `30 days`
    - `Rating (Community)` `is greater than` `7.5`

---

## 支持的筛选字段与运算符

### 筛选字段

| 分类 | 支持字段 |
|---|---|
| **基础元数据** | `Media Type`、`Library`、`Name`、`Movie Name`、`Overview`、`Path/Filename`、`Year`、`Release date`、`Date Added`、`Date Modified`、`Current Date`、`Runtime(minutes)`、`Country`、`Parental Rating`、`Metadata: <Provider> Id` |
| **评分** | `Rating (Community)`、`Rating (Critic)`、`Rating (Custom)` |
| **分类与向上继承** | `Genre`、`Genre (Listed)`、`Genre (Tree Crawl)`、`Tag`、`Tag (Tree Crawl)`、`Studio`、`Studio (Tree Crawl)` |
| **演职员** | `Actor\GuestStar`、`Director`、`People` |
| **剧集** | `Series`、`Season`、`Episode`、`Episode Name` |
| **音乐** | `Album`、`Artist`、`Album Artist`、`Album Favorite`、`Track Number`、`Disk Number` |
| **个人观看状态** | `Played`、`Play Count`、`Last Played`、`Favorite`、`Favorite (Tree Crawl)` |
| **音视频流与核查** | `Resolution Height`、`Resolution Width`、`Bitrate (kbps)`、`Stream: Video Codec`、`Stream: Video Range`、`Stream: Video Display Title`、`Stream: Audio Codec`、`Stream: Audio Channels`、`Stream: Spatial Audio`、`Stream: Audio Language`、`Stream: Audio Display Title`、`Stream: Subtitle Language`、`Has Subtitles`、`Has Primary Image`、`Has Intro Marker` |

> 带 **Tree Crawl** 的字段（`Genre` / `Tag` / `Studio` / `Favorite`）会从当前条目（例如单集）逐级向上读取所属季和整部剧集的对应属性，方便按剧集级别的标签、类型或收藏来筛选。

### 运算符

| 字段类型 | 支持运算符 |
|---|---|
| **文本** | `is`、`is not`、`contains`、`does not contain`、`starts with`、`ends with`、`regular expression (match)`、`regular expression (no match)`、`is empty` |
| **数值** | `is`、`is not`、`is greater than`、`is less than`、`is in the range`、`is empty` |
| **日期** | `is`、`is not`、`is after`、`is before`、`is in the range`、`is in the last`、`is not in the last`、`is in annual period`、`is not in annual period`、`is empty`（按自然日边界计算，年度周期支持跨年与闰日） |
| **布尔值** | `is true`、`is false`、`is empty` |
| **列表 / 分级** | `is`、`is not`、`is greater than`、`is less than`、`is in the range`、`is empty` |

### 排序方式（用于 `Limit`、`NewItemOrder`、`SortJob`）

`Random`、`Name`、`SortName asc`、`SortName desc`、`Added date desc`、`Added date asc`、`Release date desc`、`Release date asc`、`Community rating desc`、`Community rating asc`、`Parental rating desc`、`Parental rating asc`、`Runtime desc`、`Runtime asc`、`Most played`、`Least played`、`Played date desc`、`Played date asc`、`Most favorite`、`Less favorite`、`Episode`、`Album`、`Artist`、`Album artist`。

---

## 更新模式与计划任务

### 更新模式说明

| 模式 | 行为 |
|---|---|
| `Live` | 实时监听 Emby 媒体库和用户观看状态变化，通过防抖队列批量增量增删条目。 |
| `Manual` | 仅在手动点击 **Execute** 时更新。 |
| `Daily` / `Weekly` / `Monthly` | 按日/周/月定时增量更新：只追加新匹配项、移除不再匹配项，不打乱原顺序，性能开销小。 |
| `ShuffleDaily` / `ShuffleWeekly` / `ShuffleMonthly` | 按日/周/月清空重建并重新随机打乱。开启 **Monitor Mode** 后，在两次洗牌之间也会实时监听变更。 |

### Emby 计划任务

插件在 **Emby 后台 -> 计划任务 -> 媒体库** 下注册了两个可自定义触发时间的任务（默认每天 `01:00`）：

- **Refresh all Smart Playlists and Collections**：执行所有已启用且到期的定时规则。
- **Sort all Smart Playlists**：执行所有已启用的播放列表排序任务（`Sort Jobs`）。

---

## HTTP API 概览

所有接口挂载在 Emby `/emby/...` 路径下，均需通过 Emby 认证（`[Authenticated]`），普通用户仅能操作自己的智能列表：

| 方法 | 路径 | 说明 |
|---|---|---|
| `GET` | `/smartplaylist/appData` | 获取当前用户的规则列表、字段定义、排序项、数据源与用户列表 |
| `POST` | `/smartplaylist` | 新建或更新智能播放列表/合集 |
| `POST` | `/smartplaylist/sort` | 保存播放列表排序任务配置 |
| `DELETE` | `/smartplaylist/{Id}/{Keep}` | 删除规则（`Keep=true` 时保留已生成的 Emby 播放列表/合集） |
| `GET` | `/smartplaylist/info/{Id}` | 查看执行统计与当前命中条目 |
| `POST` | `/smartplaylist/info/{Id}` | 手动触发非 `Live` 规则执行 |
| `POST` | `/smartplaylist/explain_rules` | 生成规则树的可读层级说明 |
| `GET` | `/smartplaylist/log/{Id}` | 下载指定规则的执行日志 |
| `GET` | `/smartplaylist/export/{payload}` | 将所选规则打包导出为 `.zip` |
| `POST` | `/smartplaylist/import` | 从 `.zip` 导入规则备份 |

---

## 本地构建与测试

### 环境要求

- **Node.js 22** + **Yarn**（v1）：构建前端配置页
- **.NET 8 SDK**（编译目标 `netstandard2.0`）：构建插件后端与运行 xUnit 单元测试
- **Python 3**（仅依赖标准库）：运行多版本实时 E2E 测试

### 编译与单测

```bash
# 1. 构建内嵌 AMD 前端包
cd frontend
NODE_OPTIONS=--openssl-legacy-provider yarn install --frozen-lockfile --ignore-engines
NODE_OPTIONS=--openssl-legacy-provider yarn build
cd ..

# 2. 运行 C# 单元测试
dotnet test backend/SmartPlaylist.Tests/SmartPlaylist.Tests.csproj --configuration Release

# 3. 发布 SmartPlaylist.dll
dotnet publish backend/SmartPlaylist/SmartPlaylist.csproj --configuration Release --output dist/publish
```

编译产物位于 `dist/publish/SmartPlaylist.dll`。

### 多版本端到端测试

针对 Emby 4.8、4.9、4.10 与 4.11 beta 的 29 项全库精确比对测试说明见 [tests/e2e/README.md](tests/e2e/README.md)。

---

## 致谢与协议

- 原作者：`ppankiewicz`、`shane pennicott`
- 开源协议：[MIT License](LICENSE)
