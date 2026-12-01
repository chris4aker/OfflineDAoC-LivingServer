---
version: 1.2.3
section: Bots and companions
---
- **Bots use the spells of the lines they trained** (#879). This applies to every bot type: `/spawn`, `/bot` and hired
  companions, and gamebots. A bot's specialization spells now go up to the points it trained in that line, as a
  player's do. Before, every bot got them up to 75% of its level, whatever it had trained.
  - A specced buffer casts its top spec buffs: a Shaman with 50 Augmentation casts Shadow's Enlightenment, not Shadow's
    Wisdom.
  - A Runemaster specced in Suppression runs the bladeturn chant its spec allows: Runic Guard from 26 Suppression, Runic
    Wall from 44.
  - Point blank casters get the point blank rank of their spec.
  - A bot that never trained a line no longer casts that line's higher spells.
  - `Specialization.BotSpecLineLevel`, `UT_BotSpecSpells879`. **Tests only.**
