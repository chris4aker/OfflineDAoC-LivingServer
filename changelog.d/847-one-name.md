---
version: 1.2.3
section: Setup and launcher
---
- **One product name, no more "0.37"** (#847; owner, 2026-11-28: "all the '.37' stuff has got to go"). Setup's steps
  are now "Download the game files", "Update the game files" and "Install DAoC - Living Server <version>", and no card,
  note or message names the base game's version. Living Server's own `READ ME FIRST.txt` (rewritten for Living Server)
  and short Living Server versions of the base game's readme, changelog and release notes replace the base game's in
  the game folder. They are backed up first, changed only where the file is still the released one, and put back by
  `ROLLBACK.cmd`. The player guides, the package's `README.txt` and the known issues no longer mention the old editions
  by number. The update now ships `PLAY.md`, `TRANSFER-PROGRESS.md` and `QUICK-COMMANDS.md` in
  `docs\fork-build-<version>`. `tools/release/check_brand.py` fails on a new player-visible "0.37" and on Setup or
  launcher text pasted together with the base release number.
