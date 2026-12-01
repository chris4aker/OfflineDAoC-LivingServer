---
version: 1.2.3
section: Tools
---
- **Raid threat rows count taunt styles** (#828 step 1, diagnostics switch `raid_diagnostic_rows` only, logging only; no fight changes). `RAID_THREAT why=taunt` now also covers a taunt style's proc on the boss in the 3 s before the change, not only taunt spells. `RAID_ROLE_TOTALS` gains `taunts=` (taunt spells and styles each role landed on the boss) and `heldMs=` (how long the boss fought each role's raiders, to the attempt's end). The living report's role table and `raid_postmortem.py` show both, with `-` for older logs.
