# Review policy

The commit status **`Maintainer review`** is a CODEOWNERS-based stand-in for GitHub's "Require review from Code
Owners" rule. Unlike the native rule, it exempts the repository owner.

| File | Role |
|---|---|
| `CODEOWNERS` | Who may approve which paths |
| `workflows/maintainer-review.yml` | Triggers, permissions, queueing |
| `workflows/project-review-signal.yml` | Empty run on review events, so that reviews on fork and Dependabot PRs reach the workflow above |
| `scripts/codeowner-review.js` | The rules and the API calls; also used by the [project automation](PROJECT_AUTOMATION.md) |
| `scripts/codeowner-review.test.js` | Self-check, run by CI: `node --test .github/scripts/*.test.js` |

## Policy

Every open pull request into the default branch (`master`) gets a status, also one higher up in a
[stack](https://docs.github.com/en/pull-requests/get-started/about-stacked-prs) based on it. Such a pull request is
judged on its own changes (against the branch below it), with the `CODEOWNERS` of `master`. A pull request into another
branch outside a stack gets none. First match:

| Situation | State |
|---|---|
| Authored by the repository owner | `success` |
| A reviewer with write access currently requests changes | `failure` |
| The repository owner currently approves | `success` |
| `CODEOWNERS` has an unusable line | `error` |
| The changed files cannot be listed completely, or the pull request changed during the run | `error` |
| Every ownership group has an approval from one of its eligible owners | `success` |
| Otherwise | `pending`, naming who can approve |
| GitHub cannot be read (API error, permission unknown) | `error` |

The exemption is by **author**. The owner's pull requests pass even with a change request on them, and whoever pushed the
commits.

## CODEOWNERS

- Looked for as `.github/CODEOWNERS`, `CODEOWNERS`, then `docs/CODEOWNERS`; the first found counts.
- Read from the **current tip of the base branch** (of a stack: the base of the stack), never from the pull request. A
  change to it takes effect once merged.
- GitHub's syntax: the **last matching line wins**; a line without owners leaves its paths unowned; paths are case
  sensitive; `docs/*` covers direct children only; `apps/` any folder of that name; `/apps/` only at the root; `**`
  crosses folders; `#` starts a comment; `\ ` is a space in a pattern.
- Matching is a port of [hmarr/codeowners](https://github.com/hmarr/codeowners) (MIT), tested with its cases and the
  semantics of the example file in GitHub's documentation. No dependency is installed in the privileged workflow.
- Unusable: `!` patterns, a leading `\#`, `***`, and owners that are not `@user`, `@org/team` or an e-mail address.
  Square brackets are literal characters.
- An **ownership group** is a distinct set of owners among the matched lines. Each group touched by the pull request
  needs one approval from any one of its owners; one reviewer may cover several groups.
- Renamed files need the owners of the old **and** the new path; deleted files those of their path.
- Files without an owner, a group without an eligible owner, and a missing `CODEOWNERS` need the repository owner.
- `/.github/ @zimavi` stays the **last** line, so that nobody else owns this infrastructure by accident.

To add an owner: give the account write access, then add it to a line in a pull request the owner reviews or authors.

## Reviews and eligibility

- A reviewer's **own** latest approving, change-requesting or dismissed review counts. Comments change nothing. A
  dismissed one leaves that reviewer without a say; an earlier review does not come back.
- Reviews of the author and of bots are ignored.
- Permission (`admin` or `write`; maintain counts as write) is asked in every run. Approvals count only from the
  repository owner and from eligible code owners of the group. Change requests count from **anyone** with write access.
- Teams and e-mail addresses cannot approve: the workflow token cannot resolve them reliably.
- A change request is resolved by the same reviewer's later approval, or by dismissing it.
- New files can bring in new groups. Existing approvals cover them only if their reviewers own them.

## Approvals survive later pushes

This matches GitHub with "Dismiss stale approvals" and "Require approval of the most recent push" **off**. The commit a
review was given on is not looked at. Consequences:

- **Code nobody reviewed can be merged.** After an approval, further commits, force pushes and rebases keep the status
  green. Dependabot rewriting its pull request with newer versions keeps it too.
- A code owner may push to someone else's branch and then approve it. Anyone able to push to the branch of an owner's
  pull request adds commits that are exempt.
- **With auto-merge** the new commits merge by themselves as soon as the other required checks pass. GitHub disables
  auto-merge when someone *without* write access pushes to the head branch or switches the base
  ([documentation](https://docs.github.com/en/pull-requests/collaborating-with-pull-requests/incorporating-changes-from-a-pull-request/automatically-merging-a-pull-request)),
  but not when someone with write access does, and the approval stays either way.

So: enable auto-merge only for branches whose writers you trust, look at the commits since the review before enabling it
again, and dismiss an approval that should not carry over.

## Reviewer requests

Once `CODEOWNERS` is on the base branch, **GitHub itself requests every code owner** of the changed files when a pull
request is opened (or marked ready), whether or not a review rule is active. That is the primary mechanism.

Choosing exactly one reviewer instead is not possible without removing those native requests, which this repository does
not do. The `assign` job is therefore only an optional **gap filler**, off by default. With native requests working it
has next to nothing to do. To enable it, set the Actions **variable** `AUTO_ASSIGN_REVIEWERS` to `true`
(Settings > Secrets and variables > Actions > Variables).

- Only for `pending`, non-draft pull requests into the default branch (directly or in a stack) that the owner did not
  author.
- A group is left alone when any of its eligible owners is requested, was ever requested (also if removed since) or has
  reviewed. So it asks at most once, picks no replacement, and never removes a request.
- Greedy smallest set covering the other groups; ties by fewest open review requests, then login. A group without an
  eligible owner goes to the repository owner.
- Enforcement does not look at who was requested: any eligible owner can approve.

## When it is evaluated

Every run judges **all** open pull requests into `master`, stacked ones included, from their current state, and posts only what differs from the
status already there.

| Trigger | Covers |
|---|---|
| `pull_request_target`: opened, reopened, synchronize, ready_for_review, closed, edited (base changed) | Changes to a pull request |
| `workflow_run` of `Project review signal` | Reviews submitted, edited, dismissed |
| `push` to `master` | New `CODEOWNERS`, changed diffs (skipped for Dependabot's pushes) |
| `schedule`, minute 47 | Changed permissions (no event reaches Actions for these), missed runs |
| `workflow_dispatch` | By hand |

## Permissions and security

| Job | `GITHUB_TOKEN` | Why |
|---|---|---|
| `evaluate` | `contents: read`, `pull-requests: read`, `statuses: write` | Script and `CODEOWNERS`; reviews and files; the status |
| `assign` | `contents: read`, `pull-requests: write` | Request reviewers |

No personal access token is used. Keep "Allow GitHub Actions to create and approve pull requests" off.

- Every trigger runs in the base repository's context. Only `.github/scripts` of the default branch is checked out;
  nothing of a pull request is checked out, imported or run.
- Paths, logins and review data are treated as untrusted data. Patterns come from the trusted base only.
- All lists are paginated. GitHub lists at most 3000 changed files; fewer than the pull request has means `error`.
- A failed evaluation posts `error` over an earlier `success`. If the open pull requests cannot be listed, the commit
  that raised the event is marked `error`.
- Runs are serialised. A waiting run may be replaced by a newer one, which looks at everything anyway.

## Ruleset

The active ruleset **Require checks to master** already requires `Maintainer review` from GitHub Actions; keep it so.
Do **not** enable "Require review from Code Owners", a required number of approvals or last-push approval: those do not
know the owner's exemption. The owner pushes straight to `master` through the ruleset's "Repository admin" bypass; do not
enable a "require a pull request" rule (the disabled **Protect master** ruleset has one).

To rename the status later, without a gap or a block: (1) post both names; (2) once open pull requests carry the new one,
require it in the ruleset in addition; (3) remove the old requirement; (4) stop posting the old name. Update
`CONTEXT` in the script and the workflow list or names that refer to it.

**Auto-merge** works with the status as with any required check; nothing here merges anything. It must be allowed in
Settings > General > Pull Requests ("Allow auto-merge"), then enabled per pull request by someone with write access.
Read [Approvals survive later pushes](#approvals-survive-later-pushes) first.

## Differences from GitHub's native enforcement

| Topic | Native | Here |
|---|---|---|
| Repository owner | Cannot approve their own, no exemption | Exempt as author; their approval satisfies every group |
| Unowned files, no `CODEOWNERS` | No code owner approval needed | The repository owner must approve |
| Unusable line | Skipped | `error` for others' pull requests until fixed or the owner approves |
| Owner without write access | No code owner assigned | Group needs another of its owners, else the repository owner |
| Teams, e-mail owners | Supported | Cannot approve |
| Bot and app reviews | May count, depending on their permission | Ignored |
| Other base branches | Rules per branch | No status; retarget to `master` to get one |
| `CODEOWNERS` size | Ignored from 3 MB | `error` above 1 MB |
| Where it shows | Per pull request, with code owner marks | One status per commit with a short text |

Not confirmed against GitHub's behaviour: that a dismissed review does not revive an earlier one (GitHub documents only
that it becomes a comment), that native enforcement also asks for the old path of a rename, and that matching agrees with
GitHub in cases the reference tests do not cover.

## Limitations of a commit status

A status belongs to a **commit**, the authorisation to a **pull request**:

- **Anyone with write access can bypass it:** a workflow on any branch of this repository can give itself
  `statuses: write` and post `Maintainer review` as GitHub Actions, which the ruleset cannot tell apart. This guards
  against contributors without write access; people with it are trusted. The native rule does not have this weakness.
- Pull requests into `master` sharing a head commit share the status; the worst result wins. A `success` stays on a
  commit after its pull request is closed or retargeted, so a new pull request with that commit shows it until the run it
  triggers has finished.
- **There is a delay** between a change (change request, dismissal, new permission, new `CODEOWNERS`) and the new
  status. Auto-merge or a quick merge can act on the old one. A permission change waits for the next event or hourly run.
- A pull request can alter `Project review signal` for its own review runs, and runs of first-time contributors may wait
  for approval. Then only another event or the hourly run notices the review.
- Scheduled runs can be late or dropped, and GitHub disables them after 60 days without repository activity.
- A run that fails before the script (checkout, outage, timeout) leaves earlier statuses in place.
- A merge queue is not supported: nothing posts the status on its commits.
- GitHub accepts 1000 statuses per commit and name; unchanged ones are not posted again.
- The workflow token has an hourly API limit (1000 requests); each run costs a few requests per open pull request.

## Verified and not verified

**Verified locally** (2026-12-01): the self-checks against an in-memory GitHub; actionlint (apart from the known
`concurrency.queue`); read-only runs against this repository with the **owner's** token and faked writes (pull request,
review, file, permission, ref, contents and status reads).

**Not yet run on GitHub:** that the workflow token may read collaborator permissions; that our statuses are listed with
the creator `github-actions[bot]` (otherwise they are posted again each run); `changed_files` matching the file list; the
project workflow starting after this one, also when a review signal started it; requesting reviewers.

## Manual test plan

Acts only once on `master`. Needs a second account (A) without access and, for steps 3 to 5, one with write access (B).

1. Run `Maintainer review` by hand: the owner's open pull requests are `success`.
2. A: open a fork pull request. `pending`, and GitHub requests the owner. Approve: `success`. Push: stays `success`.
3. Give B write access, add `/docs/ @B` above the last line on `master`. A pull request touching `docs/` and another
   file: B's approval leaves `pending`; the owner's makes it `success`. One touching only `docs/`: B suffices.
4. B requests changes: `failure`, board In progress. Comment as B: unchanged. Dismiss: recalculated.
5. Remove B's access, run by hand: the approval no longer counts.
6. Re-run the workflow: no new status. After a review, check that `Project review status` ran afterwards.
