---
version: 1.2.3
section: Bosses
---
- **Raid logs say how a raid recovered and how long its tanks held a boss at low health** (#828 step 5, #644). Logging and tools only: no boss, tactic, heal or raid size changed. Each raid attempt's end row now counts the raiders rezzed during it (`RAID_ATTEMPT_END rezzed=`), and the pull after a wipe, reset or lost skirmish writes `RAID_RECOVERY`: how many of the last attempt's dead were rezzed, released or still dead at the pull, and when the last rez came. A boss fought on the walk into another dungeon (Aidon on the way to Summoner's Hall) now logs that dungeon's period size. With the raid diagnostics switch on, the role totals also give the time the boss held each role's raiders under 40% health (`lowMs=`). The new `source/tools/raid_tanking_report.py` compares a run's raid tanking (who the boss turned to and why, taunts, overheal, tank deaths, time under 40%, held heals) with an earlier run or with rc.2's figures.
