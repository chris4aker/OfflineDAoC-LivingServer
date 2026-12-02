---
version: 1.2.3
section: Tools
---
- **The merge line no longer stalls after merge-next's update** (#975, 2026-12-02: #951, #980, #983, #986-#989 and #992 lost `merge-ready`). merge-next records the head its update-branch makes, and that record could land before merge-ready's `synchronize` run for the same head read the comments; the run then compared the new head with itself, called it a new commit after review and took the label off. merge-ready now checks the new head against the reviewed head recorded before it, with the same exact test (a two-parent merge of the reviewed head and a commit on main whose tree is `git merge-tree --write-tree`'s), so an update-only merge keeps auto-merge and the label in either order, and a merge with any other change or a hand-resolved conflict still removes them.
