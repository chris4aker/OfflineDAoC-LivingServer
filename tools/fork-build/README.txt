DAOC - LIVING SERVER                       (github.com/chris4aker/OfflineDAoC-LivingServer)
===========================================================================================

Living Server for the base game (also on games of the older Sluaghbinder and new-client
editions) makes the world feel like a live 2003 server. It replaces the server (GameServer.dll and,
from 1.1.2, its libraries CoreBase, CoreDatabase and CoreServer) and the launcher
(DAoCLivingServer.exe from 1.2.3, with its Living Server tab; the game's OfflineDAoC.exe becomes a
copy that opens it, so the game's start file and your shortcuts keep working).
Credits: CREDITS.md in the repository and the launcher's About.

ALWAYS ON (the bots' own game, nothing to switch):
  - the endgame runs itself: each realm raids its dragon, its epic dungeon, Summoner's Hall,
    Darkness Falls and nine raid dungeons on a schedule; a wiped raid regroups and tries again
    with the Epic Special Forces; warbands open keep sieges and defenders answer them
  - safer, smarter bots: they walk around monsters far above them, remember where they keep
    dying, and level in their classic zones first
  - talking to bots by name: /send <bot> gets an answer, /invite <name> and /target <name> work
    on nearby bots, and bots read short chat ("ty", "lol", "inc") and answer like a player
  - a dead bot's corpse stays where it fell until it releases
  - fixed game files: Hall of the Corrupt's navmesh (Lord Gildas's room) and, with the new client, eight
    keep and hall gates whose portcullis never rose in the new client and the new client's quest
    marker script (the NPC of your current quest step was coloured as if the quest were in
    progress elsewhere) (see INSTALL)
  - with the new client, 14 more new-client scripts from the base game's final code: abilities (Sprint,
    Stealth ...) drag onto the quickbar; a Stealth row in the Abilities window, /stealth and
    /hide; SELL in the merchant window (APPRAISE stays hidden: it needs the 1.2
    MMOEngine.dll); one PLAY click enters the world once; names hide behind walls; fog per
    region; flickering casting hands; arrow / bolt / poison info. Untested in game so far.
    What is held back and why: docs\CLIENT-SCRIPTS-1.2.md

ON BY DEFAULT (each has its switch in the launcher -> Living Server tab; since 1.2 every Living
Server feature is on by default, and only diagnostics and test switches stay off):
  - Bot guilds .................... docs\BOT-GUILDS.md
  - Bot personalities, voices
    and /faction debates .......... docs\BOT-PERSONALITIES.md
  - Server life: bots remember
    you, grats, server firsts,
    rezzes, frontier alarms,
    nemeses, breaks,
    linkdeads and body
    language ...................... docs\LIVING-SERVER.md
  - Camelot Herald (a news page; button in the Living Server tab)

