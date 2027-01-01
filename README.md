<h1 align="center">Umbrella Ranked</h1>

<p align="center">
  A native <a href="https://docs.cssharp.dev/">CounterStrikeSharp</a> ranking system for CS2:
  points, KDA, playtime and per-weapon stats, with an in-game WASD menu and full localization.
</p>

<p align="center">
  <a href="https://github.com/Ayrton09/UmbrellaRanked-CS2/actions/workflows/build.yml"><img alt="Build status" src="https://github.com/Ayrton09/UmbrellaRanked-CS2/actions/workflows/build.yml/badge.svg"></a>
  <a href="https://github.com/Ayrton09/UmbrellaRanked-CS2/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/Ayrton09/UmbrellaRanked-CS2"></a>
  <a href="https://github.com/Ayrton09/UmbrellaRanked-CS2/releases"><img alt="Total downloads" src="https://img.shields.io/github/downloads/Ayrton09/UmbrellaRanked-CS2/total"></a>
  <a href="https://github.com/roflmuffin/CounterStrikeSharp"><img alt="CounterStrikeSharp 1.0.380 or newer" src="https://img.shields.io/badge/CounterStrikeSharp-1.0.380%2B-orange"></a>
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4">
  <img alt="Database: MySQL or SQLite" src="https://img.shields.io/badge/database-MySQL%20%7C%20SQLite-336791">
  <img alt="Counter-Strike 2" src="https://img.shields.io/badge/game-CS2-f5a623">
  <a href="LICENSE"><img alt="License: MIT" src="https://img.shields.io/github/license/Ayrton09/UmbrellaRanked-CS2"></a>
  <a href="https://github.com/Ayrton09/UmbrellaRanked-CS2/commits"><img alt="Last commit" src="https://img.shields.io/github/last-commit/Ayrton09/UmbrellaRanked-CS2"></a>
</p>

---

## Contents

