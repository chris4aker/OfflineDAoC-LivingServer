---
version: 1.2.3
section: Tests
---
- **Green Knight's spread rows (sentOut=0) are explained and pinned** (#1131; tests only). The rc.6 overnight log had
  sentOut=0 on 117 of 128 of his EPIC_SPREAD_LANDED rows. He does have the generic spread (catalog row, radius 500 = his
  Might of the Forrest), and his own stations already stand every healer, area caster, Theurgist, caster, archer and pet
  owner clear of the 500 round his tank, so the spread has nobody to send; his melee hold him and stay in it by design.
  `UT_GreenKnightSpread1131` pins the row's radius against his script, the stations against the spread's reach, and a
  control that a caught healer is sent out. No boss, size or behaviour changed.