YOUR CHOICE (launcher -> Living Server tab):
  - XP rate by level range ........ docs\XP-BY-LEVEL-RANGE.md
    Off with INSTALL.cmd until you pick Suggested or Custom; Setup's first install picks
    Suggested unless you untick that option. (The suggested values keep levels 1-34 worth
    playing and compress the 35-50 grind: you 3x / 5x / 12x, bots 1.5x / 2.5x / 6x for
    levels 1-19 / 20-34 / 35-50.)
  - The classic rule options (power halving, crafting's secondary caps, classic quality and
    losses) and the epic encounter options not yet played through stay off.
  - The bot schedule (by your PC's clock or by sessions) is off by default since 1.2.1, so the
    whole roster is online (owner 2026-11-21). Pick Real clock or Session in the tab.

Known issues and what hasn't been tested in game yet: docs\KNOWN-ISSUES.md

INSTALL
-------
1. Close the server, the launcher and the game.
2. Put this folder INSIDE your game folder (the folder with START OFFLINE DAOC.cmd).
3. Double-click INSTALL.cmd. If Windows warns about an unknown app: More info -> Run anyway.

The installer checks that the game is the base game this build is made for (or a game of the older
Sluaghbinder or new-client edition; the new client's launcher in new-client\runtime is replaced too), refuses while anything is running, backs up
every file it replaces (runtime\server\deployment-backups\fork-build-<time>) and checks every
copy. It also puts three settings helpers in tools\claude-version and these docs in
docs\fork-build-<name>.

Before it replaces anything it also backs up your world database (runtime\data\opendaoc.sqlite3.db
and its -wal/-shm files) into that backup folder's data\ folder and checks the copy. The newest 3
installs keep their database copy. ROLLBACK.cmd never puts the database back (that would undo your
play since). To restore one by hand, see BACKUPS below.

It also fixes a few game files in place (listed in content-patches.json). It changes a file only
if it is exactly the released one, checks the result, and backs the original up first; a file
that was changed by something else is left alone and named in the output. ROLLBACK.cmd and
PREPARE-FOR-UPDATE.cmd put the originals back. Among them are the base game's own readme and
release notes (READ ME FIRST.txt, README.md and the files in docs): Living Server's versions
replace them, so the folder describes the game you have now.

The loading screen is Living Server's own and is the exception. The installer puts the Living
Server loading screen over the base game's or over an earlier Living Server one (1.1); any other
loading screen is left alone. ROLLBACK.cmd puts back the earlier Living Server loading screen
when that is what it replaced, but never the base game's: after a first install the Living Server
one stays. PREPARE-FOR-UPDATE.cmd leaves it too (the base game's update doesn't touch it).

Check: start the game as usual. The server log shows a line like
  FORK_BUILD name=1.2 commit=... bot_guilds=on ... bot_voices=on ... living=memory,grats,...
(a switch you turned off in the tab shows as off there).

Had an earlier Social Expansion build? Just run INSTALL.cmd: your
characters, bots, bot guilds, bot memory and settings stay where they are.

Coming from 0.36 with an earlier build installed? The base game's update applies only to the
released 0.36 files, and it tells the game's version by the launcher, so:
  1. Put this folder in the game folder and double-click PREPARE-FOR-UPDATE.cmd here. It puts the
     released 0.36 server and launcher back from the installer's backups and checks each one.
  2. Update the game with its downloader (choose 1, Update). Your saves stay where they are,
     the Living Server's tables and settings included.
  3. Double-click INSTALL.cmd in this folder.
This build refuses a 0.36 game.
If you made a fresh install instead and brought your progress over, the game's transfer leaves out
the Living Server's own tables (bot guilds, bot memory, heard lines). Bot guilds are on by
default, so before the first server start copy them from the old game folder:
  python tools\claude-version\carry_social_tables.py --from "C:\path\to\old\game" --apply

CHANGING THE SWITCHES
---------------------
The features are on after the install: a world from an earlier build moves to the new defaults
once, only for a switch it still holds at the old default the server wrote; a switch you set in
the Living Server tab stays as you set it.

A fresh world has no bots: add some with the + Lv.1 / + Lv.50 buttons on the launcher's main
screen first (a realm needs 8 bots of level 5 or higher before it forms a bot guild).

Open the launcher as usual (START OFFLINE DAOC.cmd) and go to the Living Server tab. With the
server stopped, untick what you don't want, pick the XP-by-level rates (Off, Suggested or Custom) and
click Save settings. They apply the next time you start the server. ALL OFF switches everything off.
The server life switches are only in the tab (no scripts).

The same switches as scripts, for those who prefer a command line (server closed; Python 3):
  python tools\claude-version\set_xp_by_level.py --player "1-19:3;20-34:5;35-50:12" --bots "1-19:1.5;20-34:2.5;35-50:6" --apply
  python tools\claude-version\set_xp_by_level.py --off --apply
  python tools\claude-version\set_bot_guilds.py --on --apply
  python tools\claude-version\set_bot_guilds.py --off --apply
  python tools\claude-version\set_bot_social.py --all on --apply
  python tools\claude-version\set_bot_social.py --all off --apply

Without --apply they only show what they would change. All of them back up the database first.

UNDO
----
Turning a feature off: untick it in the Living Server tab (or ALL OFF), Save settings, restart
the server.

If you used bot guilds: turning them off keeps their guilds, alliances and claimed keeps in your
world. To remove them (server and game closed; Python 3), in your game folder:
  python tools\claude-version\set_bot_guilds.py --purge
  python tools\claude-version\set_bot_guilds.py --purge --apply
The first shows what it would change; the second does it, after backing up the database.
Your characters in a bot guild go back to their realm's starting guild; your own guilds stay.

Uninstalling: close everything and double-click ROLLBACK.cmd. It puts back exactly the files the
install replaced or fixed (server, launcher, game files), except that the Living Server loading
screen stays (see above). If you installed more than one build,
run it once per build. The new database tables and settings stay; the original server ignores them.

BACKUPS
-------
While the server runs it copies your world once a day to
  runtime\data\backups\opendaoc-<date>-<time>-daily.sqlite3.db   (time in UTC; the last 7 are kept)
INSTALL.cmd also copies it before each install to
  runtime\server\deployment-backups\fork-build-<time>\data\
To restore a copy: close the launcher, game and server. In runtime\data, rename opendaoc.sqlite3.db
to keep it and delete opendaoc.sqlite3.db-wal and -shm if present. Copy the backup in as
opendaoc.sqlite3.db (an installer copy's -wal file too, renamed to match), then start the server.
The log line DB_INTEGRITY ... result=ok confirms it.

BEFORE THE NEXT BASE GAME UPDATE
--------------------------------
Double-click PREPARE-FOR-UPDATE.cmd first. It puts the released server, launcher and game files
back so the update can apply (the Living Server loading screen stays), then install the Living
Server build for that version.

DON'T install this build on any other release of the base game (older or newer): it would
change that release's server. The installer refuses it.

BUILD-INFO.txt names the build, the git commit and the SHA-256 of the files.
