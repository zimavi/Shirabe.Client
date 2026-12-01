# Project status automation

Keeps the **Status** field of [project 6](https://github.com/users/zimavi/projects/6) in step with pull requests and
the issues they close.

| File | Role |
|---|---|
| `workflows/project-review-status.yml` | Triggers, permissions, queueing |
| `workflows/project-review-signal.yml` | Empty run on review events, so that reviews on fork and Dependabot PRs reach the workflow above |
| `scripts/project-status.js` | The rules and the API calls |
| `scripts/project-status.test.js` | Self-check, run by CI: `node --test .github/scripts/*.test.js` |
| `scripts/codeowner-review.js` | Which change requests stand, shared with `Maintainer review` ([review policy](REVIEW_POLICY.md)) |

## Setup

1. Create a **classic** personal access token (account `zimavi`) with the **`project`** scope only.
   Fine-grained tokens cannot access projects owned by a user, and a GitHub App has project permissions only for
   organizations. If adding an item fails with a permission error, add `public_repo`.
2. Save it as the **Actions** secret **`PROJECT_TOKEN`** (Settings > Secrets and variables > Actions). Do not copy it
   to the Dependabot secrets, see [Secrets per trigger](#secrets-per-trigger). Note its expiry date.
3. Create the acceptance label:
   `gh label create "triage: accepted" --color D4A72C --description "This pull request may move the issues it closes"`
4. The project needs a single-select field `Status` with the options `Backlog`, `Ready`, `In progress`, `In review`,
   `Ready for merge`, `Done`. IDs are looked up by name at run time.
5. In the project's **Workflows** page keep "Item closed" and "Pull request merged" (they agree with these rules) and
   turn off any other built-in workflow that sets Status ("Item added to project", "Item reopened", "Pull request
   linked to issue", "Code changes requested", "Code review approved").
6. Do the [ruleset migration](#ruleset-migration).

`GITHUB_TOKEN` permissions (set in the workflow): `contents: read`, `pull-requests: read`, `issues: read`,
`statuses: read`, `checks: write`. The project token is used for project queries and mutations only.

## Ruleset migration

`CI` and `.NET Format` no longer filter pull requests by path at workflow level. A first job looks at the changed
files, the build or format job runs only if needed, and an aggregate job always reports:

| Check | Passes when | Skips the work for pull requests changing only |
|---|---|---|
| `CI result` | every platform built and tested, or nothing needed building | `*.md` |
| `Format result` | formatting passed, or nothing needed checking | `*.md`, `*.resx`, root `LICENSE` and `.gitignore` |

A skipped matrix job reports none of its per-platform checks, so the ruleset **must** require the aggregates:

1. Open the pull request that brings these workflows. It changes `.yml` files, so the old checks and the new ones all
   report. Merge it under the old rules.
2. Right after, in Settings > Rules > Rulesets > **Require checks to master**, remove `win-x64`, `linux-x64`,
   `osx-arm64` and `Check Code Formatting (10.0.*)`, and add `CI result` and `Format result` (source: GitHub Actions).
   Keep `Conventional Commit title`, `Review dependencies` and the code scanning rule.
3. Update the other open pull requests with `master` (the ruleset requires that anyway) so that they get the new checks.
4. Check: `gh api repos/zimavi/Shirabe.Client/rules/branches/master`.

Between steps 1 and 2, Markdown-only pull requests cannot satisfy the old checks (as before this change). To roll
back, restore the four old names before reverting the workflows. Never require `Update project status`,
`Signal a review change`, `Project / Status update`, `Detect code changes` or `Detect format changes`.

## Rules

Each run reads the current state and derives statuses from it. The event selects the pull request; only two events
also matter by themselves: closing a pull request unmerged, and removing the acceptance label. The periodic run also
[recovers](#recovering-a-closing-that-was-not-recorded) closings that were not recorded.

### Pull requests

Every pull request is tracked, whoever wrote it. First match:

| State | Status |
|---|---|
| Merged, or closed | Done |
| Draft, or a standing change request (below) | In progress |
| A blocking requirement is identified (below) | In review |
| `mergeable` is `MERGEABLE` and `mergeStateStatus` is `CLEAN`, `HAS_HOOKS` or `UNSTABLE` | Ready for merge |
| Mergeability `UNKNOWN` after 5 reads | In review; a later run checks again |
| Anything else, such as `BLOCKED` | In review |

A change request **stands** as in the [review policy](REVIEW_POLICY.md): the reviewer has write access and has not
since approved or been dismissed. Comments keep it. Reviewers without write access, bots and the author do not count, and
nothing stands against the repository owner's own pull requests. A **missing approval** is not a change request: it shows
as the pending required check `Maintainer review`, so In review.

Blocking requirements: a required check pending, failed or not reported (from the branch rules, plus whatever GitHub
marks `isRequired`); a missing required review; unresolved review conversations when a rule requires resolving them;
merge conflicts; a branch behind its base. A failing **optional** check is listed but does not block, so `UNSTABLE`
is not treated as blocked. The automation never merges and never overrides GitHub: Ready for merge needs GitHub's own
positive answer.

### Linked issues

Linked means GitHub's closing references, in this repository only. A pull request may move them if

- it is merged (merging takes write access), or
- its author has `write` or `admin` permission on the repository (`maintain` counts as write), or
- it carries `triage: accepted` and its description was **not edited after the label was applied**. Anyone can write
  "Closes #1", so any edit voids the acceptance: check the links, remove the label and apply it again. Bot authors need
  the label too. Whoever may apply labels (Triage and up) may accept.

Permission, label and edit time are read again in every run. Pull requests that may not move an issue also do not
count towards its status, and do not add it to the project. For an authorised pull request, first match:

| State | Status of the issue |
|---|---|
| Issue closed | Done |
| Authorised open pull requests close it | The least advanced: In progress < In review < Ready for merge |
| This pull request was just closed unmerged (the `closed` event) | Ready (Backlog stays Backlog) |
| Otherwise | Unchanged |

So an issue never changes merely because it has no pull request.

#### Why every description edit voids an acceptance

Invalidating only when the set of linked issues changes would need to know that set at the time of labelling. The
GraphQL schema offers no such thing: `closingIssuesReferences` is only current, `CrossReferencedEvent.willCloseTarget`
is evaluated now, and `ConnectedEvent` covers links made by hand only. The edit history (`userContentEdits`) documents
no more than "a summary of the changes", and rebuilding the links from old text would mean copying GitHub's parsing of
closing keywords, comments and code blocks against text an untrusted author wrote. Remembering the set ourselves would
need stored state and more permissions. Hence the conservative rule.

#### Removing the acceptance

When `triage: accepted` is removed from an open pull request that thereby loses its authorisation, a linked issue
returns to Ready only if it is open, is In progress, In review or Ready for merge, no other authorised open pull request
closes it (otherwise it takes their status), and its status was not set after the removal. If the acceptance had already
been voided by an edit, nothing is moved: the current links are not the accepted ones.

#### Recovering a closing that was not recorded

The hourly run, and a manual run, look at pull requests closed without merging in the **last 7 days** (a manual run for
one pull request number: that one, whatever its age) whose linked issues are still open. An active issue returns to
Ready only if **all** of this holds; nothing is stored, it is read from GitHub:

- no authorised open pull request closes it (otherwise it takes their status);
- its status was last set **before** the pull request was closed;
- no pull request closing it was merged since;
- the pull request is authorised now, and for a labelled one the label was applied before the closing and the
  description not edited since the label;
- the description was not edited, and no issue linked by hand, after the closing.

In the periodic look the pull request's own item moves to Done only if its status is older than the closing, and it is
not added to the project. An issue whose status was set after the closing stays, quietly. When one of the other conditions fails, the issue stays and the check says why ("left for
manual review"). The periodic look publishes a check only when it changed, failed or could not decide something.
For an author with write access, permission is checked as it is now; GitHub offers no history of it.

A late or repeated `closed` run follows the same rule: a status set after the closing stays.

Missing pull requests and issues are added to the project. Archived items are left alone. A status is written only
when it differs, then read back after 5 seconds, written once more if another automation changed it, and reported as
failed if it still does not hold.

## Reporting

`Project / Status update` on the PR's head commit: `neutral` when synchronisation worked, `failure` when it did not.
It lists each item with the reason for its status or for leaving it alone, and for open pull requests the draft state,
`mergeStateStatus`, `mergeable`, `reviewDecision`, required checks, active rule types, failing optional checks and
identified blockers. One check per commit, found by commit, name and owning app (GitHub Actions); it shows the
**latest** run.

| Situation | What the check says |
|---|---|
| Author without access, no label | Title "Linked issues not moved: pull request not accepted" |
| Edited after the label | "…: acceptance invalidated", with both times and how to accept again |
| Label removed | "…: authorisation revoked"; whether issues were moved back, and that earlier statuses are not undone |
| Issue skipped | Why: not authorised, archived, other repository, status not active, or decided by other pull requests |
| Unauthorised open pull requests closing the same issue | Named as ignored |
| Mergeability unknown, or blocked without a cause | Said in the pull request's section |
| Closing that cannot be recovered safely | Title "… left for manual review", with the condition that failed |

Titles about acceptance appear when nothing else changed; otherwise the title names the change and the details are in
the summary.

The same report is written to the job summary first. Publishing the check is only reporting: if GitHub refuses it, the
run logs a warning, notes it in the summary and still succeeds. A synchronisation failure always fails the run. No
extra credential is used for the check. Runs caused by an issue closing report in the job summary only.

## Secrets per trigger

All triggers run in the base repository's context, and nothing from a pull request is checked out or executed. GitHub's
documentation withholds Actions secrets from Dependabot-initiated `pull_request`, `pull_request_review`,
`pull_request_review_comment`, `push`, `create`, `deployment` and `deployment_status` runs
([reference](https://docs.github.com/en/code-security/reference/supply-chain-security/dependabot-on-actions)).

| Trigger | `PROJECT_TOKEN` when Dependabot or a fork is involved | Basis |
|---|---|---|
| `pull_request_target` | Available. Exception: a PR whose **base** branch Dependabot created | Documented |
| `workflow_run` | Available, also after an unprivileged run | Documented, not observed |
| `check_suite`, `issues`, `schedule`, `workflow_dispatch` | Available: not in the restricted list | Inferred from the documentation |
| `push` by Dependabot | **Not** available: the job is skipped, the hourly run covers it | Documented |

Hence no Dependabot copy of the token. If a Dependabot-related run reports the token missing, the table is wrong for
that trigger: skip that case in the workflow's `if` before considering a copy.

## Verified and not verified

**Verified locally** (2026-11-29):

- Script self-check (rules, authorisation, label events, closing, recovery, explanations, check failures, dry run)
  against an in-memory GitHub.
- The recovery path once against real data, with one link to an issue and its status made up.
- The `changes` and `result` scripts of CI and Format, run as written on throwaway merge commits and every
  combination of job results.
- actionlint (apart from `concurrency.queue`, which version 1.7.12 does not know).
- The GraphQL queries that ran validate against GitHub's public schema.
- Real reads of this repository with the **owner's** token, project and check writes faked: closed PRs (also treated
  as open), the branch rules, `isRequired`, and the permission endpoint (`admin`, `read`, `none`).
- `head_sha` of a `pull_request` run equals the pull request's head (one past Dependabot PR).

**Assumed, to be confirmed on an open pull request** (steps of the test plan in brackets):

- The workflow token gets the same `mergeStateStatus`, `isRequired` and permission answers (2, 3).
- The project token's scope suffices, and the mutations and read-back behave (2).
- Check creation and update, and where GitHub shows the check; on a fork's commit it may be refused (3, 13).
- `lastEditedAt` moves on a description edit and compares correctly with the label time (10).
- **The Status value's `updatedAt` moves when, and only when, the status is set** (11). Recovery and late runs rely on
  it: if it did not move on a change by hand, they could overwrite that change; if it moved for other reasons, they
  would leave issues alone. Test step 11 before relying on it.
- Removed labels stay visible in the timeline with their time, and manual links appear as `ConnectedEvent` (10, 11).
- `head_sha` of a review signal run equals the pull request's head (7).
- Labels, review signal and secrets behave as documented for forks and Dependabot (13, 14).
- The aggregate checks appear under exactly `CI result` and `Format result` (0).

## Ambiguities and limitations

- **`mergeStateStatus` is one value** for possibly several reasons, GitHub documents neither a precedence nor the
  effect of a viewer who may bypass rules, and it is computed lazily. A `BLOCKED` without an identified cause can come
  from rules whose state the APIs used here do not expose (code scanning thresholds, signatures, deployments,
  last-push approval and so on); the check lists the active rule types.
- **Code scanning:** the CodeQL check's result follows the repository's alert settings, which may differ from the
  rule's thresholds. It is shown as "may block"; the merge state decides.
- **Checks are matched by name** (and app). Two jobs with the same name cannot be told apart: the newest counts. A
  check required by classic branch protection that has not reported yet is not named.
- **`UNKNOWN`** moves a Ready for merge item to In review until a later run confirms it.
- **Unlinking** an issue from a pull request leaves its status as it was. Detecting it would mean remembering earlier
  links; move the issue by hand.
- **Lost authorisation** (permission removed, description edited, a missed or failed label removal run) stops further
  moves; it does not undo earlier ones. Re-running a failed removal run does move the issues back.
- **Recovery** covers unmerged closings only, for 7 days (longer: run the workflow by hand with the number). If
  authorisation is gone by the time of the run, the issue is left for a person.
- **Timing:** resolving a review thread, linking by hand or moving a project item raise no event. The run at minute 17
  of every hour catches up. GitHub may delay or drop scheduled runs, and disables them after 60 days without activity.
- **New workflows with a required check** must be added to the `workflow_run` list by name. `check_run` and
  `check_suite` do not fire for GitHub Actions' own checks.
- **`Maintainer review`** is in that list although its runs have no pull request commit, and its status, posted with
  the workflow token, raises no event: after each of its runs, the pull requests whose status was posted since the run
  started are synchronised, and none if nothing changed. It costs one status read per open pull request. This workflow
  must never trigger `Maintainer review` (a loop). It stays informational: never require `Update project status`.
- **Strict ruleset:** when `master` moves, open pull requests that are behind return to In review until updated.
- **First-time contributors:** their review and CI runs may wait for approval.
- **Queue:** runs are serialised for the whole repository; beyond 100 waiting runs GitHub cancels new ones.

## Manual test plan

The status workflows act only once they are on `master`. Use a test issue, a branch of this repository and a PR whose
body says `Closes #<issue>`. After each step check the board, the custom check and its signal table.

0. On the pull request that brings these changes: `CI result` and `Format result` pass. Then do the ruleset migration.
1. Run workflow by hand with dry run on: the job summary lists changes, nothing changes.
2. Open a draft PR: PR and issue are added as In progress; `mergeStateStatus` is shown.
3. Mark ready: In review while checks run (each listed), then Ready for merge with no approval. If it stays In review
   with `BLOCKED` and no blocker, record the signal table: that is the main open assumption.
4. Push a commit: In review, then Ready for merge. The new commit has exactly one custom check.
5. Push a formatting error: In review, `Format result` listed as failed. Fix it.
6. Markdown-only PR: no platform builds, both aggregates pass, reaches Ready for merge. A `.resx`-only PR builds and
   skips formatting.
7. On a pull request the owner did not author, request changes from an account with write access: In progress.
   Dismiss the review: recalculated.
8. Re-run all jobs of CI: still one custom check. Make an optional job fail (the PR labeler, for example): stays Ready.
9. Open a second draft PR closing the same issue: issue In progress. Close it: issue follows the first PR.
10. From an account **without** write access, open a fork PR closing a Backlog issue: PR tracked, issue untouched.
    Add `triage: accepted`: issue moves. Edit the description: the check says "invalidated" and the issue no longer
    moves. Remove the label: nothing moves back. Add it again: it moves. Remove it: issue Ready. Repeat the removal
    with a second authorised PR open on the issue: the issue follows that PR.
11. Recovery. Close a PR unmerged normally: PR Done, issue Ready. Reopen, then `gh workflow disable "Project review
    status"`, close it again, enable the workflow and run it by hand (dry run off): PR Done, issue Ready. Repeat, but
    first change the issue's status by hand after closing (try In progress): the run leaves it. Repeat and edit the
    description after closing: "left for manual review". Finally set the issue to Backlog, edit the closed PR and run
    for its number: Backlog stays. Reopen: recalculated. Turn off the built-in "Item closed" workflow while testing if
    you want to see the pull request item moved by this automation.
12. Merge: PR Done, issue Done once GitHub closes it. A manual run afterwards changes nothing.
13. On the fork PR of step 10, confirm the check appears, or that a warning and the job summary replace it.
14. Next Dependabot PR: runs find the token. After merging it, the `push` run is skipped only if Dependabot merged it.
15. Wait for a scheduled run: it changes nothing, publishes no check on old closed PRs without a finding, and an issue
    without a PR keeps its status.
