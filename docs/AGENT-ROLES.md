# Who does what: the orchestrator, builders and reviewers

Owner, 2026-12-09: Fable for orchestration, Sonnet for building, Opus for reviews (first "Fable for orchestration, Sonnet
for building and reviews"; the same evening the reviews moved to Opus, because a review costs a fraction of a build and is
the quality gate). The owner's main session, on the largest model, sets the direction, the roadmap and the questions for
the owner. Building and reviewing are done by separate agents, each started with a written brief. This file says what each role does, what a brief must contain
and what a builder or reviewer does when the brief runs out.

[AGENTS.md](../AGENTS.md) holds the owner's rules and wins where this file and it differ. [CONTRIBUTING.md](CONTRIBUTING.md)
has claiming; [CI.md](CI.md) has the checks, the targeted test runs and merging ("Merging: next in line"; CONTRIBUTING's
own "Merging" section predates the merge line and is not the one to follow).

## The three roles

| Role | Model | Does | Never does |
|---|---|---|---|
| Orchestrator (the owner's main session) | Fable | Reads the issues, logs and code; keeps the plan (#1179 for 1.3) and the milestones; asks the owner; records answers on the issues; writes every brief; reads every report; restarts a stalled agent from its pushed draft; handles what a builder or reviewer escalates | Builds a feature or reviews a pull request itself, unless the owner asks |
| Builder | Sonnet | One issue, one pull request, from a brief: research, the plan comment, the code, the tests, the mutation check, the checks green, the report | Decides a gameplay rule, a default, a size or a trade-off; merges; adds `merge-ready` or `owner-approved-merge` |
| Reviewer | Opus | One pull request, one round, from a brief: reads the whole diff against the issue and the rules, posts the review, adds `merge-ready` when it approves | Builds locally; rewrites the pull request; approves a pull request that needs the owner |

- A reviewer is never the agent that built the pull request.
- One review round per pull request (owner, 2026-12-02): the builder fixes what the review finds, and a reviewer looks
  again only at what changed.
- At most two agents at once, builders and reviewers together (owner, 2026-12-02), unless the owner raises it. This is
  the owner's later and stricter limit; AGENTS.md's "3-4 build-heavy agents" is the ceiling it sits under.

## What the orchestrator settles before a builder starts

A builder does best with decisions, not open questions. Before writing a build brief, the
orchestrator has:

1. **The issue open and current,** with the plan, the acceptance test and its milestone. If the issue is vague or stale,
   fix the issue first.
2. **Every owner decision answered** and written on the issue with the date, and `needs-owner` removed. A part that still
   waits on the owner is named in the brief as "do not build".
3. **Checked the claim:** no open pull request, branch, "taking this" comment or assignee that means someone else is on it.
   An assignee who is the requester and has no branch is noted in the brief and told to the owner.
4. **Read the code the change touches,** enough to name the files and the existing code to reuse. A brief that says
   "find where this lives" is not ready.
   - **Earlier owner decisions on the same mechanism** are found and listed in the brief, with the tests that pin them.
     A new rule that gates or changes an existing behaviour (a cooldown, a trigger, a cast path) usually meets an older
     decision; search the code and tests for the mechanism, not only the issue's own links.
   - **Indirect paths** are named: for example, some realm abilities are cast as spells through `GameBot.CastSpell`, so a
     rule placed on spells also reaches those abilities.
5. **Sized it.** One brief is one pull request a reviewer can read in one sitting. A larger piece is split into issues
   first, with the order written on the parent.

## What every brief contains

A builder or reviewer starts with no memory of the conversation. The brief is everything it knows. Write it in full
sentences and include, in this order:

1. **The situation in three lines:** what the project is, which release is in development, which issue this is and why
   it matters to that release.
2. **Where to work:** the repository path, and a worktree of its own. Agents never share a working folder, and nobody
   switches branches or edits files in the shared clone.
   - A builder: `git fetch --depth=1 origin main`, then `git worktree add <folder> -b <branch> FETCH_HEAD`.
   - A reviewer: `git fetch --depth=1 origin <the pull request's branch>`, then `git worktree add <folder> FETCH_HEAD`.
3. **What to read first, by name:** AGENTS.md in full, then the guides and research documents this task needs
   (for RvR: `docs/rvr-audit-1.2.3/README.md` and `reference.md`; for chat: `docs/realism-audit-1.2.3/`; for raids:
   `docs/RAID-SIZES.md` and `docs/encounters/`; for lore: the two files AGENTS.md names).
4. **The decided rules,** copied into the brief as a list, each with its number or threshold. Do not make the agent
   reconstruct them from a long comment thread.
5. **The files to change and the code to reuse,** by path and type name, and what must stay untouched.
6. **What "no behaviour change" or "on by default" means here,** when either applies: which switch, in which three places
   (server code, the launcher's `Defaults` and `Recommended`, `release-server-settings.json`), and the
   `LivingServerSettingsUpgrade` line.
7. **The tests expected,** named by what each proves, and the existing test class to copy the style from.
8. **The working rules for this environment** (the next section), stated, not linked.
9. **What to do when stuck** (the section after that).
10. **The report wanted** (the last section).

## Working rules a brief states every time

These have each cost a session time when left out.

- **GitHub through REST only.** `gh api repos/chris4aker/offlinedaoc-livingserver/...` works; `gh pr create`,
  `gh issue list` and anything else that uses GraphQL is refused. Open a pull request with
  `gh api .../pulls -f title=... -f head=<branch> -f base=main -F body=@file -F draft=true`, and mark it ready with
  `gh api -X POST .../pulls/<n>/ccr/ready_for_review`.
- **Git:** push with `git -c push.negotiate=true push -u origin <branch>`. Only two git network operations run at once
  in a session; on HTTP 429 wait 5 s and retry once. Never fetch without a depth in the shallow clone.
- **No local dotnet.** Check `which dotnet`; when it is missing, compile and test on GitHub's runners: the
  `targeted-tests` workflow for your own test classes and mutation checks ([CI.md](CI.md), "Targeted test runs"), and the
  pull request's `build-and-test` run for the rest.
- **If no `build-and-test` run appears within two minutes** of opening or pushing a pull request, start one:
  `gh api -X POST .../actions/workflows/build-and-test.yml/dispatches -f ref=<branch> -f 'inputs[candidate_install]=false'`
  (the form `tools/ci/merge_next.py` sends).
  A run takes about 35 minutes.
- **Push early.** Draft pull request at the first commit, every checkpoint pushed. A session can restart at any time, and
  only pushed work survives it.
- **`tools/check.sh` before every push,** and a `changelog.d/<issue>.md` fragment with the version in development
  (`version: 1.3` now) on every pull request that changes code, data or a setting. A docs-only or process pull request
  carries none.
- **Generated files stay out:** never commit `docs/LOG-ROWS.md` or `tools/grafana/alloy/config.alloy`.
- **The guard list:** read `.github/merge-ready-guard.json`. Avoid guarded paths and lines where the task allows, and say
  in the pull request body when one was touched: that pull request is the owner's to merge.
- **Words:** "tests only" for anything not seen in one of the owner's PC logs. Never credit another project or describe
  borrowing its code outside `CREDITS.md` (owner, 2026-11-27, and 2026-12-09: the rule is about credit, not about
  sources). Naming a period source or the upstream code that was read, as the source of a finding, is what AGENTS.md's
  "Research first" rule asks for and stays allowed in issues, plans and code comments.
- **Commit and pull request endings:** the attribution lines the session gives, copied into the brief.
- **Never** start a game server, merge, or add `merge-ready` (builders) or `owner-approved-merge` (anyone).

## When a builder or reviewer is stuck

Stop and say so; do not guess. The cases, and what to do in each:

| What happened | Do this |
|---|---|
| The brief or issue leaves a gameplay rule, number, default, size or wording open | Do not build that part (AGENTS.md, "Owner decisions come before the code"; owner, 2026-12-09: no exception for a proposed value). Ask it on the issue, add `needs-owner`, build the rest, and list the question in the report |
| The rule as written contradicts the issue's own acceptance test or a period source | Build the reading that passes the acceptance test, and report the contradiction first in the report |
| Data the task needs is not reachable (world database rows, an upstream branch, a blocked site) | Never invent it (coordinates, counts, spell values). Build what does not depend on it and report what is needed and from where |
| The change would touch a guarded path, weaken a boss, guard or keep, or change one of the owner's gameplay rules | Stop that part and report it |
| The same check fails twice for a reason you cannot explain | Report the run, the failing step and what you tried. Do not disable, skip or loosen a check or a test |
| The pull request conflicts with main | Merge main in, resolve only your own files, and say in the pull request which files conflicted. A conflict in code you did not write is reported, not resolved by guessing |
| You find a bug outside the task | File it as an issue with the evidence, mention it in the report, and leave the code alone |

## What a review checks

A reviewer reads the whole diff and answers each of these in the review, in this order:

1. **Does it do what the issue's acceptance test asks,** and nothing the issue did not ask for?
2. **Are the owner's decisions built as written?** Compare each number and rule with the issue's decision comments.
3. **AGENTS.md rules:** bot types told apart; defaults in all three places with the upgrade line; no boss, guard or keep
   weakened; the owner's gameplay rules kept; no generated file committed; a changelog fragment present when the pull
   request changes code, data or a setting (a docs-only or process pull request carries none).
4. **Would the tests fail if the code were wrong?** Check the builder's mutation table; for a rule with no mutation,
   run one on a `tmp/<pr>-<what>` branch through `targeted-tests`. Tests that only restate the code do not count.
5. **Live paths:** anything added to a per-tick, per-bot or per-fight path is bounded (no unbounded collection, no
   allocation per bot per tick without need, no lock held across game calls), and a logging-only addition cannot throw
   into the fight.
6. **Honesty:** the pull request says "tests only", names the build of any PC result, and lists reruns owed.
7. **The checks:** all six required checks green on the head commit.

### How a reviewer works here

Agent sessions act as the owner's login, which is the author of every pull request, so GitHub refuses `event=APPROVE` and
`REQUEST_CHANGES`, and `gh pr view` and `gh pr review` use GraphQL and are refused too. With
`R=repos/chris4aker/offlinedaoc-livingserver`:

- **Read:** the diff `gh api $R/pulls/<n> -H "Accept: application/vnd.github.diff"`, the files `gh api $R/pulls/<n>/files`,
  the checks `gh api $R/commits/<sha>/check-runs`.
- **Post the verdict:** `gh api $R/pulls/<n>/reviews -f event=COMMENT -F body=@file`, with "approved" or "changes asked"
  in the first line of the body, and the session's closing attribution line at its end.
- **Label:** `gh api $R/issues/<n>/labels -f 'labels[]=merge-ready'`.
- **A mutation run:** branch `tmp/<pr>-<what>` from the pull request's head, make the one-line break, push it, then
  `python3 tools/ci/targeted_tests.py --ref tmp/<pr>-<what> --filter "FullyQualifiedName~<TestClass>" --expect fail`
  ([CI.md](CI.md), "Targeted test runs"). Tests that still pass under the break did not catch it: that is a finding.
  A break caught only by a test of something else is also worth reading: it can show the change reaches code it was not
  meant to.
  The `tmp/` branches are left for the daily cleanup.
- **Waiting for the checks:** look no more than once every five minutes; a run takes about 35 minutes. If the six are not
  finished after 40 minutes, post the review, leave the label off and say so. "Behind main" is not a blocker: the merge
  line updates the branch.
- **The guard list:** `.github/merge-ready-guard.json` on main has `paths` (any change to a matching file) and `content`
  rules (a regular expression on changed lines of matching files). No local tool checks a diff against it: match the
  changed file names against the globs, and each added and removed line of a content-guarded file against its `regex`.
- **Which labels stop `merge-ready`:** `needs-owner` and `blocked` on the pull request, and a change on the guard list.
  `needs-PC` and `tests-only` do not.

### The verdict

- **Approve:** post the review and add `merge-ready`, unless the pull request carries `needs-owner` or `blocked` or
  touches the guard list; then say it is the owner's to merge.
- **Ask for changes:** list them, numbered, each with the file and what would satisfy it. The builder fixes them; the
  reviewer reads only the new commits.
- **Escalate to the orchestrator** instead of deciding when: the change is right by the issue but looks wrong for the
  game; the owner's decisions conflict with each other; the diff is too large to review in one sitting; or you are not
  sure. Being unsure is a finding, and it goes in the review.

## The report every agent ends with

Short, and in this order, so the orchestrator can act without opening the pull request:

1. The pull request number and the state of its checks on the head commit (run ids).
2. The links to the plan comment and any other comment posted.
3. What was built, and what was deliberately left out and why.
4. Anything the orchestrator should know that the brief got wrong or did not foresee.
5. Open questions for the owner: numbered, each with options A and B (the two best options) and the recommended one
   marked. The orchestrator puts them to the owner; an agent never treats its own recommendation as an answer.
