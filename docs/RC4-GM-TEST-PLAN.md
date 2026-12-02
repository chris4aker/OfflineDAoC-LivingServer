# rc.4 GM test plan (a Claude-driven session on the owner's PC)

This plan is for an agent that drives the **original game client** on the owner's PC through screenshots and the
keyboard. It plays one GM test character through the rc.4 items (merged since `v1.2.3-rc.3`, #870-#925), then leaves it
idle overnight. Every scenario names the commands to type, what to watch on screen and which log row confirms it. The
log is judged afterwards by `rc_checklist.py --checklist rc4` (the last section). The rows behind each check are in
`source/tools/rc4-checklist.json`. Every command below is registered in the server code (a test in
`source/tools/tests/test_rc_checklist.py` checks this).

Results from this session are **in-game results for build rc.4 only**. Report them apart from tests, with the
`FORK_BUILD` commit (AGENTS.md, "Be honest in reports").

## 0. Safety rules (read first, keep all night)

**Permission gate (AGENTS.md, "Don't start or deploy without permission"):**
- **Ask the owner first, in this session, for each of these:**
  - installing rc.4 into the test folder;
  - starting or stopping the test folder's server;
  - turning on **Make Me a GM** (the server must be stopped for it);
  - any change to the test world's settings (section 1, step 3).
- Note each go-ahead in the session notes: the time and what was allowed. Without one, wait and ask.
- **Never touch the owner's main install**: not its server, not its launcher, not its files.
- Only one server can use port 10300. If another server holds it, stop and ask; never stop it yourself.

**Where:**
- **Test install only.** rc.4 goes in its own test folder (RELEASE-TRAIN.md, tier 2), never over the main install.
  - Before every step, check that the launcher's title and folder are the test folder's.
- **The character is a GM on that test install.** **Make Me a GM** applies to this PC's own account only. Use a new
  level-50 character of the realm under test, made for this session.

**Allowlist: type only these commands.** They are exactly the ones this plan uses:
- **Moving and watching:** `/tele`, `/fly`, `/gmstealth`, `/gloc`, `/online`, `/relics`, `/mobs`.
- **Your group:**
  - `/spawn`, `/disband`, `/camp`, `/follow`, `/buff`;
  - `/order` (attack, assist, hold, regroup, camp, follow, rally);
  - `/hire` with `list` or `spec` only, which open read-only windows.
- **Marking:** `/rvrodd`, `/odd`.
- **Raids:** `/epictest` with `list`, `status`, and `start <event> era` under owner decision 136A (below and
  scenario 5).
- **Your own character, read-only:** `/player info`, `/player location`.
- **Crafting and the economy, read-only:** `/lscraft` with `craft`, `ledger`, `commission`, `wtb` or `crafter <name>`
  (scenario 9). It only reads: nothing changes by looking.
- **Any other command, GM or not, needs the owner's go-ahead first**, even one that looks harmless.

**Never type these** (examples of what the allowlist already excludes; they edit the world or the database, grant
abilities, or act on other characters):
- **World building and editing:**
  - `/keep`, `/keepguard`, `/keepcomponent`, `/door`, `/mob`, `/npc`, `/object`, `/merchant`, `/path`;
  - `/zonepoint`, `/teleport`, `/siegeweapon`, `/gmrelic`, `/gmrelicpad`, `/minorelic`, `/removehouse`;
  - `/addbind`, `/addhookpoint`, `/area`, `/zone`, `/zonebonus`, `/weather`;
  - `/genuniques`, `/setsalvage`, `/xmob`, `/mobfaction`, `/spammob`, `/item`, `/clearinventory`.
- **Abilities, skills and stats:** `/cast`, `/heal`, `/harm`, `/resetability`, `/speclock`, `/crafting`, `/speed`,
  `/level`.
- **Other characters and accounts:** `/player` (except `info` and `location`), `/jump`, `/ban`, `/mute`, `/kick`.
- **Server control:** `/serverproperties`, `/shutdown`, `/freeze`, `/plvl`, `/account`, `/refresh`, `/unloadxmldb`,
  `/code`, `/dfowner`, `/fixnpcspawn`.
- **`/epictest`** with `reset`, `stop`, `sweep`, `familiarity`, `latecall`, `gather` or `front`.

**Owner decision 136A (2026-12-01, on #934):**
- `/epictest start <event> era` is allowed only when that raid doesn't start on its own within an hour of the
  session start.
- One forced raid at a time, and never with `reset` or `stop`.
- The plan uses the plain form, without `nohub`. That form moves the raid's reserved bots straight to its realm's hub,
  where a raid musters, so the muster and the regroups the rc.4 checks read run as in a natural raid. The walk to the
  hub doesn't happen, so a forced raid says nothing about travel to the hub. `nohub` would leave the raiders
  scattered, and the muster rows wouldn't be comparable.

**Play is fine.** Picking up a relic, fighting, grouping and summoning helpers are play: the test is about them.

**Keep the PC usable:**
- The launcher starts the client **borderless fullscreen**: it writes `fullscreen_windowed=1` into `[main]` of the
  client profile's `user.dat`. Don't switch the client to exclusive fullscreen in its options. In borderless mode,
  Alt+Tab and the Windows key reach the desktop at once, with no display-mode change.
- Answer no modal dialog you didn't expect. Close a client window with Esc, never with a click on "Quit" or
  "Exit to desktop". Don't open the client's options except to check the display mode.
- Never click outside the client window while a chat line is open: the keystrokes would go to another app.
- Before each scenario, take one screenshot to confirm the client still has focus and the chat line is closed.
- Type a command this way: Enter (opens the chat line), the command, Enter. Check the chat window for the reply.

**Stay connected:**
- GMs aren't idle-kicked: the server's idle kick only applies to normal players.
- If the client closes, freezes or shows the login screen (link-dead):
  1. Wait 30 s. The server keeps a link-dead character for a short while.
  2. Press **Play** in the launcher and pick the same character.
  3. Type `/gloc` to confirm where you are.
  4. Note the time in the session notes. A `CLIENT_HANDSHAKE` row marks the reconnect.
- If the server window closed, don't restart it: stop and report the time. A crash is a result.

**Read the log live:** in PowerShell, with no admin rights and no writes:

```powershell
$log = "<test folder>\runtime\server\logs\server.log"
Get-Content $log -Wait -Tail 0 | Select-String 'GROUP_CAMP|GROUP_RALLY|RELIC_|Critical error'
```

Change the pattern for each scenario. Ctrl+C stops it. Note each confirming row's time. A bot's name in a row
(`bot=`, `carrier=`) is the `/tele <name>` target.

**Stop the live tail (Ctrl+C) before the overnight park.** `Get-Content -Wait` can hold `server.log` open across the
midnight archive. Overnight, use a one-shot read instead:
`Select-String -Path $log -Pattern 'SERVER_MEMORY' | Select-Object -Last 1`.

## 1. Before the session (15 min)

1. Note the build: the first `FORK_BUILD` line of `server.log` (name `1.2.3`, the rc.4 commit) and the clock time.
2. Population: the launcher's **+ Lv.50** in each realm (Ctrl: +100) to field RvR and raids, and **+ Lv.20** for
   Thidranki. Size it to the PC (start small).
3. **Raid diagnostics (#828, for the taunt counts), with the owner's go-ahead:**
   - The `RAID_ROLE_TOTALS ... taunts= heldMs=` rows are written only with the server property `raid_diagnostic_rows`
     on. It is off in a Setup install; #644 decision c says on in test runs, never in player installs.
   - **Recommended for this test install: on.** It is logging only and changes no fight.
   - Main turns it on with the test server stopped, as `docs/RAID-ATTEMPT-ROWS.md` ("The diagnostics switch") says, and
     notes it.
   - If the owner says no, leave it off: the checklist's `828-taunt-counts` line then reads NOT SEEN, which is expected.
4. Log in. Type `/gloc`, `/online` and `/relics`, and take a screenshot of the replies.
   - **Recipe audit (#977):** a minute or two after the server starts, the recipe catalog writes its audit once. Read it:
     `Select-String -Path $log -Pattern 'CRAFT_RECIPE_AUDIT|CRAFT_RECIPE_BROKEN|CRAFT_WORLD_AUDIT|AUTONOMOUS_CRAFT_CATALOG'`.
     Note the `CRAFT_RECIPE_AUDIT skill="all"` line (its `valid=` and `hidden=`), the number of `CRAFT_RECIPE_BROKEN`
     lines, and the four `CRAFT_WORLD_AUDIT` lines (`masters=` per realm). A `CRAFT_RECIPE_AUDIT failed:` line is a FAIL:
     copy its stack from `error.log` into the session notes.
5. Type `/gmstealth off` and make sure `/fly` is off. The scenarios say when to use each.

**Checkpoint A:** a screenshot of the character in game, and the `FORK_BUILD` line noted.

## 2. Scenarios, in order

Times are the plan's estimates. If a scenario doesn't happen in its window, note "not seen" and go on. The overnight
log may still show it.

### Scenario 1. Camp, follow, rally and group orders (30 min) - #846, #898, #667

- **Bots:** `/spawn` helpers (also hired companions and gamebots in a group you lead).
- **Where:** a PvE field of your realm with level-45+ monsters (`/mobs 45`, then `/tele mob <name>`).

Steps:
1. `/spawn cleric`, `/spawn armsman` and `/spawn wizard` (Albion; use your realm's classes, see `/spawn`). Wait until
   all three stand beside you.
2. `/camp`. **Watch:** the reply in chat, and the bots stop. **Log:** `GROUP_CAMP call=set`.
3. Walk about 1,500 units away (`/gloc` before and after). **Watch:** the bots stay at the camp.
4. Pull one monster back to the camp (attack it, run back). **Watch:** the bots fight it within 700 of the camp and
   heal you. Screenshot the fight.
5. `/camp` again where you stand. **Log:** `GROUP_CAMP call=moved`.
6. `/camp off`. **Watch:** the bots come back to you. **Log:** `GROUP_CAMP call=ended`. On the original client,
   `/follow` may follow your target instead: use `/camp off` or `/order follow` if it does.
7. `/order attack` on a target, `/order assist`, `/order hold`, `/order regroup`: one each, a fight apart.
   **Watch:** they go in, assist, stop, and come back.
8. Rally:
   1. Walk away from the bots about 3,500 units, or `/tele mob <name>` to another camp in the same region.
   2. `/order rally`. **Watch:** a bot 3,000 or more away is brought to your side; the others walk.
      **Log:** `GROUP_RALLY call=rally`.
   3. Attack a monster and `/order rally` in the fight. **Watch:** it is refused.
      **Log:** `GROUP_RALLY call=refused`.
   4. `/order rally` twice within 30 s. **Watch:** the second waits for the cooldown.
9. `/disband` to end the group.

**Screenshots:** the camp holding while you are away, the rally reply, the refusal.

### Scenario 2. Relic pickup and right-click handover (30-60 min, when a relic raid runs) - #862

- **Bots:** autonomous gamebots of your realm.

Steps:
1. Find a carrier. Watch the log for `RELIC_PICKUP ... bot=True` (pattern `RELIC_`); its `carrier=` is the bot.
   `/relics` shows where each relic is.
2. Watch first:
   1. `/tele <carrier>`, then `/fly` to watch from above, invisible and invulnerable.
   2. **Watch:** the carrier glows and walks home with an escort.
   3. If it dies: the relic lies at the corpse. **Log:** `RELIC_DROP reason=carrier-died`.
   4. Bots of the realm leave a dropped relic to a player of their realm for 20 s.
3. Handover:
   1. `/fly` again (off; you return to where you started). `/tele <carrier>` when the carrier is alive and of your
      realm.
   2. Stand within 250 of it, target it and right-click it. **Watch:** the relic is in your backpack, the bot says a
      hand-over line ("Take it and run!" or similar) and follows you. **Log:** `RELIC_HANDOVER`.
   3. A refusal says why in the system window (other realm, too far, backpack full).
      **Log:** `RELIC_HANDOVER_REFUSED reason=`.
4. Carrying the relic, walk it toward your realm's relic keep with the escort. Capturing it is play, and allowed on the
   test install. If you have to stop, let it drop (die, or walk away from the escort) rather than use any GM command.

**Never:** a GM relic command (section 0, "Never type these"). `/gmstealth` and `/fly` must be off: a stealthed character can't carry a relic.

**Screenshots:** the glowing carrier, the backpack with the relic, the hand-over line.

### Scenario 3. A battleground keep storm at Thidranki (45 min) - #855, #530

- **Bots:** level 20-24 gamebots (the launcher's **+ Lv.20**).

Steps:
1. Pick a level 20-24 bot from the launcher's bot list and `/tele <name>`. `/gloc` confirms you are in Thidranki.
2. `/fly`. Hover near Thidranki Faste's gate, then above the lord's tower.
3. **Watch:**
   - the gate guards fall (a guard that can't be fought is no longer waited on);
   - the stormers climb the tower together;
   - the lord falls and the keep's banner changes.
4. **Log:** pattern `BG_GATE_CLEAR|BG_RALLY_REGROUP|BG_TOWER_CLIMB|RVR_KEEP_TAKEN`.
   - `BG_GATE_CLEAR result=cleared`;
   - `BG_RALLY_REGROUP upPeak>0`;
   - `RVR_KEEP_TAKEN battleground=True`.
5. `/fly` off at the end.

**Screenshots:** the gate after the clear, stormers on the tower, the capture message.

### Scenario 4. RvR field and keep fights (60 min, from a safe spot) - #861, #854, #603, #840, #856, #528

- **Bots:** level-50 gamebots.

Steps:
1. `/tele <a level-50 bot in the frontier>` (a bot name from `RVR_` rows, or the launcher), then `/fly`. Observe from
   at least 1,000 units up or away; never land in the fight.
2. **Field fight:**
   - **Watch:** groups open with crowd control (mez, stun, root) on someone other than the kill target.
   - **Log:** `RVR_CC_ASSIGN kind=Mez|Stun|Root`. Fewer than 20% of these rows should be `kind=None`.
   - An Albion eight with three Wizards (two Ice, one Fire) and a Sorcerer opening with an area mez:
     `RVR_PARTY_FORMED template=ice-bomb-albion`. About one Albion eight in ten.
3. **Keep fight:**
   - **Watch:** the defenders come, and with two keeps besieged at once both get defenders
     (`RVR_HOME_DEFENSE_BREAKOFF ... defenseLeft=`).
   - Healers raise each corpse once, not over and over (`AUTONOMOUS_SIEGE_RESURRECTION`).
   - A keep holding a relic keeps its defenders.
4. **Stealth (pattern `RVR_NOTICE|RVR_STEALTH_UNCOVER`):**
   - enemy bots notice stealthers (`RVR_NOTICE ... reasonFactors=...Stealth`);
   - no uncover by an NPC named "Total: 0 DPS: 0";
   - `BOT_REALM_ABILITY_USED ability=Vanish` and `ability=TrueSight`.
5. **Kill messages (#925):** with `/fly` on, read the chat window. Enemy kills of gamebots and companions show the
   realm-coloured **"X was just killed by Y."** line; a PvE bot death still reads "X dies!". Screenshot two of them.
6. If something looks wrong, type `/rvrodd <what you saw>`. It marks the moment in the log.
7. `/fly` off.

**Screenshots:** a fight's opening, crowd control landing, a keep defense, two kill lines.

### Scenario 5. Raid observation (2-3 h, as raids run) - #849, #850, #851, #852, #843, #860

- **Bots:** level-50 gamebots on realm raids.
- **Raids:**
  - Myrddraxis (Fomor City, Hibernia);
  - Summoner Roesia (Summoner's Hall);
  - Legion and the Chamberlain (Darkness Falls, region 249);
  - Krondon (Albion, region 61).

Steps:
1. `/epictest status` lists the running raids, and `/epictest list` every raid and its event id. Both only read.
2. If none of these raids starts on its own within an hour of the session start, the agent may start one (owner
   decision 136A, section 0): `/epictest start <event> era` (the period size, without `nohub`). Only one at a time;
   never `reset` or `stop`.
   Note the time and the event: the result is a test-world raid, not a natural one.
3. Go to a raider: `/tele <a raider's name>` (from `RAID_` or `REALM_EXPEDITION_` rows, or `/epictest status`), then
   `/fly`. Stay out of the boss's room: hover above or behind the muster.
4. **Watch and log, per raid** (pattern `RAID_ATTEMPT|REALM_EXPEDITION_|EPIC_|RAID_HEALER_POWER`):
   - **Myrddraxis:**
     - a lost head fight is scored as a try: `RAID_ATTEMPT_END outcome=wipe`;
     - tanks taunt him back (`EPIC_TACTIC_TAUNT held=True`);
     - `RAID_DEATH mechanic=` is filled.
   - **Roesia:**
     - when she is dragged past her tether and heals, the attempt ends (`RAID_ATTEMPT_END outcome=wipe|reset`);
     - returners wait at the muster (`REALM_EXPEDITION_RETURNERS_HELD held=True why=tether`);
     - after five minutes with no new low on her, also `why=no-new-low`.
   - **Legion and the Chamberlain:**
     - the Chamberlain is pulled at Legion's raid side and killed first (`RAID_ATTEMPT_END outcome=killed`), with
       Legion not joining;
     - a bot thrown into the pit walks back to the portal (`EPIC_DISPLACEMENT_PORTAL encounter=Legion`).
   - **Regroups:**
     - after a wipe the muster moves out of the boss's aggro (`REALM_EXPEDITION_MUSTER_MOVED` "the raid regroups
       outside its aggro");
     - the next pull comes 5 minutes or more later (`RAID_ATTEMPT wipeToPullS>=300`).
   - **Krondon:** a muster at 90% for 10 minutes goes in (`REALM_EXPEDITION_SHORT_MUSTER_START region=61`), and the
     raid gets past Orshom Brong or Krevo Ricik.
   - **Spread and jail:**
     - raiders step out of a spread (`EPIC_SPREAD_LANDED sentOut>0`);
     - a Jailer Vifil rescue clears (`EPIC_TACTIC_ERRAND end ... cleared=True`).
   - **Healer power:** `RAID_HEALER_POWER` with `transfers>0`, `songs>0` and `triage>0`.
5. `/fly` off between raids.

**Screenshots:** each boss fight once, the muster outside aggro, the Chamberlain fight's place against Legion's.

### Scenario 6. Stealth, Vanish and True Sight (30 min) - #840

- **Bots:** gamebot Infiltrators, Nightshades and Shadowblades, and archers on True Sight.

Steps:
1. Find a stealther: `BOT_REALM_ABILITY_USED ability=Vanish` rows name the bot (`bot=`). `/tele <name>`, then `/fly`.
2. **Watch:** a vanished stealther disappears for its enemies. A gamebot archer on True Sight still finds it
   (`BOT_REALM_ABILITY_USED ability=TrueSight`, then an `RVR_NOTICE` on the stealther).
3. The player side (#840's PC check) needs a character on True Sight. It is in-game only and optional: note it as not
   checked if your test character has no True Sight. Don't train or buy one with GM commands.

**Screenshots:** the stealther before and after Vanish, from the archer's side.

### Scenario 7. Companion buffs, weapon sets and spec spells (30 min) - #879, #869

- **Bots:** hired companions (`/hire`) and `/spawn` helpers.

Steps:
1. `/spawn` a buffer and a pet class of your realm (Albion: `/spawn cleric`, `/spawn cabalist`). Use
   `/spawn specs` to pick a spec with a shield for a tank (`/spawn armsman`).
2. **Buffs:** **watch** each character in the group get buffed before the pets. `/buff` lists what you can ask.
3. **Weapon sets:** a tank trained in shield fights with its shield set; dual wielders and two-handers keep theirs.
   Screenshot each companion's weapons in a fight.
4. **Spec spells:** a hired companion's spec-line spells match its trained spec. `/hire list`, then `/hire spec <n>`
   shows it (a read-only window: Esc closes it); compare with the spells it casts in a fight.
5. **Damage shields (#919):** an Enchanter (Hibernia), Cabalist (Albion) or Spiritmaster (Midgard) companion casts
   its timed damage shield on the group in a fight, and a Runemaster keeps the group bladeturn up. Screenshot the
   effect icons.
6. **Savage** (Midgard only: skip on an Albion or Hibernian character): `/spawn savage`. Fight 15 minutes in the
   frontier. **Watch:** it never vanishes.
   **Log:** no `Critical error encountered in NpcService` line.
7. `/disband`.

### Scenario 8. Kill messages (15 min) - #528, #925

1. In the frontier with a group (or with `/fly` on near a fight), read the chat after each kill.
2. **Watch:**
   - an enemy-realm kill of a gamebot or a companion shows "X was just killed by Y." in the killer's realm colour;
   - a monster's kill of a bot still reads "X dies!" nearby;
   - a busy region shows about 8 lines at once, then one every 3 s.
3. No log row: this is in-game only. Screenshot three lines of each kind.

### Scenario 9. Crafting and the economy (30 min, then overnight reads) - #977

Owner decision (2026-12-01, crafting option A): Crafting 2.0 stays as it is for 1.2.3; this scenario only gets its rows
into a PC log. Every row below is written with the shipped settings (`bot_crafters`, `bot_craft_orders`,
`realm_commissions` doubled, `economy_ledger_enabled`, all on). Rows that need a diagnostics switch (`CRAFT_MADE`,
`ECON_LIST`, `ECON_SALE`) are not asked for: don't turn those switches on.

- **Bots:** crafter gamebots (7% of new gamebots), and the realm's commissions to them.
- **Where:** your realm's capital (Camelot, Jordheim or Tir na Nog): the crafting masters, merchants and stations are
  there (docs/CRAFTING.md, "Where the masters are"). Do this right before the overnight park, in the same city.

Steps:
1. **What the server thinks** (read-only; the answers are in the system window):
   1. `/lscraft craft`: the switches, the recipe catalog and each realm's crafter gamebots (name, order, skill, where,
      on a break or a task). Screenshot it. **Watch:** the catalog reads as registered and the roster is not empty.
   2. `/lscraft commission`: the realm commissions this hour (posted, delivered, lapsed, withdrawn).
   3. `/lscraft ledger`: the realm's coin now and the economy ledger's state.
   4. `/lscraft wtb`: the bots' want-to-buy posts and the undress guard's count this hour.
   5. `/lscraft crafter <name>` on one crafter from the roster: its type, skills, purse and record.
2. **Watch a crafter** (optional, if one is at a station in the capital): `/tele <crafter>` from the `/lscraft craft`
   roster or a `CRAFT_SESSION_START bot=` row, then `/gmstealth on` and watch it work. **Log** (pattern
   `CRAFT_SESSION|CRAFT_ENROLL`): `CRAFT_SESSION_START`, then `CRAFT_SESSION_END made=` above 0. `/gmstealth off` after.
3. **One player craft at the shipped pace** (`crafting_skill_rate` 1; don't change it):
   1. If the character has no crafting order yet, walk to a master of your capital (docs/CRAFTING.md), right-click
      them, click the order's name and say yes. **Log:** `CRAFT_ERA_JOIN event="join"`. If the character already has an
      order, don't join or switch one: craft with it.
   2. Buy the materials of the lowest recipe of your craft from a merchant beside the stations, with the character's
      own coin (play; never a GM item command). If the character can't pay, note "not done" and go on.
   3. Stand at the station (forge, lathe or table) and craft it once from the crafting window.
   **Watch:** the item lands in the backpack and the chat shows the skill gain (1 point at pace 1; none on a grey
   recipe). Screenshot the gain line and the item.
4. **Overnight, every 2 h** (scenario 10's reads, one-shot `Select-String ... | Select-Object -Last 3`):
   - `ECON_SUPPLY` and `ECON_FLOWS` with `realm=All`, once an hour after the first (the first hour is a `baseline=1`);
   - `ECON_COMMISSION outcome="hour"`: `posted=`, `delivered=`, `expired=` (lapsed) and `withdrawn=` per realm. The
     first PC night (11/17) made 227 commissions and lapsed 244: note the totals. The checklist sums them over the
     night and fails at expired / (delivered + expired) of 50% or more (the bar is an owner question on #977);
   - `ECON_INDEX craftedPosted=` above 0 (crafters listed their work this hour);
   - `ECON_UNDRESS_GUARD event="hour"`: `blocked=0` on every line. Any `ECON_UNDRESS_GUARD event="blocked"` line (a
     WRN) is a FAIL: copy it into the notes.
5. **In the morning, the launcher's economy page:** in the test folder's launcher, Living Server tab, press
   **ECONOMY PAGE**. It reads the database read-only (safe with the server running) and opens
   `runtime\herald\economy.html`. **Watch:** the night's hours with supply per realm, flows by kind, top sinks, the tax
   column (0: the tax is off) and the price index. Screenshot it. Change no setting on that tab.

**Log** (all of it is scored by `--checklist rc4`, issue #977): `CRAFT_RECIPE_AUDIT skill="all"`,
`CRAFT_WORLD_AUDIT realm="all"`, `ECON_SUPPLY` / `ECON_FLOWS realm=All`, `CRAFT_SESSION_START`,
`CRAFT_SESSION_END made>0`, `ECON_INDEX craftedPosted>0`, `ECON_ORDER source="quartermaster" outcome="made"`,
`ECON_COMMISSION outcome="hour" delivered>0`, `ECON_UNDRESS_GUARD event="hour" blocked=0`.

**Screenshots:** `/lscraft craft`, the player's skill gain, the economy page.

### Scenario 10. Overnight idle soak (8-12 h) - #731, #865, #842

1. Park the character safely:
   - in your realm's capital, beside a healer;
   - `/gmstealth on`, so no bot fights or talks to it;
   - group disbanded and no helpers;
   - `/fly` off.
2. Leave the client running, borderless. Don't lock the PC's screen in a way that closes the client.
3. Every 2 h, one screenshot and these log checks:
   - `SERVER_MEMORY liveMB=` (should level off after 2 h, under 5 MB/h);
   - `SERVER_HANDLE_OWNERS` (every 30 min) and `SERVER_COLLECTION_CENSUS`;
   - `SERVER_DEPARTED_SWEEP ... boards=`;
   - `SERVER_MEMORY ... caches="... botDetached=<n> petDetached=<n> ..."`: the GameBots and pets held in memory but out
     of the world (#865's leak). They should stay about flat after 2 h; the checklist's bar is 25 an hour each;
   - no `Critical error encountered` line;
   - the crafting and economy rows of scenario 9, step 4.
   - If the client disconnected, reconnect (section 0) and note the time.
4. **In the morning, optional backup to `botDetached=`:** if the owner can run it, a heap check:
   `dotnet-dump collect -p <server pid>`, then `dumpheap -stat -type DOL.GS.GameBot`. GameBot objects should be near
   the launcher's roster count (rc.3: 6,949 for about 2,800). Skip it if the tool isn't installed.

## 3. Checkpoints and what to record

| When | Record |
|---|---|
| Start | `FORK_BUILD` line, clock time, roster counts per realm, a screenshot |
| After each scenario | start and end times, the confirming rows seen (tag and time), screenshots, anything odd (`/rvrodd` or `/odd`) |
| Every 2 h overnight | a screenshot, the last `SERVER_MEMORY liveMB=`, reconnects |
| Morning | the launcher's ECONOMY PAGE (scenario 9, step 5), a screenshot |
| End | stop time; copy `server.log` and its rolled files, `error.log` and `warn.log` aside, outside git (AGENTS.md: logs never go in the repository) |

## 4. After the session: run the checklist

From the repository, on a copy of the test folder's logs (in time order, oldest first):

```powershell
python source\tools\rc_checklist.py <copy>\server.2026-12-01.0.log <copy>\server.log --checklist rc4
python source\tools\rc_checklist.py <copy>\server.log --checklist rc4 --brief
python source\tools\rc_checklist.py <copy>\server.log --checklist rc4 --json > rc4-result.json
python source\tools\rc_checklist.py <copy>\server.log --checklist rc3
```

- Give every file of the run, archives first, in time order (`server.2026-12-01.0.log`, `server.2026-12-01.1.log`,
  then `server.log`). Only the first file has the `FORK_BUILD` line; a file that doesn't open with a server start is
  read as the same run, so the overnight hours, the memory growth and the raid joins carry across midnight.
- `--checklist rc4` reads rc.4's items. The rc.3 list (the default) still covers the rc.3 items that haven't been seen
  yet.
- `--build <commit>` picks the rc.4 run if the log holds another build too.
- Report each issue's PASS / FAIL / NOT SEEN / IN GAME, with the build and the rows. Add the in-game observations from
  the scenarios above beside the IN GAME lines.
- Tick the matching lines on #503 and #476. A FAIL gets an issue and goes into the next rc.
