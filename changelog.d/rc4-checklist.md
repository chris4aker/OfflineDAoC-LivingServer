---
version: 1.2.3
section: Tools
---
- **The rc.4 checklist** (#503, #476): `source/tools/rc4-checklist.json` lists every rc.4 item a server log can
  confirm, from the pull requests merged since rc.3. Read it with `rc_checklist.py server.log --checklist rc4`
  (`--checklist` takes `rc3`, `rc4` or a path). The checker can now join a row to an earlier one (a raid attempt's end
  to the boss it was on), and judge a field's growth per hour (liveMB, handle owners, the collection census's fastest
  growers), the share of a row's lines (crowd-control jobs with nothing to cast) and repeats (the same healer raising
  the same corpse within 10 s). The server.log files of one run are read as one run across the daily and 100 MB
  archives, so an overnight run's hours, growth and joins carry across midnight. `docs/RC4-GM-TEST-PLAN.md` is the
  step-by-step plan for a test session driven from a GM character.
