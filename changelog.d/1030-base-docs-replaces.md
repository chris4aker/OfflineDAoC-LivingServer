---
version: 1.2.3
section: Tools
---
- **An edited base-docs text keeps updating installed copies** (#1030). The installer replaces Living Server's readme
  and notes (`content-patches.json` entries for `content/base-docs/`) only where the installed file is the base game's,
  the entry's own or one listed in `Replaces`; a hand edit that forgot the old hash would have left every game that had
  the earlier text with it for good. `tools/fork-build/base_docs_patches.py --write` now updates an edited file's entry
  (hash, size, the old hash into `Replaces`), and its check fails `tools/check.sh` and CI when a base-docs entry's hash
  changed since main without the old one in `Replaces`, or an earlier hash was dropped. No base-docs text has changed
  since rc.5, so no installed copy is affected. The installer and the update contract are unchanged.