- [What it does](#what-it-does)
- [Features](#features)
- [Requirements](#requirements)
- [Installation](#installation)
- [Updating](#updating)
- [Commands and console variable](#commands-and-console-variable)
- [Menu controls](#menu-controls)
- [Configuration](#configuration)
- [Umbrella Tags integration](#umbrella-tags-integration)
- [Points](#points)
- [How players are identified](#how-players-are-identified)
- [Diagnostics](#diagnostics)
- [Troubleshooting and FAQ](#troubleshooting-and-faq)
- [Database schema](#database-schema)
- [Building from source](#building-from-source)
- [License](#license)

## What it does

Umbrella Ranked keeps a persistent ranking for the real players of a CS2 server. Every kill, death, assist, headshot, MVP, teamkill, round and match is tracked in memory while the player is connected and saved to a database. Players check their position with `!rank` and browse the leaderboards (points or KDA, playtime, per-weapon) in an in-game WASD menu, with no extra client files. Bots are never ranked.

## Features

|  | |
| --- | --- |
| **Stats** | Kills, deaths, assists, headshots, MVPs, teamkills, KDA, points, playtime, rounds and matches won or lost, rounds per side (CT and T), and per-weapon kills and headshots |
| **Ranking** | Two modes, `Points` or `Kda`, with a full tie-breaker chain so positions are stable. Players appear in the lists once they reach `MinimumKillsRequired` |
| **Web panel friendly** | Players are keyed by SteamID64, the format web panels and other plugins use. Older Steam2 rows are converted automatically |
| **Storage** | MySQL / MariaDB or SQLite, chosen explicitly through `DatabaseMode`. No silent fallback: a misconfigured backend refuses to load instead of quietly losing data |
| **Targets** | Optional: extra points for taking down the player ranked right above you, and a penalty when the one right below gets you |
| **Menus** | Built-in WASD menu with pagination, per-entry detail pages and a reset confirmation prompt |
| **Announcements** | Join announcements for top-ranked players, with an optional Top #1 sound |
| **Durability** | Periodic autosave plus saves on disconnect, map end and plugin unload. Failed loads are retried automatically |
| **Localization** | English, Spanish, Portuguese, Russian and Chinese (`zh` and `zh-CN`) through CounterStrikeSharp `lang/*.json` |
| **Control** | Runtime toggle through `css_rank_enabled`, and map patterns that pause competitive ranking while playtime keeps counting |

## Requirements

- **CounterStrikeSharp `1.0.380`** or newer (with Metamod:Source). The plugin API version is the CounterStrikeSharp build number, so `1.0.380` reports `380`
- **.NET 10** runtime
- **MySQL 5.7+ / MariaDB**, or nothing extra if you use SQLite
- **Linux servers using SQLite:** the bundled native SQLite library asks for glibc 2.28 at most, so it runs on glibc 2.31 and newer. That is satisfied by the Steam Runtime 3 "sniper" container (Debian 11, glibc 2.31) that CS2 dedicated servers run in. Older plugin builds shipped a library that needed glibc 2.34 and failed there with `GLIBC_2.3x not found`

## Installation

1. Download the release archive and extract it into your server's `game/csgo/` directory. It contains the full `addons/` tree.
2. Edit `addons/counterstrikesharp/configs/plugins/umbrellaranked/umbrellaranked.json` (see [Configuration](#configuration)).
3. Restart the server, or load the plugin with `css_plugins load umbrellaranked`.

Tables, columns and indexes are created automatically on first load. The archive contains two config files, both copies of the MySQL sample: `umbrellaranked.json` is the one the plugin reads, `umbrellaranked.mysql.sample.json` is a spare reference.

### Fastest path: SQLite

Nothing to install and no server to run. Set `DatabaseMode` to `Sqlite` and you are done; the database file is created at `data/umbrella_ranked.sqlite` inside the plugin folder.

```json
"DatabaseMode": "Sqlite"
```

The files in `samples/` list every setting with its default; only `DatabaseMode` has to change.

### MySQL / MariaDB

1. Create an empty database and a user that can create and alter tables in it.
2. Fill in the `MySql` block of the config:

```json
"DatabaseMode": "MySql",
"MySql": {
  "Host": "127.0.0.1",
  "Port": 3306,
  "Database": "umbrella_ranked",
  "Username": "user",
  "Password": "your-password"
}
```

3. Start the server. The log must show `Umbrella Ranked <version> loaded with the MySql backend`.

MySQL mode refuses to load when `Host`, `Database` or `Username` is empty. Use it when several servers must share one ranking.

### Files that must ship next to the plugin DLL

```text
addons/counterstrikesharp/plugins/umbrellaranked/
├── umbrellaranked.dll
├── umbrellaranked.deps.json
├── Dapper.dll
├── MySqlConnector.dll
├── Microsoft.Extensions.DependencyInjection.Abstractions.dll
├── Microsoft.Extensions.Logging.Abstractions.dll
├── lang/                 # required
└── sqlite/               # required only when DatabaseMode = Sqlite
```

## Updating

Replace the plugin folder contents with the new release (keep `data/` if you use SQLite) and restart or reload the plugin. The plugin itself never rewrites your config file, but the release archive ships a default `configs/plugins/umbrellaranked/umbrellaranked.json`.

> [!WARNING]
> When updating, extract only `addons/counterstrikesharp/plugins/umbrellaranked/`, or skip `configs/` when the archive asks to overwrite. Extracting the whole archive over an existing install replaces your config, database password included.

> [!IMPORTANT]
> Always replace `lang/` too. A server language without its own file (German, French, Turkish...) falls back to the English texts, but a key missing from every file shows its raw name in chat.

**From 1.7.0 to 1.8.0**

- Replace `lang/`: new `penalty.*`, `target.*` and `nemesis.*` keys. If you edited the texts or colors, copy your changes into the new files.
- New `NotifyPenalties` setting, off by default: tells players in chat how many points they lose and why. See [Points](#points).
- New `!target` and `!nemesis` commands, registered only with `Targets` on: who they are, the points between you and whether they are CT, T or offline. See [Targets](#targets).
- The chicken and nemesis messages now show the points really lost, so a player with 0 points no longer reads that they lost some.
- Fixed: the symbol or word at the start of a chat message was always white instead of its color.
- No database or dependency changes.

**From 1.6.0 to 1.7.0**

- Replace `lang/`: new `target.*`, `nemesis.penalty` and `chicken.penalty` keys.
- New optional `Targets` section, off by default: extra points for killing the player ranked right above you. See [Targets](#targets).
- New `ChickenKillPenalty` point setting, `0` (off) by default, for players who kill chickens. See [Points](#points).
- Assists on a teammate no longer count. The game gives one to a player who hurt a teammate before an enemy killed them, and it used to add the `Assist` points.
- Stats are no longer loaded or saved when the server reports a SteamID that is not the player's own, so a mix-up during a map change does not give a player somebody else's stats. The log shows a `SteamID mismatch` warning. See [How players are identified](#how-players-are-identified).
- A player's kills no longer stop counting when, after a map change gave them another slot, somebody leaves from the one they had before.
- No database or dependency changes.

**From 1.5.2 to 1.6.0**

- Replace `lang/`: new `rank.change.*`, `announce.new_top1`, `topkda.*` and `topassist.*` keys.
- New `topkda` and `topassist` commands.
- New optional `RoundEnd` section, all off by default: refresh the ranks when a round ends, tell players when their position changes and announce a new #1. See [Round end](#round-end).
- New `TeamKillAssistPenalty` and `BombDefuseStart` point settings, both `0` (off) by default. See [Points](#points).
- New `IgnoreFireTeamKills` setting, off by default, to stop penalizing players whose teammates die in their fire.
- No database or dependency changes.

**From 1.5.1 to 1.5.2**

- `PruneInactiveDays` now accepts any value from `1` day in both `PruneMode` `Delete` and `Hide`. The default is still `35`. With `Delete`, players unseen for that many days are deleted for good, so pick the value with care.
- No `lang/`, database or dependency changes.

**From 1.5.0 to 1.5.1**

- `PruneInactiveDays` now accepts any positive value with `PruneMode` `Hide` (for example `7` for a weekly ranking of active players). With `Delete` the minimum is still `35`, because deleted players cannot be recovered.
- No `lang/`, database or dependency changes.

**From 1.4.1 to 1.5.0**

- Replace `lang/`: new `nearby.*` keys, and the leaderboard lines now use `top.value.points`, `top.value.kda`, `toptk.value` and `weapon.top.value` instead of the old `*.line.first` and `*.line.rest` keys. If you edited those texts, copy your changes to the new keys.
- The leaderboard menus (`top`, `toptime`, `toptk`, `topweapons`) are now colored: gold, silver and bronze for the podium. With `RankingMode` `Kda`, `top` now shows each player's KDA instead of their points.
- New optional `NearbyRanks` section. If you leave it alone the plugin registers `!points`; if another plugin on your server already uses `points`, rename it in `NearbyRanks.Commands` or set it to `[]`. See [Nearby ranks](#nearby-ranks-points-command).
- No database or dependency changes.

**From 1.4.0 to 1.4.1**

- No database, `lang/` or dependency changes.
- New optional `Cs2Tags` section (off by default, nothing changes if you leave it alone) that shows the rank position as the player's [Umbrella Tags](https://github.com/Ayrton09/UmbrellaTags-CS2) tag. See [Umbrella Tags integration](#umbrella-tags-integration).

**From 1.3.x to 1.4.0**

- Replace `lang/`: `rank.details` changed and new keys were added (`toptk.*`, `detail.teamkills`, `detail.teamkill_ratio`, `prune.hide_mode`).
- A `teamkills` column is added to `ur_cs2_player_stats` automatically on the first start. Existing players start at `0`, because older teamkills were never stored.
- New `PruneMode` setting. `Delete` is the default and behaves exactly as before; `Hide` keeps inactive players in the database and only hides them from the rankings. See [Persistence and maintenance](#persistence-and-maintenance).
- New `toptk` command with the leaderboard of the highest teamkill ratio.
- If several servers share one MySQL database, update all of them together: a 1.3.0 server does not write or reset `teamkills`.
- New `BotKillPoints` setting (default `true`, nothing changes). With `false`, killing a bot still counts the kill, headshot and weapon stats but is worth no points, and an assist on a bot kill is worth no points either. See [Points](#points).
- New `MySql.SslMode` setting (default `Preferred`, nothing changes). See [Database](#database).
- Round and match results (`TeamWin`, `TeamLossPenalty`, rounds and matches won or lost) now only count for players who were on a team when the freeze time ended. See [Points](#points).
- Stats are flushed when the server shuts down or restarts, not only on a plugin unload.
- `PruneInactiveDays` accepts at most `3650`. The prune now deletes in batches of 5000, so a huge backlog no longer times out. `PruneOnStartup` now leaves out the players who are already connected.
- The reset confirmation menu now starts on Cancel.
- Unknown `RankingMode`, `Top1Sound.PlaybackMode` or `MySql.SslMode` values log a warning and fall back to the default instead of stopping the plugin from loading.
- Several servers starting together against one MySQL database no longer collide while updating the tables.
- Built against CounterStrikeSharp `1.0.381`, it still loads on `1.0.380`. MySqlConnector was updated to 3.0.

**From 1.2.x to 1.3.0**

- No database, `lang/` or dependency changes.
- Four new point settings, all `0` (off) by default: `HostagePickUp`, `HostageKillPenalty`, `C4PickUp` and `C4DropPenalty`. Add them to your config to turn them on; see [Points](#points).

**From 1.1.x to 1.2.0**

- Requires CounterStrikeSharp `1.0.380` or newer.
- New `lang/` keys (`top.mode.points`, `top.mode.kda`): replace the folder.
- SQLite on Linux: the bundled native library now needs glibc 2.28 at most, so it runs inside the Steam Runtime 3 container.
- Out-of-range config values are clamped on load with a warning in the log; see the limits in [Configuration](#configuration).
- `Top1Sound` in `SoundEvent` mode no longer prepends `sound/` to the path; see [Top #1 sound](#top-1-sound).
- On servers that do not authenticate players through Steam, see [How players are identified](#how-players-are-identified).

**From 1.0.x to 1.1.x**

- The first start converts every Steam2 key (`STEAM_1:0:12345`) to SteamID64, in place and with the weapon stats, in one transaction. The log says how many players were migrated.
- **If several servers share one database, update all of them together.** A server still on an older version keeps writing Steam2 rows; those are left alone, with a warning in the log, when the player already has a SteamID64 row.
- New columns start at `0`, so the headshot percentage of players with older kills starts low and catches up as they play.

## Commands and console variable

### Players

Each command works as `!cmd`, `/cmd` (the `css_` console command) and as a plain chat word.

| Command | Description |
| --- | --- |
| `rank` | Show your position, points, K/D/A, KDA, playtime, headshot percentage, MVPs, teamkills and teamkill percentage |
| `top` | Open the points or KDA leaderboard |
| `toptime` | Open the playtime leaderboard |
| `topkda` | Open the leaderboard of the highest KDA, from `MinimumKillsRequired` kills. Same list as `top` when `RankingMode` is `Kda` |
| `topassist` | Open the leaderboard of the most assists |
| `toptk` | Open the leaderboard of the highest teamkill ratio (teamkills / kills), from `MinimumKillsRequired` kills |
| `topweapons` · `toparmas` | Open the per-weapon leaderboard menu |
| `resetrank` · `rrank` | Reset your own stats, with a confirmation prompt |
| `points` | Show the players ranked right above and below you, with points or KDA depending on `RankingMode`. The command name is set in `NearbyRanks.Commands` (see [Nearby ranks](#nearby-ranks-points-command)) |
| `target` · `nemesis` | Only with `Targets` on. Show your target or nemesis: rank, name, points between you and CT, T, spectator or offline. The names are set in `Targets` (see [Targets](#targets)) |

`rank`, `top`, `topkda`, `topassist`, `toptk`, `topweapons`, `resetrank`, `points`, `target` and `nemesis` answer "competitive ranking is disabled" while ranking is paused (see [Troubleshooting](#troubleshooting-and-faq)); `toptime` always works.

### Admins

Both require the `@css/root` permission and also work from the server console.

| Command | Description |
| --- | --- |
| `css_rank_status` | Print backend, session, cache and autosave diagnostics |
| `css_rank_prunenow` | Run the inactive-player prune immediately. Tells you when `PruneInactiveDays` is `0` instead of doing nothing silently. In `Hide` mode it only replies that nothing is deleted |

### Console variable

```cfg
css_rank_enabled 1
```

Setting it to `0` immediately pauses competitive rank tracking and closes the rank and weapon menus. Playtime tracking and `toptime` keep working.

## Menu controls

| Key | Action |
| --- | --- |
| `W` · `S` | Move selection |
| `A` · `D` | Previous / next page |
| `E` | Select |
| `R` | Back |
| `Jump` · `Duck` | Close |

Menus close automatically after 45 seconds of inactivity, and on death or team change.

## Configuration

Start from [`samples/UmbrellaRanked.mysql.sample.json`](samples/UmbrellaRanked.mysql.sample.json), which lists every setting. Out-of-range values are clamped on load and every adjustment is written to the server log as a warning. The "Limits" column lists what the plugin accepts.

### General

| Setting | Default | Limits | Description |
| --- | --- | --- | --- |
| `Enabled` | `true` | | Master switch for competitive ranking |
| `DatabaseMode` | `MySql` | `MySql` or `Sqlite` | Storage backend |
| `RankingMode` | `Points` | `Points` or `Kda` | How the leaderboards are ordered. An unknown value logs a warning and falls back to `Points` |
| `BotKillPoints` | `true` | | `false` makes kills and assists on bots worth no points. They still count in the kill, headshot, weapon and assist stats. What a human loses when a bot kills them does not change |
| `IgnoreFireTeamKills` | `false` | | With `true`, a teammate who dies in a molotov or incendiary fire is not a teamkill: no `TeamKillPenalty`, no `TeamKillAssistPenalty` and nothing in `toptk`. The victim's death still counts |
| `NotifyPenalties` | `false` | | With `true`, players get a private chat message every time they lose points, with the reason and the amount. See [Points](#points) |
| `MinimumKillsRequired` | `100` | at least `100` | Kills needed to appear in ranked lists and to get a position |
| `MinimumPlayersForStats` | `4` | at least `1` | Real players connected before competitive stats count |
| `DisabledRankMapPatterns` | surf / mg / bhop / jb / dr / deathrun | `*` wildcard | Map patterns where competitive ranking pauses. Matched against the full map name and its last path segment, case-insensitive |
| `CommandCooldownSeconds` | `3.0` | at least `0` | Per-player anti-spam delay |
| `AllowResetRank` | `true` | | Allow players to reset their own stats |
| `ResetRankCooldownDays` | `30` | at least `0` (`0` disables) | Cooldown between self-resets |
| `TopAnnouncementThreshold` | `5` | `0` to `500` (`0` disables) | Announce joining players ranked within this position |
| `LeaderboardLimit` | `50` | `1` to `500` | Rows fetched for the leaderboards (values of `0` or less reset to `50`) |
| `TopCacheSeconds` | `20.0` | `0` to `3600` (`0` disables caching) | Leaderboard cache lifetime |

### Nearby ranks (points command)

The `points` command shows you and the players ranked around you, in the same order and with the same positions as `top` and `rank`:

```
★ Players around you (Points)
▲ #11 Alpha - 1520 pts (+30)
► #12 Bravo - 1490 pts ◄
▼ #13 Charlie - 1475 pts (-15)
```

Players above you are marked with `▲` and players below with `▼`. The number in brackets is how far each one is from you, in points or in KDA depending on `RankingMode`.

The name of the command and the number of players shown are configurable:

```json
"NearbyRanks": {
  "Commands": [ "points" ],
  "Range": 1
}
```

| Setting | Default | Limits | Description |
| --- | --- | --- | --- |
| `Commands` | `["points"]` | each name 1 to 32 characters from `a-z`, `0-9` and `_` | Names of the command, without `css_`. Each one works as `!name`, `/name`, `css_name` and as a plain chat word. `[]` turns the command off. A leading `!`, `/` or `css_` is removed and names are lower-cased, each with a warning in the log. Empty, invalid, duplicate and reserved names are ignored with a warning |
| `Range` | `1` | `1` to `5` | Players shown above and below you. The list always has `2 * Range + 1` rows (fewer when there are not that many ranked players) and slides at the ends: the #1 sees the first `2 * Range + 1`, the last one sees the last `2 * Range + 1` |

Notes:

- The names of the other commands of this plugin and of CounterStrikeSharp (`rank`, `top`, `topkda`, `topassist`, `toptime`, `toptk`, `topweapons`, `toparmas`, `resetrank`, `rrank`, `rank_prunenow`, `rank_status`, `rank_enabled`, `plugins`, `admins_reload`, `groups_reload`, `admins_list`, `groups_list`, `overrides_list`, `overrides_reload`, `core_reload`, `lang`, `dump_leaks`, `dump_schema`, `tags_reload` and the digits `1` to `9`) are reserved.
- If another plugin registers the same `css_` name, both plugins answer. Rename it here or set `Commands` to `[]`.
- A chat message that is exactly one of these names runs the command and is not shown in chat, as with `rank` and `top`. Avoid common words such as `gg`.
- Changing the setting needs a plugin reload (`css_plugins reload umbrellaranked`).
- The cooldown, the minimum kills, `PruneMode` `Hide` and the "ranking disabled" rules are the same as for `rank`. A player below `MinimumKillsRequired` is told how many kills are missing.
- In the very unlikely case of two players tied on every stat and the same name, `rank` gives both the same position while `points` and `top` number them one after the other (ties are broken by SteamID).

### Round end

```json
"RoundEnd": {
  "UpdateRanks": false,
  "NotifyRankChange": false,
  "AnnounceNewTop1": false
}
```

| Setting | Default | Description |
| --- | --- | --- |
| `UpdateRanks` | `false` | Save every player and refresh the leaderboards about a second after each round ends, instead of waiting for `AutosaveIntervalSeconds` and `TopCacheSeconds` |
| `NotifyRankChange` | `false` | Tell a player, in private, when their position changed since the previous round |
| `AnnounceNewTop1` | `false` | Tell everybody when a connected player takes the #1 spot, and play the [Top #1 sound](#top-1-sound) |

- `NotifyRankChange` and `AnnounceNewTop1` need the saved positions, so turning on either of them also turns on the update.
- Only rounds that count for the ranking trigger it: not during warmup, with fewer than `MinimumPlayersForStats` players, or while ranking is paused.
- The first round after a player joins (or after the plugin loads) only records the positions, so messages start on the next one.
- The periodic autosave keeps running as usual.

### Targets

```json
"Targets": {
  "Enabled": false,
  "Multiplier": 3,
  "NemesisDeathPenalty": false,
  "Notify": true,
  "TargetCommands": [ "target" ],
  "NemesisCommands": [ "nemesis" ]
}
```

The player ranked right above you is your target, and the one right below you is your nemesis.

| Setting | Default | Limits | Description |
| --- | --- | --- | --- |
| `Enabled` | `false` | | Turn targets on. Needs `RankingMode` `Points`; with `Kda` it is disabled with a warning |
| `Multiplier` | `3` | `1` to `10` | Points for killing your target, bonuses included, and for assisting in their death are multiplied by this |
| `NemesisDeathPenalty` | `false` | | When your nemesis kills you, you also lose what the kill is worth (`Kill` plus its bonuses), on top of the normal death penalty. When they only assist, you also lose `Assist` |
| `Notify` | `true` | | Private messages: your rank, target and nemesis when they change, the points of a target kill and the extra points your nemesis cost you. With `NotifyPenalties` on, the nemesis message shows everything that death cost you |
| `TargetCommands` | `["target"]` | | Names of the command that shows your target, without `css_` or `!`. Same rules as `NearbyRanks.Commands`; `[]` disables it |
| `NemesisCommands` | `["nemesis"]` | | The same for your nemesis |

- Target and nemesis are the exact players above and below you, online or not. The automatic messages only name the ones who are on the server, while `target` and `nemesis` also show offline players, with their saved stats.
- They are assigned when a round ends and stay the same until the next one ends, so there are none in the first round after the plugin loads. A player who joins gets theirs at the end of that round.
- Turning it on also saves the stats when each round ends, like `RoundEnd.UpdateRanks`.
- Only ranked players (`MinimumKillsRequired`) have a target. Bots, teamkills and suicides never count.
- The target message already shows your rank, so it replaces the one of `RoundEnd.NotifyRankChange` in the rounds where you get both. Leave that one on to also hear about your position when neither of the two is on the server.
- A player who resets their rank loses their target and nemesis right away.

### Persistence and maintenance

| Setting | Default | Limits | Description |
| --- | --- | --- | --- |
| `AutosaveIntervalSeconds` | `120.0` | `0` or at least `10` | Periodic save interval. `0` disables the periodic save (disconnect, map end, unload and, with `RoundEnd.UpdateRanks`, the end of each round still save) |
| `PruneInactiveDays` | `35` | `0` or `1` to `3650` | Delete or hide (see `PruneMode`) players unseen for this many days. `0` disables both. With `Delete` the players are gone for good, so a short window also deletes regulars who skip a few days |
| `PruneMode` | `Delete` | `Delete` or `Hide` | `Delete` removes inactive players from the database. `Hide` keeps them and only leaves them out of `top`, `topkda`, `topassist`, `toptime`, `topweapons`, `toptk`, the join announcement and the position in `rank` |
| `PruneOnStartup` | `false` | | Run a prune when the plugin loads |
| `PruneCheckIntervalHours` | `6.0` | `0` or at least `0.1` | Scheduled prune interval. `0` disables the schedule |

Pruning never touches players who are currently connected, and clears the leaderboard cache when it removes rows.

In `Hide` mode the scheduled prune and `PruneOnStartup` do nothing, and a hidden player shows up again on their next save, as soon as they join and play. Because nothing is lost, `Hide` accepts short windows such as `7` days, so the rankings only show the players who played that week. An unknown `PruneMode` value logs a warning and falls back to `Delete`.

### Database

MySQL requires `Host`, `Database` and `Username`, otherwise the plugin refuses to load.

```json
"MySql": {
  "Host": "127.0.0.1",
  "Port": 3306,
  "Database": "umbrella_ranked",
  "Username": "user",
  "Password": "your-password",
  "ConnectionTimeoutSeconds": 15,
  "MinimumPoolSize": 0,
  "MaximumPoolSize": 50,
  "SslMode": "Preferred"
}
```

| Setting | Default | Limits |
| --- | --- | --- |
| `ConnectionTimeoutSeconds` | `15` | `0` resets to `15` |
| `MinimumPoolSize` | `0` | cannot exceed `MaximumPoolSize` |
| `MaximumPoolSize` | `50` | `0` resets to `50` |
| `SslMode` | `Preferred` | `None`, `Preferred`, `Required`, `VerifyCA` or `VerifyFull` |

`SslMode` is the TLS policy of the connection. `Preferred` (the default and the behavior of earlier versions) uses TLS when the server offers it and silently falls back to plain text otherwise. `Required`, `VerifyCA` and `VerifyFull` force TLS and refuse to connect without it, which is what you want when the database is on another host; the last two also validate the server certificate. An unknown value logs a warning and falls back to `Preferred`.

SQLite only needs a path, resolved relative to the plugin directory when it is not absolute.

```json
"Sqlite": {
  "FilePath": "data/umbrella_ranked.sqlite",
  "BusyTimeoutSeconds": 5,
  "UseWriteAheadLogging": true
}
```

| Setting | Default | Limits | Description |
| --- | --- | --- | --- |
| `FilePath` | `data/umbrella_ranked.sqlite` | not empty | Database file. The folder is created if missing |
| `BusyTimeoutSeconds` | `5` | `0` to `600` | How long a query waits for a locked database |
| `UseWriteAheadLogging` | `true` | | WAL journal mode |

### Top #1 sound

```json
"Top1Sound": {
  "PlaybackMode": "ClientCommand",
  "Value": "sounds/training/bell_normal.vsnd_c",
  "ResourcePath": "",
  "Volume": 0.3,
  "Pitch": 0.0
}
```

| `PlaybackMode` | Behaviour |
| --- | --- |
| `Disabled` | No sound |
| `ClientCommand` | Uses `playvol` on every player. Needs no precache. This is the default |
| `SoundEvent` | Emits a sound event from the world. The resource is precached at map load |

In `SoundEvent` mode the precached resource is `ResourcePath` exactly as written when it is set. Otherwise `Value` is precached only when it ends in `.vsnd_c` or `.vsndevts`, again exactly as written (no prefix is added, resource folders such as `sounds/` are part of the path). Any other `Value` is treated as a sound event name and has nothing to precache.

The recommended `SoundEvent` setup is a sound event file in `ResourcePath` (for example `soundevents/my_sounds.vsndevts`) and the name of an event defined in it in `Value`. A plain sound file path in `Value` gets precached, but emitting it as an event is not guaranteed to play; use `ClientCommand` for plain sound files.

### Umbrella Tags integration

Optional and off by default. When [Umbrella Tags](https://github.com/Ayrton09/UmbrellaTags-CS2) gives a player its `[Default]` tag, Umbrella Ranked can show the player's rank position on it, for example `Top 12` in the scoreboard clan tag slot, and optionally in front of their chat messages.

Requirements: **[Umbrella Tags](https://github.com/Ayrton09/UmbrellaTags-CS2)**. Umbrella Ranked talks to it through the cs2-tags API (`TagsApi`) that Umbrella Tags ships, which is why the config section, the status line and the log call it cs2-tags. The original cs2-tags (now archived) does not work: it lacks the API the integration needs, and the log says `too old`. Umbrella Ranked does not ship or reference any Umbrella Tags file. It finds the API at runtime, so a server without Umbrella Tags is not affected: with `Enabled` on and Umbrella Tags missing the plugin logs one warning and carries on.

```json
"Cs2Tags": {
  "Enabled": false,
  "ScoreTag": "Top {position}",
  "ChatTag": "",
  "MaxPosition": 0,
  "RefreshIntervalSeconds": 60.0
}
```

| Setting | Default | Range | Meaning |
| --- | --- | --- | --- |
| `Enabled` | `false` | | Turns the integration on. It is also turned off, with a warning, when `ScoreTag` and `ChatTag` are both empty |
| `ScoreTag` | `Top {position}` | any text | Text for the scoreboard tag. Empty leaves the scoreboard tag alone. CS2 shows it between brackets and drops a leading `#`, so `#{position}` would show as `[12]` |
| `ChatTag` | empty | any text | Text for the chat tag. Empty leaves the chat tag alone. It accepts the color codes Umbrella Tags accepts |
| `MaxPosition` | `0` | `0` or more | Only players at this position or better get a tag. `0` means everybody who is ranked |
| `RefreshIntervalSeconds` | `60.0` | `15` to `3600` | How often positions are read from the database. Events (a player finishing loading, `!rrank`, a prune) also ask for a refresh, but those are merged into one query every 5 seconds at most, and nothing is read while Umbrella Tags is not loaded |

`{position}` is replaced by the player's position (case insensitive). The templates are used exactly as written, spaces included.

Who gets a tag:

- Only players whose tag in Umbrella Tags is the `[Default]` one. A player with a tag of their own (by SteamID, by `#group` or by `@permission`) is never touched, and if they receive one while a rank tag is shown, the rank tag is taken back.
- Only players who are ranked (they have at least `MinimumKillsRequired` kills) and are inside `MaxPosition`.
- Bots get nothing, and Umbrella Tags does not tag players on `sv_lan` servers or servers started with `-insecure`, so there is nothing to show there either.

Behaviour to know about:

- Positions are the ones saved in the database, the same ones `!rank` shows. They are read every `RefreshIntervalSeconds`, and sooner after a player finishes loading, a reset or a prune (never more than one query every 5 seconds), so a tag can lag behind by up to `RefreshIntervalSeconds`, except after `!rank`, which updates the player's tag at once.
- When ranking is paused (`css_rank_enabled 0`, a map matching `DisabledRankMapPatterns`, or `Enabled` false), the rank tags are taken back and come back when ranking resumes.
- After `!rrank` (or a prune) the tag goes away at the next refresh if the player is no longer ranked.
- Unloading Umbrella Ranked takes its tags back. If Umbrella Tags is unloaded or hot reloaded, the integration notices on its own and applies the tags again once Umbrella Tags is back. `css_rank_status` shows the state in its `cs2-tags:` line.
- Another plugin that writes the same scoreboard or chat tag value wins: Umbrella Ranked notices that the value changed and leaves that player alone until they reconnect.
- A short window exists: if a player gets a tag of their own by a way other than `css_tags_reload`, `css_groups_reload` or `css_admins_reload` under their default names (for example renamed commands, or another plugin calling `ReloadTags`), the rank tag can stay visible until the next refresh, which is at most `RefreshIntervalSeconds` away.
- Replacing the `TagsApi.dll` of Umbrella Tags with a different version needs a server restart.

## Points

```json
{
  "Kill": 2,
  "HeadshotBonus": 1,
  "KnifeKillBonus": 3,
  "TaserKillBonus": 2,
  "Assist": 1,
  "DeathPenalty": 2,
  "SuicidePenalty": 3,
  "TeamKillPenalty": 5,
  "TeamKillAssistPenalty": 0,
  "Mvp": 1,
  "BombPlant": 2,
  "BombDefuseStart": 0,
  "BombDefuse": 3,
  "BombExplode": 3,
  "HostageRescue": 3,
  "HostagePickUp": 0,
  "HostageKillPenalty": 0,
  "C4PickUp": 0,
  "C4DropPenalty": 0,
  "ChickenKillPenalty": 0,
  "TeamWin": 1,
  "TeamLossPenalty": 1
}
```

Every value must be between `0` and `10000`; anything outside is clamped with a warning in the log. A player's total can never drop below `0`.

With the defaults above:

| Event | Attacker | Victim |
| --- | --- | --- |
| Normal kill | `+2` | `-2` |
| Headshot kill | `+3` | `-2` |
| Knife kill | `+5` | `-5` |
| Zeus / taser kill | `+4` | `-4` |
| Knife or zeus kill with a headshot | `+6` / `+5` | `-6` / `-5` |
| Suicide | none | `-5` (`DeathPenalty` + `SuicidePenalty`) |
| Teamkill | `-5` | no points lost, but the death still counts in their stats |
| Assist, except on a teammate | `+1` | none |
| Round MVP, bomb planted, defused or exploded, hostage rescued | the matching value | none |
| Round won or lost | `+1` for each player on the winning team, `-1` for each on the losing team | |

`IgnoreFireTeamKills` (a general setting, default `false`) takes fire out of the teamkill penalties. When a teammate dies in the fire, nobody is penalized. When somebody else kills that teammate, the player who only hurt them with fire does not pay `TeamKillAssistPenalty`; if they also hurt them with anything else, they do.

`BotKillPoints` (a general setting, default `true`) decides whether killing a bot pays. With `false` the kill, `HeadshotBonus`, `KnifeKillBonus` and `TaserKillBonus` are worth `0` for the attacker, and an assist on a bot kill is worth `0`, but the kill, headshot, weapon and assist counters still go up. A human killed by a bot loses points as usual.

Round and match results only count for players who actually played. When the freeze time ends the plugin remembers who is on the Terrorist or Counter-Terrorist team; at the end of the round only those players, and only while they are still on the same team, get the round points and the `rounds_won`, `rounds_lost`, `rounds_ct` and `rounds_t` stats. Switching to the winning team after dying, moving to spectator to dodge a loss, or joining late earns nothing. A match result (`matches_won`, `matches_lost`, `matches_tied`) only counts for players who played at least one round of the match on the team they finish on. If the plugin was loaded in the middle of a round or match there is nothing to compare against, so everybody on a team counts until the next round starts.

These values are `0` (off) by default. Set them to turn them on:

| Setting | Who | When |
| --- | --- | --- |
| `TeamKillAssistPenalty` | `-` the teammate who assisted a teamkill | Every teamkill where the game credits the assist to a teammate of the victim |
| `BombDefuseStart` | `+` the player who starts defusing the bomb | Once per player and round, so tapping the bomb again pays nothing. `BombDefuse` is added on top when the defuse is completed |
| `HostagePickUp` | `+` the player who picks up the hostage | Once per hostage and round, so picking the same hostage up again pays nothing |
| `HostageKillPenalty` | `-` the player who kills a hostage | Every hostage killed. Hostages only take damage with `mp_hostages_takedamage 1`, which is off by default in CS2 |
| `C4PickUp` | `+` the player who picks up the bomb | Once per player and round. The bomb handed out at spawn does not count |
| `C4DropPenalty` | `-` the player who drops the bomb | Every drop while alive. Dropping it by getting killed costs nothing |
| `ChickenKillPenalty` | `-` the player who kills a chicken | Every chicken killed with a gun, a knife or the zeus. Grenades, fire and the bomb are free. The player gets a chat message even with `NotifyPenalties` off |

`NotifyPenalties` (a general setting, default `false`) tells players in private, right when it happens, that they lost points: for dying, suicide, killing a teammate or assisting in it, killing a hostage, dropping the bomb and losing the round. There is one message per action with the total, for example `You killed yourself (-5 pts)`. Nothing is sent when no points were lost, either because that penalty is `0` or because the player had none left. To turn off only one of them, leave its text empty (`"penalty.death": ""`) in every `lang/` file you use.

Bomb pickups and drops during freeze time are ignored, so handing the bomb to a teammate before the round starts is free.

Bonuses stack for the attacker. For the victim, a normal or headshot kill costs just `DeathPenalty`, but a knife or zeus kill costs exactly what it gave the attacker, and that includes the `HeadshotBonus` when the kill was a headshot.

Stats are never counted during warmup, while fewer than `MinimumPlayersForStats` real players are connected, on blocked maps, or while `css_rank_enabled` is `0`.

## How players are identified

Stats are keyed by the player's **authorized** SteamID64, the one Steam has validated.

- A player who reaches the server before Steam has authorized them is loaded as soon as the authorization arrives. If it takes more than 60 seconds the log shows a warning and the player is not tracked meanwhile.
- The authorized SteamID must be the same one the player's own controller has. When they differ, the player is not loaded or saved, the log shows a `SteamID mismatch` warning with both IDs, and it is checked again every second. A player whose stats are already loaded keeps them.
- The unverified `SteamID` field is used as a fallback **only when `sv_lan` is `1`**, because a LAN server has no Steam authentication at all. On an internet server it is never trusted.
- Reconnects reuse the live session of the same SteamID, and a session of a player who left is kept only until its last save completes. When a player reconnects while their session is still in memory, nothing is loaded again and the join announcement for top players is **not** repeated. This is intentional.
- If loading a player's data from the database fails (for example the database is down), the plugin retries from the game thread with a growing delay of 15, 30, 60 and then every 120 seconds, and the player's stats stay untouched in the meantime. Until the load succeeds, commands answer that the data is still loading.

## Diagnostics

`css_rank_status` prints everything needed to tell a configuration problem from a database problem:

```text
[Umbrella Ranked] Status
Backend: Sqlite | Config: on | CVar: on | Competitive: on | Mode: Points
Map: de_dust2 | Map blocked: no
Prune: Delete | Inactive days: 35
Players: connected 12, loaded 12, loading 0, sessions 12
Pending saves: 3 | Autosave: on | Menus: 1
Top cache: 4 entries | TTL: 20s | Last refresh: 2026-08-27 01:14:02 UTC
Nearby: css_points | Range: 1
Round end: update on | Rank change messages: on | New top 1: on
Targets: on (x3), 12 assigned | Nemesis penalty: off
Penalty messages: off
cs2-tags: off
Last autosave OK: 2026-08-27 01:13:44 UTC | Last error: none
```

- **Competitive: off**: check `Enabled`, `css_rank_enabled` and `Map blocked`.
- **loaded** lower than **connected** for a long time: the backend is not answering or a player is not authorized yet; see `Last error` and the log.
- **Last error** set while **Last autosave OK** is stale: writes are failing and stats are only in memory.
- **Nearby**: the registered names of the `points` command (`off` when `NearbyRanks.Commands` is empty) and the range.
- **Targets**: how many connected players have one. It is `0` until the first round ends.
- **cs2-tags**: `off` (integration disabled), `missing` (Umbrella Tags is not installed), `too old` (an old cs2-tags instead of Umbrella Tags), `waiting for cs2-tags` (installed but not loaded right now) or `bound, applied N, positions M, last refresh T` (working).

The plugin logs to the normal CounterStrikeSharp logs in `addons/counterstrikesharp/logs/`.

## Troubleshooting and FAQ

**The plugin does not load and the log says `failed to initialize its ... backend`.**
There is no fallback on purpose. For MySQL check host, port, credentials, that the database exists and that the user can create tables. For SQLite check that the plugin folder is writable and that `sqlite/` shipped with the plugin.

**SQLite on Linux fails with `GLIBC_2.3x not found`.**
You are running an old plugin build or a system without the Steam Runtime 3 container. 1.2.0 ships a SQLite library that needs glibc 2.28 at most. Use the Steam Runtime 3 "sniper" environment (the default for CS2 dedicated servers) or a distribution with glibc 2.28 or newer.

**Kills do not count.**
In order of likelihood:
1. Warmup is running: nothing counts during warmup.
2. Fewer than `MinimumPlayersForStats` real players are connected. Bots do not count as players.
3. The map matches `DisabledRankMapPatterns`, or `Enabled` is `false`, or `css_rank_enabled` is `0`. `css_rank_status` shows `Competitive: off`.
4. The player's data has not loaded yet or the player has no authorized SteamID (see [How players are identified](#how-players-are-identified)); `css_rank_status` shows `loading` or a lower `loaded` count, and the log has a warning after 60 seconds.

**I have kills but I am not in `top` or `rank` shows "unranked".**
Players need at least `MinimumKillsRequired` kills (never less than `100`). The same limit applies to the Top announcement.

**I enabled `Cs2Tags` and I do not see my position.**
Check `css_rank_status`, the `cs2-tags:` line. `missing` or `too old` means Umbrella Tags is not there or an old cs2-tags is installed instead (see [Umbrella Tags integration](#umbrella-tags-integration)). If it says `bound`: you must be ranked (`MinimumKillsRequired` kills), be inside `MaxPosition`, have the `[Default]` tag (a tag of your own is never replaced), not be on an `sv_lan` server, and ranking must be on. The tag can take up to `RefreshIntervalSeconds` to appear; `!rank` shows it at once.

**`rank` says the data is still loading.**
The load runs in the background right after the player joins, and a failed load is retried automatically (see above). If it never finishes, the database is unreachable: read `Last error` in `css_rank_status`.

**Can I change the texts or the colors of the messages?**
Yes, in `lang/*.json`. Chat messages accept color names such as `{lightred}`, `{gold}` or `{white}` instead of the `\u0007` codes: `"{lightred}You died {white}(-{0} pts)"`. Keep `{0}`, `{1}`... as they are, and reload the plugin afterwards. A name that does not exist is shown in the message as you wrote it. The menus have their own fixed colors. Keep a copy of your files, because updates replace `lang/`.

**Can two servers share the ranking?**
Yes, with MySQL. Give them the same database, update every server to the same plugin version, and keep `MinimumKillsRequired` equal.

**Can I reset a player or the whole ranking?**
Players can reset themselves with `!resetrank` (subject to `AllowResetRank` and `ResetRankCooldownDays`); playtime is preserved. There is no command to wipe everyone: clear the two `ur_cs2_` tables in the database.

**What happens to unsaved stats on unload or crash?**
The final flush on unload waits at most 30 seconds. If the database does not answer in that time, whatever was not saved is lost (the log says so). A map-end flush that does not finish is not lost: it is retried by the next autosave. A server crash loses at most the stats since the last save.

## Database schema

Two tables, both using the fixed `ur_cs2_` prefix:

| Table | Contents |
| --- | --- |
| `ur_cs2_player_stats` | One row per player (columns below) |
| `ur_cs2_weapon_stats` | One row per player and weapon: `kills`, `headshots`. Weapon names are at most 64 characters |

| Column | Meaning |
| --- | --- |
| `steamid` | SteamID64 as text, for example `76561197960265928` |
| `name` | Last known name |
| `kills`, `deaths`, `assists`, `points` | Ranking stats |
| `headshots`, `mvps` | Headshot kills and round MVP awards |
| `teamkills` | Teammates killed (a teammate bot counts); not included in `kills` |
| `rounds_won`, `rounds_lost` | Rounds that ended with the player on the winning or the losing side |
| `rounds_ct`, `rounds_t` | Rounds the player finished as CT or as T |
| `matches_won`, `matches_lost`, `matches_tied` | Match results, taken from the final score (a surrender counts as a loss for the team that surrendered) |
| `playtime` | Seconds on the server, which powers `toptime` |
| `last_seen`, `last_reset` | Unix timestamps |

Rounds and matches are only counted while competitive ranking is active, never during warmup, and not at all in free-for-all modes (`mp_teammates_are_enemies 1`), where the T and CT sides mean nothing.

Resetting a rank clears every stat and the weapon stats but **preserves playtime**. Pruning deletes inactive players from both tables (in `Hide` mode nothing is deleted, the rows are only left out of the lists). Both clear the leaderboard cache.

## Building from source

```bash
dotnet build -c Release
```

Output lands in `bin/Release/net10.0/`. The SQLite native libraries for Windows and Linux are copied into `sqlite/` automatically.

<details>
<summary><b>Project layout</b></summary>

```text
UmbrellaRanked/
  Config/     configuration model and enums
  Core/       sessions, ranking, autosave, playtime, cooldowns
  Data/       repositories, SQL dialects, schema initialization
  Menus/      WASD menu system
  Models/     records and DTOs
  Utils/      Steam ID conversion and input sanitization
  lang/       translations
  samples/    example configs
```

| File | Responsibility |
| --- | --- |
| `UmbrellaRankedPlugin.cs` | Lifecycle, commands, game events, menus, announcements, config limits |
| `Core/RankService.cs` | Load, save and reset orchestration, leaderboard caching |
| `Core/PlayerSessionService.cs` | Live session tracking, identity resolution and reconnect safety |
| `Core/AutosaveService.cs` | Non-overlapping autosaves and flushes |
| `Menus/WasdMenuService.cs` | WASD menu rendering and input |
| `Data/*Repository.cs` | MySQL and SQLite repositories (Dapper, fully parameterized) |
| `Data/SchemaInitializer.cs` | Table, column and index creation, Steam2 migration |

</details>

<details>
<summary><b>Behaviour notes</b></summary>

- Competitive stats only count once `MinimumPlayersForStats` real players are connected; playtime always counts.
- Blocked map patterns pause competitive ranking only; playtime and `toptime` keep working.
- Player stats are held in memory during a session and written by the autosave, on disconnect, on map end and on unload.
- The map-end and unload flushes are bounded (10 and 30 seconds), so an unreachable database cannot stall the game thread. After a map-end timeout the unsaved stats stay in memory and the next autosave retries them; after an unload timeout they are lost.

</details>

## License

Released under the [MIT License](LICENSE).
