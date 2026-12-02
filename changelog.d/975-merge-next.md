---
version: 1.2.3
section: Tools
---
- **Merging: next in line** (#975, after #969). GitHub's merge queue needs an organization, so main now requires a branch up to date with main, and `merge-next.yml` (`tools/ci/merge_next.py`) works through the `merge-ready` pull requests one at a time, oldest label first. It updates the head of the line with main, starts its checks, and leaves the merge to auto-merge once they are green. A pull request whose checks fail there is taken out with a comment. merge-next also starts main's runs when a merge started none. merge-ready now accepts a clean update of the reviewed head with main (a two-parent merge whose first parent is the reviewed head, whose second parent is on main, and with no file differing from both parents) and keeps the review. build-and-test takes a `candidate_install` input on dispatched runs, and a dispatched run on a branch carries the generated-file guard. docs/CI.md, "Merging: next in line".
