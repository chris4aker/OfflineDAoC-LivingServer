---
version: 1.3
section: Bots
---
- **Companion buffers upgrade their own weaker buffs** (#1245; owner, 2026-12-18). Out of combat, a hired companion, a `/bot` buffer or a spawned helper that
  finds its own lower version of a buff on a friend (cast before the higher one fit, or before it was trained) now casts the
  higher version over it, when it has the power and concentration for it (buffs that cost concentration; timed buffs are left as they were); the game replaces the weaker one. A buff from another
  caster is left alone. Spawned helpers below level 50 now cast the strongest version of each buff too, as level 50 helpers
  already did. Gamebots are unchanged. Tests only.
