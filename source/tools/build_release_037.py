"""Build the Offline DAoC 0.37b playable package (plus the 0.37 edition files).

    python build_release_037.py --snapshot <1:1 copy of the CLAUDE VERSION folder>
                                --repo <this repository> --edition-game-dll <0.37 client without the Sluaghbinder patches>
                                --out <new staging folder>

The package is the CLAUDE VERSION 1:1 except for these, per the owner:
  * the player's own local account (no account.txt; the launcher makes one per install and the
    server creates it on the first ENTER REALM). No account, character or bot of the developer's ships.
  * the player's own bots (empty saved world; bots are created from the launcher),
  * default launcher settings (bot goals, GM off, 1x XP, zero-bot start, fresh client profile),
  * a DEFAULT world: every keep, battleground keep and relic with its original owner and level and every keep door
    whole (release-world-defaults.json), whatever the developer's test runs captured or broke,
  * no developer diagnostics or graphics experiments: no DXVK (d3d9.dll / dxvk.conf), no diagnostics switch files
    (*.on / *.off), no heap dumps, logs, backups or "before-" copies.
Builds that differ from the snapshot on purpose: GameServer.dll (edition switch) and the
launcher (portable account, per-install client profile, the 0.37c new-client mode). Everything else is copied byte for
byte and hash-verified. The snapshot is only read, never changed.

The 0.37 "no custom class" edition is two swap-in files under editions/: a database with
classes/enable_sluaghbinder = False (plus no Sluaghbinder trainer, wisp or class skill rows)
and a game.dll that is the 0.37b client without its two Sluaghbinder patches (class label, race links), so the
Hibernian Mauler slot is disabled as in v0.32 while the classic war map, red quest markers and the QUEST GUIDE
button work the same. It is the v0.32 client with patch_bounty_map_client.py, patch_quest_marker_range_client.py,
patch_classic_warmap_client.py and patch_quest_journal_button_client.py applied, in that order (the same file as 0.35).

World data checks (the release fails if one is off): the Darkness Falls raid spawns match
darkness_falls_raid_event_mobs.json exactly (Princess Nahemah, High Lord Saeor and High Lord Oro moved off their daises),
every quest kill target in set_quest_target_respawns.ledger.json respawns within 300 seconds, the relic pad needs 8,
and the navmesh road, seam and pocket files are present. Every Crafting 2.0 table (EconomyTables.All, read from the
server source) must be in progress-policy.json and is checked empty in both editions' worlds, so no played economy ships;
so is the hired companions' table (offline_hired_companions, read from mode165/HiredCompanions165.cs). So must every
"Bots as people" table (BotPeopleTables.All, read from bots/autonomous/BotPeopleTables.cs): they name the developer's
bots (their skill, the places they know, their milestones, the raid mechanics they have seen).
With --uthgard-drops, Uthgard's period drop tables (owner 2026-11-21) are added for the monsters the clean world has
no loot for (uthgard_drops_content.py; its report is written beside the build report), before the 0.37 edition's
database is copied, so both editions carry them. Without it the build says so and adds none.
Every Living Server switch ships at its release value (release-server-settings.json: every feature on, owner 2026-11-16;
diagnostics, the classic crafting rules and the epic encounter options off), written as both Value and DefaultValue so a
later changed default still reaches the row, and checked in both editions' worlds.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import sqlite3
import xml.etree.ElementTree as ET
from contextlib import closing
from datetime import datetime, timezone
from pathlib import Path

EDITION_GAME_DLL_SHA256 = "f55ed6b068e22ce8e1106871c2fad6ee10c18390bbb8b5dc772219ad8c8b83bb"
SLUAGH_GAME_DLL_SHA256 = "e1d471bb19108610ab9c8ca77dd41af40afe716685b03f4cdeda88c05678463b"
DOTNET_VERSION = "10.0.11"
CLIENT_PROFILE = "OfflineDAoC036"
SLUAGH_MOBS = ("sluaghbinder_trainer_tir_na_nog", "sluaghbinder_bound_wisp_tir_na_nog")
# The world's own starting guilds; any other guild was made by a player (or a test) and never ships.
STARTER_GUILDS = ("62d4d73a-bb6b-4c5d-9d5e-2664c3fe0284", "1631acab-4626-496f-a96e-48da87d75a89", "c9b97783-7041-4fd5-9919-52f73189c0a8")
RELIC_PAD_REQUIREMENT = "8"
QUEST_RESPAWN_SECONDS = 300

# Personal or run-state files that are never part of a public world.
EXCLUDED_DIRS = {"logs", "backups", "dxvk-staging", "deployment-backups", "keep-relic-reset-backups", "progress-backups",
                 "screenshots", ".git", "testresults", "dumps"}
EXCLUDED_NAMES = {"account.txt", "rvr-world.json", "bot-goals.json", "bot-world.json", "bot-world.request", "bot-ai-delay.json",
                  "realm-events.request.json", "realm-events.result.json", "realm-event-records.sqlite3",
                  "realm-event-records.sqlite3-wal", "realm-event-records.sqlite3-shm", "errorlog.txt",
                  "debug.log", "chat.log", "user.dat", "unins000.exe", "unins000.dat", "uninstdaoc.exe",
                  # DXVK stays in the developer's own install only (owner 2026-10-14)
                  "d3d9.dll", "dxvk.conf", "game.dll_d3d9.log",
                  # diagnostics switches (their code paths stay off without these files)
                  "memory-census.on", "gc-snapshots.on", "gen2-collect.on", "gc-diagnostics.off", "detailed-logs.on", "detailed-logs.off",
                  # Host for Friends' run state on the host's PC (Living Server 1.2): firewall scripts with local paths
                  "host-for-friends.json", "host-for-friends-firewall.cmd", "host-for-friends-firewall-remove.cmd"}
EXCLUDED_SUFFIXES = (".log", ".dmp", ".gcdump", ".bak", ".sqlite3.db", ".sqlite3.db-wal", ".sqlite3.db-shm",
                     ".sqlite3.db-journal")
# Must never be anywhere in the runtime that ships (checked after the copy).
FORBIDDEN_SUFFIXES = (".on", ".off", ".dmp", ".gcdump", ".log")
FORBIDDEN_NAMES = {"d3d9.dll", "dxvk.conf", "account.txt", "claude_test_account.txt", "dev_mode.txt"}
REQUIRED_FILES = ("server/navmesh/roads.json", "server/navmesh/seams.json", "server/navmesh/pockets.json",
                  "server/GameServer.dll", "server/CoreServer.exe", "client-opendaoc/app/game.dll", "OfflineDAoC.exe")


def sha(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def include(relative: Path) -> bool:
    parts = [part.lower() for part in relative.parts]
    if any(part in EXCLUDED_DIRS or "before-" in part or "pre-route-" in part for part in parts[:-1]):
        return False
    name = parts[-1]
    if parts[0] == "data":
        return False                      # the world database is rebuilt below
    return name not in EXCLUDED_NAMES and "before-" not in name and not name.endswith(EXCLUDED_SUFFIXES)


def copy_tree(source: Path, target: Path, keep=lambda rel: True) -> dict[str, str]:
    copied = {}
    for path in sorted(source.rglob("*")):
        if not path.is_file():
            continue
        relative = path.relative_to(source)
        if not keep(relative):
            continue
        destination = target / relative
        destination.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(path, destination)
        copied[relative.as_posix()] = sha(path)
    return copied


def check_runtime_files(runtime: Path):
    """Nothing personal, diagnostic or experimental ships; the navigation data does."""
    bad = [p.relative_to(runtime).as_posix() for p in runtime.rglob("*") if p.is_file() and (
        p.name.lower() in FORBIDDEN_NAMES or p.name.lower().endswith(FORBIDDEN_SUFFIXES) or "before-" in p.name.lower())]
    assert not bad, f"files that must not ship: {bad[:20]}"
    missing = [name for name in REQUIRED_FILES if not (runtime / name).is_file()]
    assert not missing, f"required files missing: {missing}"


def clean_world(database: Path, policy: dict, defaults: dict) -> dict:
    """Empty every saved/progress table and restore the default world and launcher settings."""
    con = sqlite3.connect(database)
    con.execute("PRAGMA foreign_keys=OFF")
    tables = {row[0] for row in con.execute("SELECT name FROM sqlite_master WHERE type='table'")}
    cleared = []
    extra = ["FactionAggroLevel"]   # per-character standings (clean_slate.py clears them too)
    # The optional tables (bot memory of the player, nemeses, firsts, lines and scenes heard, rage quits) are saved
    # progress too: 0.35 cleared them, and 0.37 must (they name the developer's own characters).
    for table in policy["ProgressTables"] + policy.get("OptionalProgressTables", []) + policy["ClearTables"] + extra:
        if table in tables and table not in {"Guild", "GuildRank"}:
            con.execute(f'DELETE FROM "{table}"')
            cleared.append(table)
    # Starting guild definitions and ranks are world data; their earned state is not.
    con.execute("UPDATE Guild SET RealmPoints=0,BountyPoints=0,Bank=0,MeritPoints=0,Webpage='',Email='',"
                "Motd='',oMotd='',HaveGuildHouse=0,GuildHouseNumber=0")
    marks = ",".join("?" * len(STARTER_GUILDS))
    con.execute(f"DELETE FROM GuildRank WHERE GuildID NOT IN ({marks})", STARTER_GUILDS)
    con.execute(f"DELETE FROM Guild WHERE GuildID NOT IN ({marks})", STARTER_GUILDS)
    con.execute("UPDATE DBHouse SET OwnerID='',GuildName='',GuildHouse=0,HasConsignment=0,KeptMoney=0,Model=0,Name='' "
                "WHERE COALESCE(OwnerID,'')<>''")
    # The default frontier: every keep (frontier, battleground, portal) with its original owner and level and no claim,
    # every keep door whole, every relic home - whatever the developer's runs captured or broke.
    for keep_id, keep in defaults["Keep"].items():
        changed = con.execute("UPDATE Keep SET Realm=?,Level=?,ClaimedGuildName='' WHERE KeepID=?",
                              (keep["Realm"], keep["Level"], int(keep_id))).rowcount
        assert changed == 1, f"keep {keep_id} {keep['Name']}"
        if "BaseLevel" in keep:  # a battleground keep: its bracket's top + 2 (BattlegroundKeepLevels, 2026-11-19)
            con.execute("UPDATE Keep SET BaseLevel=? WHERE KeepID=?", (keep["BaseLevel"], int(keep_id)))
    for door_id, door in defaults["Door"].items():
        changed = con.execute("UPDATE Door SET Health=?,State=? WHERE Door_ID=?",
                              (door["Health"], door["State"], door_id)).rowcount
        assert changed == 1, f"door {door_id}"
    con.execute("UPDATE Relic SET Realm=OriginalRealm,LastRealm=OriginalRealm WHERE OriginalRealm IN (1,2,3)")
    con.execute("UPDATE ServerProperty SET Value='1' WHERE lower(`Key`) IN ('xp_rate','bot_xp_rate')")
    con.execute("UPDATE ServerProperty SET Value='True' WHERE lower(`Key`)='allow_auto_account_creation'")
    con.execute("INSERT OR REPLACE INTO offline_local_options(Key,Value) VALUES('MakeMeGM','false')")
    # Public zero-bot start: the player creates bots from the launcher buttons.
    con.execute("UPDATE offline_population_settings SET Value='0' WHERE Key='ActiveTarget'")
    con.execute("UPDATE offline_population_settings SET Value='true' WHERE Key='PopulationEnabled'")
    con.execute("UPDATE offline_population_settings SET Value='15',Description='First third within five minutes; "
                "full requested roster by fifteen minutes.' WHERE Key='StartupRampMinutes'")
    con.execute("UPDATE offline_runtime_status SET ServerState='Stopped',ServerPid=0,ActiveBots=0,WarmBots=0,"
                "ColdBots=0,ServerMemoryMb=0,TickP95Ms=0,AiWorkQueue=0") if "offline_runtime_status" in tables else None
    set_edition(con, True)
    for table in cleared:
        con.execute("DELETE FROM sqlite_sequence WHERE name=?", (table,)) if "sqlite_sequence" in tables else None
    for stat in ("sqlite_stat1", "sqlite_stat4"):
        if stat in tables:
            con.execute(f"DELETE FROM {stat}")
    con.commit()
    con.execute("PRAGMA journal_mode=DELETE")
    con.execute("VACUUM")
    con.execute("ANALYZE")
    con.commit()
    report = verify_clean(con, policy, defaults)
    con.close()
    return report


def economy_tables(repo: Path) -> list[str]:
    """EconomyTables.All, read from the server's own declaration (craft/economy/EconomyTables.cs): the saved-progress
    tables of Crafting 2.0 (bot types, crafters, craft orders, the price index, the economy ledger, crafters' customers)."""
    source = (repo / "source/server/GameServer/craft/economy/EconomyTables.cs").read_text(encoding="utf-8")
    constants = dict(re.findall(r'public const string (\w+) = "(\w+)";', source))
    names = re.search(r"string\[\] All = \[([^\]]*)\]", source)
    assert names, "EconomyTables.All not found in EconomyTables.cs"
    tables = [constants[name.strip()] for name in names.group(1).split(",") if name.strip()]
    assert tables, "EconomyTables.All is empty"
    return tables


def hired_companion_tables(repo: Path) -> list[str]:
    """The hired companions' saved-progress table, read from the server's own declaration
    (mode165/HiredCompanions165.cs): a character's companions, which own items and coin, so a played roster never ships."""
    source = (repo / "source/server/GameServer/mode165/HiredCompanions165.cs").read_text(encoding="utf-8")
    tables = re.findall(r'\[DataTable\(TableName = "(\w+)"\)\]', source)
    assert tables, "no DataTable in HiredCompanions165.cs"
    return tables


def bot_people_tables(repo: Path) -> list[str]:
    """BotPeopleTables.All, read from the server's own declaration (bots/autonomous/BotPeopleTables.cs): the saved-progress
    tables of "Bots as people" (docs/BOTS-AS-PEOPLE-1.2.md: skill, places, milestones, raid mechanics seen)."""
    source = (repo / "source/server/GameServer/bots/autonomous/BotPeopleTables.cs").read_text(encoding="utf-8")
    constants = dict(re.findall(r'public const string (\w+) = "(\w+)";', source))
    names = re.search(r"string\[\] All = \[([^\]]*)\]", source)
    assert names, "BotPeopleTables.All not found in BotPeopleTables.cs"
    tables = [constants[name.strip()] for name in names.group(1).split(",") if name.strip()]
    assert tables, "BotPeopleTables.All is empty"
    return tables


def check_policy_covers(policy: dict, tables: list[str]):
    """Every saved-progress table the server declares is emptied by clean_world (it reads progress-policy.json), so no
    played economy ships: a table missing from the policy stops the build before anything is copied."""
    emptied = set(policy["ProgressTables"]) | set(policy.get("OptionalProgressTables", [])) | set(policy["ClearTables"])
    missing = [table for table in tables if table not in emptied]
    assert not missing, f"saved-progress tables not in progress-policy.json, so a played world would ship them: {missing}"


def verify_tables_empty(con: sqlite3.Connection, tables: list[str]) -> dict:
    """Each table holds no row (a table the world does not have yet holds none either); the counts go in the report."""
    present = {row[0] for row in con.execute("SELECT name FROM sqlite_master WHERE type='table'")}
    report = {}
    for table in tables:
        if table not in present:
            report[table] = "absent"
            continue
        rows = con.execute(f'SELECT COUNT(*) FROM "{table}"').fetchone()[0]
        assert rows == 0, f"{table} still has {rows} row(s): played progress would ship"
        report[table] = 0
    return report


def release_server_settings(repo: Path) -> dict:
    """The Living Server switches every release world ships with (source/tools/release-server-settings.json)."""
    settings = json.loads((repo / "source/tools/release-server-settings.json").read_text(encoding="utf-8"))["Settings"]
    assert settings and all(isinstance(v, str) for v in settings.values()), "release-server-settings.json: Settings"
    return settings


def ship_server_settings(con: sqlite3.Connection, settings: dict) -> dict:
    """Each switch's row gets its release value as Value and DefaultValue (the server's mark of an untouched default, so
    LivingServerSettingsUpgrade can still move it in a later build), whatever the developer's install had: their own
    choices, a diagnostics switch they turned on, or a launcher row (DefaultValue empty). A key without a row stays
    without one: the server writes its code default (the same value, test_release_server_settings.py) at the first start."""
    report = {}
    for key, value in settings.items():
        changed = con.execute("UPDATE ServerProperty SET Value=?, DefaultValue=? WHERE lower(`Key`)=lower(?)",
                              (value, value, key)).rowcount
        report[key] = value if changed else "no row (server default)"
    con.commit()
    return report


def verify_server_settings(con: sqlite3.Connection, settings: dict) -> dict:
    """Every switch row present holds its release value, untouched (Value and DefaultValue)."""
    rows = {k.lower(): (v, d) for k, v, d in con.execute("SELECT `Key`, Value, DefaultValue FROM ServerProperty")}
    wrong = {key: rows[key.lower()] for key, value in settings.items()
             if key.lower() in rows and rows[key.lower()] != (value, value)}
    assert not wrong, f"Living Server switches not at their release value (Value, DefaultValue): {wrong}"
    return {"checked": sum(key.lower() in rows for key in settings), "without_row": sum(key.lower() not in rows for key in settings)}


def set_edition(con: sqlite3.Connection, enabled: bool):
    value = "True" if enabled else "False"
    columns = [row[1] for row in con.execute("PRAGMA table_info(ServerProperty)")]
    exists = con.execute("SELECT COUNT(*) FROM ServerProperty WHERE `Key`='enable_sluaghbinder'").fetchone()[0]
    if exists:
        con.execute("UPDATE ServerProperty SET Value=? WHERE `Key`='enable_sluaghbinder'", (value,))
        return
    row = {"Category": "classes", "Key": "enable_sluaghbinder",
           "Description": "Allow the custom Hibernian Sluaghbinder class (player creation, autonomous bots and helpers). "
                          "False leaves only the Classic + SI classes.",
           "DefaultValue": "True", "Value": value,
           "LastTimeRowUpdated": datetime.now(timezone.utc).strftime("%Y-%m-%d %H:%M:%S"),
           "ServerProperty_ID": "enable_sluaghbinder"}
    names = [name for name in columns if name in row]
    con.execute(f"INSERT INTO ServerProperty ({','.join('`'+n+'`' for n in names)}) VALUES ({','.join('?'*len(names))})",
                [row[name] for name in names])


def verify_clean(con: sqlite3.Connection, policy: dict, defaults: dict) -> dict:
    assert con.execute("PRAGMA quick_check").fetchone()[0] == "ok"
    for table in policy["ProgressTables"] + policy.get("OptionalProgressTables", []) + policy["ClearTables"] + ["FactionAggroLevel"]:
        if table in {"Guild", "GuildRank", "offline_local_options", "offline_runtime_status"}:
            continue
        exists = con.execute("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=?", (table,)).fetchone()[0]
        if exists:
            assert con.execute(f'SELECT COUNT(*) FROM "{table}"').fetchone()[0] == 0, table
    assert con.execute("SELECT COUNT(*) FROM Account").fetchone()[0] == 0, "an account would ship"
    assert con.execute("SELECT COUNT(*) FROM DOLCharacters").fetchone()[0] == 0, "a character would ship"
    assert con.execute("SELECT COUNT(*) FROM offline_world_bots").fetchone()[0] == 0, "a bot would ship"
    guilds = {r[0] for r in con.execute("SELECT GuildID FROM Guild")}
    assert guilds == set(STARTER_GUILDS), f"a player-made guild would ship: {guilds - set(STARTER_GUILDS)}"
    assert not {r[0] for r in con.execute("SELECT DISTINCT GuildID FROM GuildRank")} - set(STARTER_GUILDS), "guild ranks of a player guild"
    settings = dict(con.execute("SELECT Key,Value FROM offline_population_settings"))
    assert settings["ActiveTarget"] == "0" and settings["PopulationEnabled"] == "true", settings
    assert settings["StartupRampMinutes"] == "15", settings
    assert con.execute("SELECT Value FROM offline_local_options WHERE Key='MakeMeGM'").fetchone()[0] == "false"
    assert con.execute("SELECT Value FROM ServerProperty WHERE lower(`Key`)='allow_auto_account_creation'").fetchone()[0] == "True"
    keeps = {str(k): (realm, level, claim) for k, realm, level, claim in
             con.execute("SELECT KeepID,Realm,Level,COALESCE(ClaimedGuildName,'') FROM Keep")}
    assert set(keeps) == set(defaults["Keep"]), "the keep list differs from release-world-defaults.json"
    for keep_id, keep in defaults["Keep"].items():
        assert keeps[keep_id] == (keep["Realm"], keep["Level"], ""), f"keep {keep_id} {keep['Name']}: {keeps[keep_id]}"
    with_base = {k: v for k, v in defaults["Keep"].items() if "BaseLevel" in v}
    base_levels = dict(con.execute("SELECT KeepID,BaseLevel FROM Keep")) if with_base else {}
    for keep_id, keep in with_base.items():
        assert base_levels[int(keep_id)] == keep["BaseLevel"], f"keep {keep_id} {keep['Name']}: base level {base_levels[int(keep_id)]}"
    doors = {d: (h, s) for d, h, s in con.execute("SELECT Door_ID,Health,State FROM Door")}
    assert set(doors) == set(defaults["Door"]), "the door list differs from release-world-defaults.json"
    for door_id, door in defaults["Door"].items():
        assert doors[door_id] == (door["Health"], door["State"]), f"door {door_id}"
    assert con.execute("SELECT COUNT(*) FROM Relic WHERE Realm<>OriginalRealm OR LastRealm<>OriginalRealm").fetchone()[0] == 0
    return {"quick_check": "ok", "population": settings, "keeps": len(keeps), "doors": len(doors),
            "enable_sluaghbinder": con.execute("SELECT Value FROM ServerProperty WHERE `Key`='enable_sluaghbinder'").fetchone()[0]}


def add_uthgard_drops(database: Path, pipeline_data, old_db, out: Path):
    """Uthgard's period drops for the monsters the clean world has no loot for (uthgard_drops_content.py). It runs
    before the 0.37 edition's database is copied from this one, so both editions' worlds carry the same rows, and
    make_patch.py's world update takes them to existing worlds."""
    if pipeline_data is None:
        print("Uthgard drops: NOT added (no --uthgard-drops; docs/UTHGARD-DROPS.md)", flush=True)
        return None
    print("Adding Uthgard's period drops...", flush=True)
    import sys
    sys.path.insert(0, str(Path(__file__).resolve().parent))   # python -I leaves the script's folder off the path
    import uthgard_drops_content as udc
    try:
        report = udc.run(pipeline_data, database, old_db, apply=True)
    except udc.Refused as error:
        raise SystemExit(f"Uthgard drops refused: {error}")
    (out.parent / f"{out.name}-uthgard-drops-report.json").write_text(json.dumps(report, indent=1), encoding="utf-8")
    print(udc.summary(report), flush=True)
    return {"counts": report["counts"], "warnings": report["warnings"], "refused": len(report["refused"]),
            "item_names_missing": len(report["items_missing"])}


def check_world_data(database: Path, repo: Path) -> dict:
    """The raid and quest data fixes made outside the C# code ship with the world."""
    con = sqlite3.connect(database.as_uri() + "?mode=ro", uri=True)
    manifest = json.loads((repo / "source/server/GameServer/bots/autonomous/data/darkness_falls_raid_event_mobs.json")
                          .read_text(encoding="utf-8"))
    for row in manifest["rows"]:
        spawn = con.execute("SELECT X,Y,Z FROM Mob WHERE Mob_ID=?", (row["id"],)).fetchone()
        assert spawn is not None and list(spawn) == row["spawn"], \
            f"Darkness Falls raid spawn {row['name']} ({row['id']}) does not match the raid manifest: {spawn}"
    ledger = json.loads((repo / "tools/claude-version/set_quest_target_respawns.ledger.json").read_text(encoding="utf-8"))
    slow = [mob for mob in ledger["rows"]
            if (con.execute("SELECT RespawnInterval FROM Mob WHERE Mob_ID=?", (mob,)).fetchone() or [10**9])[0] > QUEST_RESPAWN_SECONDS]
    assert not slow, f"quest kill targets respawning slower than {QUEST_RESPAWN_SECONDS} s: {slow[:10]}"
    pad = con.execute("SELECT Value FROM ServerProperty WHERE `Key`='relic_players_required_on_pad'").fetchone()
    assert pad is not None and pad[0] == RELIC_PAD_REQUIREMENT, f"relic pad requirement {pad}"
    con.close()
    return {"darkness_falls_raid_spawns": len(manifest["rows"]), "quest_respawn_rows": len(ledger["rows"]),
            "relic_players_required_on_pad": pad[0]}


def no_custom_class_database(source: Path, target: Path) -> dict:
    target.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(source, target)
    con = sqlite3.connect(target)
    set_edition(con, False)
    removed_mobs = con.execute(f"DELETE FROM Mob WHERE Mob_ID IN ({','.join('?'*len(SLUAGH_MOBS))})", SLUAGH_MOBS).rowcount
    removed_specs = con.execute("DELETE FROM ClassXSpecialization WHERE ClassID=63").rowcount
    con.commit()
    con.execute("VACUUM")
    con.commit()
    assert con.execute("PRAGMA quick_check").fetchone()[0] == "ok"
    assert con.execute("SELECT Value FROM ServerProperty WHERE `Key`='enable_sluaghbinder'").fetchone()[0] == "False"
    assert removed_mobs == len(SLUAGH_MOBS), removed_mobs
    con.close()
    # #848 (owner decision 2A): the normal edition's world, checked as a whole (one switch row, False; no spawns; no
    # class-63 characters or gamebots). The server's own default for the switch stays True, so this row must ship.
    import sys
    sys.path.insert(0, str(Path(__file__).resolve().parent))   # python -I leaves the script's folder off the path
    import check_release_edition
    edition_problems = check_release_edition.check_world(target)
    if edition_problems:
        raise SystemExit("The 0.37 edition world is not the normal edition: " + "; ".join(edition_problems))
    return {"removed_mobs": removed_mobs, "removed_class_specializations": removed_specs, "edition_check": "ok"}


def set_auto_account_creation(config: Path):
    text = config.read_text(encoding="utf-8-sig")
    old = "<AutoAccountCreation>False</AutoAccountCreation>"
    if old in text:
        config.write_text(text.replace(old, "<AutoAccountCreation>True</AutoAccountCreation>"), encoding="utf-8")
    assert "<AutoAccountCreation>True</AutoAccountCreation>" in config.read_text(encoding="utf-8-sig")


# The shipped server listens on this PC only and never asks the router to open ports (Living Server 1.1.2, audit
# 2026-11-03): the server's own defaults are the same since 1.1.2. A player who hosts friends changes them on purpose.
NETWORK_DEFAULTS = {"IP": "127.0.0.1", "UdpIP": "127.0.0.1", "EnableUPnP": "False", "DetectRegionIP": "False"}
LOOPBACK = {"127.0.0.1", "localhost", "::1"}
# Every serverconfig.xml in a runtime folder the server may start from.
SHIPPED_CONFIGS = ("server/config/serverconfig.xml", "server/win-x64/config/serverconfig.xml", "server/lib/config/serverconfig.xml")


def set_network_defaults(config: Path):
    """Sets the bind addresses to 127.0.0.1 and UPnP off in place, keeping the file's encoding and line endings."""
    raw = config.read_bytes()
    bom = raw.startswith(b"\xef\xbb\xbf")
    text = raw[3:].decode("utf-8") if bom else raw.decode("utf-8")
    newline = "\r\n" if "\r\n" in text else "\n"
    for tag, value in NETWORK_DEFAULTS.items():
        text, count = re.subn(rf"<{tag}>[^<]*</{tag}>", f"<{tag}>{value}</{tag}>", text)
        if count == 0:
            indent = re.search(r"([ \t]*)<Port>", text)
            text = text.replace("</Server>", f"{indent.group(1) if indent else '  '}<{tag}>{value}</{tag}>{newline}</Server>", 1)
    text = clear_hosting(text)
    config.write_bytes((b"\xef\xbb\xbf" if bom else b"") + text.encode("utf-8"))
    check_network_defaults(config)


def check_network_defaults(config: Path):
    """The shipped config can't be reached from another computer and doesn't use UPnP."""
    server = ET.parse(config).getroot().find("Server")
    assert server is not None, f"{config}: no <Server> element"
    values = {tag: (server.findtext(tag) or "").strip() for tag in NETWORK_DEFAULTS}
    assert values["IP"] in LOOPBACK, f"{config}: <IP> is {values['IP']!r}; the release must listen on 127.0.0.1 only"
    assert values["UdpIP"] in LOOPBACK, f"{config}: <UdpIP> is {values['UdpIP']!r}; the release must listen on 127.0.0.1 only"
    assert values["EnableUPnP"].lower() == "false", f"{config}: <EnableUPnP> is {values['EnableUPnP']!r}; it must be False"
    assert values["DetectRegionIP"].lower() == "false", f"{config}: <DetectRegionIP> is {values['DetectRegionIP']!r}; it must be False"
    check_not_hosting(config, server)
    return values


# Living Server 1.2 (Host for Friends): a release never ships a host password or a router address of the developer's.
HOSTING_EMPTY = {"HostPasswordHash": "", "PublicIP": "auto"}


def check_not_hosting(config: Path, server=None):
    """No host password and no PublicIP but "auto" (or none) in a shipped config."""
    if server is None:
        server = ET.parse(config).getroot().find("Server")
    password = (server.findtext("HostPasswordHash") or "").strip()
    public = (server.findtext("PublicIP") or "").strip()
    assert password == "", f"{config}: <HostPasswordHash> is set; a release must not ship a host password"
    assert public.lower() in ("", "auto"), f"{config}: <PublicIP> is {public!r}; a release must not ship one"


def clear_hosting(text: str) -> str:
    """Empties a HostPasswordHash and resets a PublicIP to auto, where the file has them."""
    for tag, value in HOSTING_EMPTY.items():
        text = re.sub(rf"<{tag}>[^<]*</{tag}>", f"<{tag}>{value}</{tag}>", text)
    return text


def shipped_configs(runtime: Path) -> list[Path]:
    found = [runtime / name for name in SHIPPED_CONFIGS if (runtime / name).is_file()]
    assert found, f"no serverconfig.xml under {runtime}"
    return found


def check_shipped_configs(runtime: Path) -> dict:
    """Run by this build and again by assemble_release_037.py on the finished package."""
    return {config.relative_to(runtime).as_posix(): check_network_defaults(config) for config in shipped_configs(runtime)}


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--snapshot", type=Path, required=True)
    parser.add_argument("--repo", type=Path, required=True)
    parser.add_argument("--edition-game-dll", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    # Uthgard's period drop tables (owner 2026-11-21), from the new client's pipeline data (only on the owner's PC)
    parser.add_argument("--uthgard-drops", type=Path,
                        help="the new client's pipeline/data folder: adds Uthgard's drops to the release world "
                             "(uthgard_drops_content.py --apply; docs/UTHGARD-DROPS.md)")
    parser.add_argument("--uthgard-old-db", type=Path, help="the new client's old DB, for drop items the world lacks")
    args = parser.parse_args()
    snapshot, repo, out = args.snapshot.resolve(), args.repo.resolve(), args.out.resolve()
    if out.exists():
        raise SystemExit(f"{out} exists; refusing to overwrite a staging folder")
    if sha(args.edition_game_dll) != EDITION_GAME_DLL_SHA256:
        raise SystemExit("The edition game.dll is not the patched client without the Sluaghbinder patches")
    live_runtime = snapshot / "runtime"
    if sha(live_runtime / "client-opendaoc/app/game.dll") != SLUAGH_GAME_DLL_SHA256:
        raise SystemExit("The snapshot client is not the Sluaghbinder client this release expects")
    policy = json.loads((repo / "source/tools/DAoCLivingServer.ProgressImport/progress-policy.json").read_text())
    defaults = json.loads((repo / "source/tools/release-world-defaults.json").read_text(encoding="utf-8"))
    # Crafting 2.0 (1.2): the economy's saved-progress tables must all be emptied (AGENTS.md, protect player data).
    economy = economy_tables(repo)
    # Hired companions (1.2 branch): their table is checked empty with the economy's.
    economy += hired_companion_tables(repo)
    check_policy_covers(policy, economy)
    # Bots as people (1.2): every table naming the developer's bots must be emptied too.
    bot_people = bot_people_tables(repo)
    check_policy_covers(policy, bot_people)
    # Living Server 1.2 (owner 2026-11-16): every feature ships on, whatever the developer's install had.
    server_settings = release_server_settings(repo)

    print("Copying the runtime (personal, diagnostic and run-state files excluded)...", flush=True)
    runtime = out / "runtime"
    copied = copy_tree(live_runtime, runtime, include)

    print("Building the clean world database...", flush=True)
    database = runtime / "data/opendaoc.sqlite3.db"
    database.parent.mkdir(parents=True, exist_ok=True)
    with sqlite3.connect((live_runtime / "data/opendaoc.sqlite3.db").as_uri() + "?mode=ro", uri=True) as src, \
            sqlite3.connect(database) as dst:
        src.backup(dst)
    world = clean_world(database, policy, defaults)
    with closing(sqlite3.connect(database)) as con:
        world["economy_tables"] = verify_tables_empty(con, economy)
        world["bot_people_tables"] = verify_tables_empty(con, bot_people)
        world["server_settings"] = ship_server_settings(con, server_settings)
        world["server_settings_check"] = verify_server_settings(con, server_settings)
    world["uthgard_drops"] = add_uthgard_drops(database, args.uthgard_drops, args.uthgard_old_db, out)
    world_data = check_world_data(database, repo)

    set_auto_account_creation(runtime / "server/config/serverconfig.xml")
    for config in shipped_configs(runtime):
        set_network_defaults(config)
    network = check_shipped_configs(runtime)
    (runtime / "client-opendaoc/app/paths.dat").write_bytes(f"[paths]\r\nsettings={CLIENT_PROFILE}".encode("ascii"))

    print("Installing the release server and launcher builds...", flush=True)
    server_build = repo / "source/server/Release/lib"
    replaced = {}
    for folder in ("server", "server/lib", "server/win-x64"):
        for name in ("GameServer.dll", "GameServer.pdb"):
            target = runtime / folder / name
            if target.exists():
                shutil.copy2(server_build / name, target)
                replaced[f"{folder}/{name}"] = sha(target)
    launcher_build = repo / "source/tools/DAoCLivingServer.Launcher/bin/Release/net10.0-windows"
    for name in ("OfflineDAoC.dll", "OfflineDAoC.exe", "OfflineDAoC.pdb", "OfflineDAoC.deps.json",
                 "OfflineDAoC.runtimeconfig.json"):
        shutil.copy2(launcher_build / name, runtime / name)
        replaced[name] = sha(runtime / name)
    check_runtime_files(runtime)

    print("Bundling the .NET runtime...", flush=True)
    dotnet = Path(os.environ.get("ProgramFiles", r"C:\Program Files")) / "dotnet"
    bundled = out / "tools/dotnet"
    for sub in (f"host/fxr/{DOTNET_VERSION}", f"shared/Microsoft.NETCore.App/{DOTNET_VERSION}",
                f"shared/Microsoft.WindowsDesktop.App/{DOTNET_VERSION}", f"shared/Microsoft.AspNetCore.App/{DOTNET_VERSION}"):
        copy_tree(dotnet / sub, bundled / sub)
    for name in ("dotnet.exe", "LICENSE.txt", "ThirdPartyNotices.txt"):
        if (dotnet / name).exists():
            shutil.copy2(dotnet / name, bundled / name)

    # The progress importer is added by assemble_release_037.py, with the docs and source.

    print("Building the 0.37 no-custom-class edition files...", flush=True)
    edition = out / "editions/0.37-no-custom-class"
    no_class = no_custom_class_database(database, edition / "runtime/data/opendaoc.sqlite3.db")
    with closing(sqlite3.connect(edition / "runtime/data/opendaoc.sqlite3.db")) as con:
        no_class["economy_tables"] = verify_tables_empty(con, economy)
        no_class["server_settings_check"] = verify_server_settings(con, server_settings)
    (edition / "runtime/client-opendaoc/app").mkdir(parents=True, exist_ok=True)
    shutil.copy2(args.edition_game_dll, edition / "runtime/client-opendaoc/app/game.dll")

    report = {
        "built_utc": datetime.now(timezone.utc).isoformat(),
        "snapshot": str(snapshot),
        "runtime_files_copied": len(copied),
        "world": world,
        "world_data": world_data,
        "network_defaults": network,
        "no_custom_class_edition": no_class,
        "replaced_on_purpose": replaced,
        "copied_hashes": copied,
    }
    (out.parent / f"{out.name}-build-report.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps({k: v for k, v in report.items() if k != "copied_hashes"}, indent=2), flush=True)


if __name__ == "__main__":
    main()
