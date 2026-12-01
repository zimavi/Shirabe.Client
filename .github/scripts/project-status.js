'use strict';

// Keeps the Status field of a user-owned GitHub Project in step with pull requests and the issues they close.
// Every run reads the current state of GitHub and derives the statuses from it; the event only says which pull request
// to look at. Run by .github/workflows/project-review-status.yml, described in .github/PROJECT_AUTOMATION.md.

const { createApi, readReviews } = require('./codeowner-review.js'); // what counts as a change request

const CHECK_NAME = 'Project / Status update';
const OWN_CHECKS = [CHECK_NAME, 'Update project status']; // never count towards merge readiness
const STATUS = {
  backlog: 'Backlog',
  ready: 'Ready',
  progress: 'In progress',
  review: 'In review',
  mergeable: 'Ready for merge',
  done: 'Done',
};
const ACTIVE = [STATUS.progress, STATUS.review, STATUS.mergeable]; // set because a pull request is being worked on
const MERGEABLE_STATES = ['CLEAN', 'HAS_HOOKS', 'UNSTABLE']; // UNSTABLE: something that is not required is not green
const PASSED = ['SUCCESS', 'NEUTRAL', 'SKIPPED'];
const ACCEPTED_LABEL = 'triage: accepted';
const RECOVERY_DAYS = 7; // how long the periodic run looks back for closings that were not recorded
const DENIED = { // why a pull request may not move issues
  unaccepted: 'pull request not accepted',
  invalidated: 'acceptance invalidated',
  revoked: 'authorisation revoked',
};

// ---------------------------------------------------------------------------------------------------------------------
// Status rules (no API calls)

/** One entry per check: the newest run of a name and app, or the commit status of a context. */
function latestChecks(contexts) {
  const latest = new Map();
  for (const c of contexts) {
    const check = c.__typename === 'CheckRun'
      ? {
        name: c.name, app: c.checkSuite?.app?.databaseId ?? null, slug: c.checkSuite?.app?.slug ?? null, id: c.databaseId,
        state: c.status !== 'COMPLETED' ? 'pending' : PASSED.includes(c.conclusion) ? 'passed' : 'failed',
      }
      : {
        name: c.context, app: null, slug: null, id: 0,
        state: c.state === 'SUCCESS' ? 'passed' : ['PENDING', 'EXPECTED'].includes(c.state) ? 'pending' : 'failed',
      };
    check.required = Boolean(c.isRequired);
    const key = `${c.__typename}:${check.app}:${check.name}`;
    if (!(latest.get(key)?.id > check.id)) latest.set(key, check);
  }
  return [...latest.values()].filter((c) => !OWN_CHECKS.includes(c.name));
}

/** `changeRequests` names the reviewers whose request stands, as the "Maintainer review" status judges it. */
const changesRequested = (pr) => pr.changeRequests.length > 0;

/** What stands between an open pull request and a merge, as far as the APIs tell. */
function assess(pr, rules) {
  const checks = latestChecks(pr.contexts);
  const required = new Map(); // name -> passed, pending, failed or not reported
  for (const rule of rules.filter((r) => r.type === 'required_status_checks')) {
    for (const { context, integration_id: app } of rule.parameters.required_status_checks) {
      if (OWN_CHECKS.includes(context)) continue;
      const found = checks.filter((c) => c.name === context && (!app || c.app === null || c.app === app));
      required.set(context, !found.length ? 'not reported' : found.find((c) => c.state !== 'passed')?.state ?? 'passed');
    }
  }
  // isRequired also covers classic branch protection, which the rules endpoint does not list.
  const ruled = new Set(required.keys());
  for (const c of checks) {
    if (c.required && !ruled.has(c.name) && (c.state !== 'passed' || !required.has(c.name))) required.set(c.name, c.state);
  }

  // A code scanning rule is not a required status check: its check is only a hint, and the merge state decides.
  const tools = rules.filter((r) => r.type === 'code_scanning')
    .flatMap((r) => r.parameters.code_scanning_tools.map((t) => t.tool));
  const isScan = (c) => c.slug === 'github-advanced-security' && tools.includes(c.name);
  const scanning = tools
    .map((tool) => ({ tool, state: checks.find((c) => isScan(c) && c.name === tool)?.state ?? 'not reported' }))
    .filter((t) => t.state !== 'passed');
  const optionalFailures = checks.filter((c) => c.state === 'failed' && !required.has(c.name) && !isScan(c))
    .map((c) => c.name);

  const blockers = [];
  if (pr.isDraft) blockers.push('draft');
  if (changesRequested(pr)) blockers.push('changes requested');
  for (const [name, state] of required) if (state !== 'passed') blockers.push(`required check "${name}": ${state}`);
  // Only set when a rule requires approval, so a repository without that rule never waits here.
  if (pr.reviewDecision === 'REVIEW_REQUIRED') blockers.push('a required review is missing');
  if (pr.unresolvedThreads) blockers.push(`unresolved review conversations: ${pr.unresolvedThreads}`);
  if (pr.mergeable === 'CONFLICTING' || pr.mergeStateStatus === 'DIRTY') blockers.push('merge conflicts');
  if (pr.mergeStateStatus === 'BEHIND') blockers.push('the branch is behind its base');
  return { required, scanning, optionalFailures, blockers };
}

/** The status a pull request should have. `retry` asks the caller to read it again shortly. */
function derivePrStatus(pr, facts) {
  const result = (status, reason, retry = false) => ({ status, reason, retry });
  if (pr.state === 'MERGED') return result(STATUS.done, 'merged');
  if (pr.state === 'CLOSED') return result(STATUS.done, 'closed without merging');
  const reason = facts.blockers.join('; ');
  if (pr.isDraft || changesRequested(pr)) return result(STATUS.progress, reason);
  if (facts.blockers.length) return result(STATUS.review, reason);
  // Ready only on GitHub's positive answer. Not knowing is never enough; a later run asks again.
  if (pr.mergeable === 'MERGEABLE' && MERGEABLE_STATES.includes(pr.mergeStateStatus)) {
    return result(STATUS.mergeable, `GitHub merge state ${pr.mergeStateStatus}`);
  }
  if (pr.mergeable === 'UNKNOWN' || pr.mergeStateStatus === 'UNKNOWN') {
    return result(STATUS.review, 'GitHub has not computed mergeability yet; a later run checks again', true);
  }
  // BLOCKED can lag behind the checks (code scanning results arrive after the CodeQL job), hence the retry.
  return result(STATUS.review, `GitHub merge state ${pr.mergeStateStatus}, with no blocking requirement identified`,
    pr.mergeStateStatus === 'BLOCKED');
}

/** An acceptance label covers the description as it was when the label was applied (also one removed since). */
const acceptanceStands = (pr) => Boolean(pr.acceptedAt) && !(pr.lastEditedAt && pr.lastEditedAt > pr.acceptedAt);

/**
 * Whether a pull request may move the issues it says it closes. Anyone can write "Closes #1", so that alone is not
 * enough. `permission` is the author's permission on the repository. `basis` says what grants it, `code` why not.
 */
function authorisation(pr, permission) {
  const allow = (basis, reason) => ({ trusted: true, basis, reason });
  const deny = (code, reason) => ({ trusted: false, code, reason });
  if (pr.state === 'MERGED') return allow('merge', 'it was merged, which takes write access');
  if (permission === 'admin' || permission === 'write') {
    return allow('permission', `its author has ${permission} permission`);
  }
  const author = `its author has no write access (permission: ${permission})`;
  if (!pr.labels.includes(ACCEPTED_LABEL)) {
    return pr.acceptedAt
      ? deny('revoked', `authorisation was revoked: the label "${ACCEPTED_LABEL}" was removed, and ${author}`)
      : deny('unaccepted', `${author} and the label "${ACCEPTED_LABEL}" is not set`);
  }
  // The author can add closing references by editing the description, and GitHub does not tell which references
  // there were when the label was applied. So any later edit voids the acceptance.
  if (!acceptanceStands(pr)) {
    const when = pr.acceptedAt
      ? `the description was edited ${pr.lastEditedAt}, after the label was applied ${pr.acceptedAt}`
      : 'the time the label was applied cannot be read';
    return deny('invalidated',
      `acceptance was invalidated: ${when} (remove "${ACCEPTED_LABEL}" and apply it again after checking the links)`);
  }
  return allow('label', `it was accepted with the label "${ACCEPTED_LABEL}"`);
}

/** The least advanced open pull request decides. */
const aggregate = (statuses) => ACTIVE.find((status) => statuses.includes(status));

/**
 * The status an issue should have, and why, given the one it has now (null: none, or not in the project). A status of
 * null or `current` means: leave it alone. `open` lists the authorised open pull requests that close it. `source` says
 * why the issue is looked at: 'pr' (a pull request closes it), 'closed' (that pull request was just closed unmerged),
 * 'recovery' (it was closed earlier), 'withdrawn' (its acceptance was just removed) or null (the issue was closed).
 * `since` is when that closing or removal happened, `changedAt` when the status was last set.
 */
function deriveIssueStatus({ current, closed, open, source, changedAt, since }) {
  const to = (status, why) => ({ status, why });
  // Only a pull request adds a closed issue to the project.
  if (closed) return to(current || (source && source !== 'withdrawn') ? STATUS.done : null, 'the issue is closed');
  if (open.length) {
    return to(aggregate(open.map((p) => p.status)),
      `least advanced of the authorised open pull requests: ${open.map((p) => `#${p.number} ${p.status}`).join(', ')}`);
  }
  // Only the act that ends a pull request's claim moves an issue back. Merely having no pull request never does.
  if ((source === 'closed' || source === 'withdrawn') && changedAt > since) {
    return to(current, 'its status was set after that happened (a late or repeated run), so it stays');
  }
  if (source === 'closed') {
    return current === STATUS.backlog
      ? to(current, 'Backlog was set by a person and stays')
      : to(STATUS.ready, 'the pull request was closed unmerged');
  }
  if (source === 'withdrawn') {
    return ACTIVE.includes(current)
      ? to(STATUS.ready, 'acceptance was removed and no other authorised open pull request closes it')
      : to(current, 'acceptance was removed, but the issue is not in an active development status');
  }
  return to(current, 'no authorised open pull request closes it, so its status is left as it is');
}

/**
 * Makes up for a `closed` run that did not happen or failed: the move to Ready is made only if it is still certain
 * that the run would have made it and that nobody has decided otherwise since. `changedAt` is when the status was last
 * set, `mergedLater` a pull request closing the same issue that was merged after this one was closed.
 */
function deriveRecovery({ current, changedAt, pr, auth, mergedLater }) {
  const keep = (why, ambiguous = false) => ({ status: current, why, ambiguous });
  const unsure = (why) => keep(`not moved to Ready: ${why}`, true);
  if (!ACTIVE.includes(current)) return keep('nothing to recover');
  if (!changedAt) return unsure('when the status was last set cannot be read');
  if (changedAt >= pr.closedAt) return keep('the status was set after the pull request was closed, so it stays');
  if (mergedLater) return unsure(`#${mergedLater} was merged afterwards and the issue is still open`);
  if (!auth.trusted) return unsure(`earlier authorisation cannot be established (${auth.reason})`);
  if (auth.basis === 'label' && pr.acceptedAt > pr.closedAt) {
    return unsure('the pull request was accepted only after it was closed');
  }
  if (pr.lastEditedAt && pr.lastEditedAt > pr.closedAt) {
    return unsure('the description was edited after the pull request was closed, so its links may differ');
  }
  if (pr.connectedAt && pr.connectedAt > pr.closedAt) {
    return unsure('an issue was linked by hand after the pull request was closed');
  }
  return { status: STATUS.ready, why: 'recovered: the pull request was closed unmerged and this was not recorded then' };
}

// ---------------------------------------------------------------------------------------------------------------------
// Check output

const escapeMarkdown = (text) => String(text)
  .replace(/\s+/g, ' ')
  .replace(/[\\`*_[\]<>|~#!]/g, '\\$&')
  .replace(/@/g, '&#64;');

function checkTitle(rows) {
  const items = (n) => `${n} project item${n === 1 ? '' : 's'}`;
  const failed = rows.filter((r) => r.result === 'failed').length;
  if (failed) return `${items(failed)} could not be synchronised`;
  const changed = rows.filter((r) => r.result === 'updated' || r.result === 'added');
  if (!changed.length) {
    const unsure = rows.filter((r) => r.ambiguous).length;
    if (unsure) return `${items(unsure)} left for manual review`;
    const linked = rows.filter((r) => r.kind === 'Issue');
    if (!linked.length) return 'No linked issues found';
    if (!linked.every((r) => r.unauthorised)) return 'Project status is up to date';
    return `Linked issues not moved: ${DENIED[linked[0].unauthorised]}`;
  }
  // One issue and its pull request making the same move read as that one move.
  const issues = changed.filter((r) => r.kind === 'Issue');
  const same = changed.every((r) => r.result === changed[0].result && r.previous === changed[0].previous && r.next === changed[0].next);
  const one = changed.length === 1 ? changed[0] : same && changed.length === 2 && issues.length === 1 ? issues[0] : null;
  if (!one) return `${changed.length} project items updated`;
  return one.result === 'added'
    ? `#${one.number} added to ${one.next}`
    : `#${one.number}: ${one.previous ?? 'No status'} → ${one.next}`;
}

/** The merge signals behind a pull request's status, as Markdown. */
function diagnostics(number, { pr, rules, facts, status, reason }) {
  const lines = [`#### PR #${number}: ${status}`, '', `${escapeMarkdown(reason)}.`];
  if (!facts) return lines.join('\n');
  const list = (items) => items.map(escapeMarkdown).join(', ') || 'none';
  lines.push('', '| Signal | Value |', '|---|---|',
    `| Draft | ${pr.isDraft ? 'yes' : 'no'} |`,
    `| mergeStateStatus | ${pr.mergeStateStatus} |`,
    `| mergeable | ${pr.mergeable} |`,
    `| reviewDecision | ${pr.reviewDecision ?? 'none reported'} |`,
    `| Required checks | ${list([...facts.required].map(([name, state]) => `${name}: ${state}`))} |`,
    `| Active branch rules | ${list([...new Set(rules.map((r) => r.type))])} |`,
    `| Optional checks failing (not blocking) | ${list(facts.optionalFailures)} |`);
  if (facts.scanning.length) {
    lines.push(`| Code scanning (may block) | ${list(facts.scanning.map((t) => `${t.tool}: ${t.state}`))} |`);
  }
  lines.push('', `**Blocking requirements identified:**${facts.blockers.length ? '' : ' none'}`, '',
    ...facts.blockers.map((b) => `- ${escapeMarkdown(b)}`));
  return lines.join('\n');
}

function checkSummary(project, rows, sections, dryRun) {
  const lines = [`### [${escapeMarkdown(project.title)}](${project.url})`, ''];
  if (dryRun) lines.push('**Dry run: nothing was changed.**', '');
  if (rows.length) {
    lines.push('| Item | Previous status | New status | Result |', '|---|---|---|---|');
    for (const r of rows) {
      const label = `${r.kind === 'PR' ? 'PR ' : ''}#${r.number}`;
      const name = `[${label}](${r.url}) — ${escapeMarkdown(r.title)}`;
      const outcome = r.detail ? `${r.result}: ${escapeMarkdown(r.detail)}` : r.result;
      lines.push(`| ${name} | ${r.previous ?? '—'} | ${r.next ?? '—'} | ${outcome} |`);
    }
  }
  for (const section of sections) lines.push('', section);
  return lines.join('\n').slice(0, 65000);
}

// ---------------------------------------------------------------------------------------------------------------------
// GitHub reads

/** Collects every node of a GraphQL connection. */
async function connection(fetchPage) {
  const nodes = [];
  let after = null;
  do {
    const page = await fetchPage(after);
    if (!page) break;
    nodes.push(...page.nodes.filter(Boolean));
    after = page.pageInfo.hasNextPage ? page.pageInfo.endCursor : null;
  } while (after);
  return nodes;
}

const PAGE = 'pageInfo { hasNextPage endCursor }';
const ITEM = 'id number title url repository { nameWithOwner }';

function createReader(github, repo) {
  const api = createApi(github, repo);
  const full = `${repo.owner}/${repo.repo}`.toLowerCase();
  const ownRepo = (item) => item.repository.nameWithOwner.toLowerCase() === full;

  const query = async (type, number, selection, after = null) => {
    const data = await github.graphql(
      `query($owner: String!, $repo: String!, $number: Int!${selection.includes('$after') ? ', $after: String' : ''}) {
        repository(owner: $owner, name: $repo) { ${type}(number: $number) { ${selection} } }
      }`,
      { ...repo, number, ...(selection.includes('$after') ? { after } : {}) },
    );
    return data.repository[type];
  };

  return {
    ownRepo,

    async pullRequest(number) {
      // GitHub allows at most 100 labels on a pull request, so one page holds them all.
      const pr = await query('pullRequest', number,
        `${ITEM} state isDraft mergeable mergeStateStatus reviewDecision baseRefName headRefOid lastEditedAt closedAt
         author { __typename login } labels(first: 100) { nodes { name } }
         timelineItems(itemTypes: [LABELED_EVENT], last: 100) {
           nodes { ... on LabeledEvent { createdAt label { name } } } }
         removed: timelineItems(itemTypes: [UNLABELED_EVENT], last: 100) {
           nodes { ... on UnlabeledEvent { createdAt label { name } } } }
         connected: timelineItems(itemTypes: [CONNECTED_EVENT], last: 1) {
           nodes { ... on ConnectedEvent { createdAt } } }`);
      pr.connectedAt = pr.connected.nodes[0]?.createdAt ?? null; // the latest issue linked by hand
      pr.labels = pr.labels.nodes.map((l) => l.name);
      const lastOfLabel = (events) => events.nodes.filter((e) => e.label?.name === ACCEPTED_LABEL)
        .map((e) => e.createdAt).sort().pop() ?? null;
      pr.acceptedAt = lastOfLabel(pr.timelineItems);
      pr.removedAt = lastOfLabel(pr.removed);
      pr.changeRequests = pr.state !== 'OPEN' ? [] : (await readReviews(api, number, pr.author?.login)).changes;
      pr.contexts = pr.state !== 'OPEN' ? [] : await connection(async (after) => {
        const data = await query('pullRequest', number,
          `commits(last: 1) { nodes { commit { statusCheckRollup { contexts(first: 100, after: $after) {
             nodes { __typename
               ... on CheckRun { name databaseId status conclusion isRequired(pullRequestNumber: $number)
                 checkSuite { app { databaseId slug } } }
               ... on StatusContext { context state isRequired(pullRequestNumber: $number) } }
             ${PAGE} } } } } }`, after);
        return data.commits.nodes[0]?.commit.statusCheckRollup?.contexts;
      });
      return pr;
    },

    async unresolvedThreads(number) {
      const threads = await connection(async (after) => (await query('pullRequest', number,
        `reviewThreads(first: 100, after: $after) { nodes { isResolved } ${PAGE} }`, after)).reviewThreads);
      return threads.filter((t) => !t.isResolved).length;
    },

    linkedIssues: (number) => connection(async (after) => (await query('pullRequest', number,
      `closingIssuesReferences(first: 50, after: $after) { nodes { ${ITEM} state } ${PAGE} }`, after)).closingIssuesReferences),

    async issue(number) {
      return query('issue', number, `${ITEM} state`);
    },

    closingPullRequests: (number) => connection(async (after) => (await query('issue', number,
      `closedByPullRequestsReferences(first: 50, after: $after, includeClosedPrs: true) {
         nodes { number state mergedAt repository { nameWithOwner } } ${PAGE} }`, after)).closedByPullRequestsReferences),

    /** Pull requests closed without merging since a time (ISO 8601). */
    async closedUnmerged(since) {
      const found = [];
      for (let page = 1; ; page++) {
        const { data } = await github.rest.pulls.list(
          { ...repo, state: 'closed', sort: 'updated', direction: 'desc', per_page: 100, page });
        found.push(...data.filter((p) => !p.merged_at && p.closed_at >= since));
        // Sorted by update, and closing is an update: nothing further down was closed since.
        if (data.length < 100 || data[data.length - 1].updated_at < since) return found;
      }
    },

    /** A user's permission on the repository: admin, write (also maintain), read (also triage) or none. */
    permission: api.permission,

    latestReviewStatus: api.latestStatus,

    /** The active rules of every ruleset that applies to a branch. */
    rules: (branch) => github.paginate('GET /repos/{owner}/{repo}/rules/branches/{branch}',
      { ...repo, branch, per_page: 100 }),
  };
}

// ---------------------------------------------------------------------------------------------------------------------
// Project (reads and writes with the project token)

async function openProject(client, owner, number) {
  const data = await client.graphql(
    `query($owner: String!, $number: Int!) {
      user(login: $owner) { projectV2(number: $number) {
        id title url
        field(name: "Status") { ... on ProjectV2SingleSelectField { id options { id name } } }
      } }
    }`, { owner, number });
  const project = data.user?.projectV2;
  if (!project) throw new Error(`Project ${number} of ${owner} was not found, or the token cannot see it.`);
  if (!project.field?.id) throw new Error('The project has no single-select field named "Status".');
  const options = new Map(project.field.options.map((o) => [o.name, o.id]));
  const absent = Object.values(STATUS).filter((name) => !options.has(name));
  if (absent.length) throw new Error(`The Status field lacks these options: ${absent.join(', ')}.`);

  return {
    title: project.title,
    url: project.url,

    /** The item of an issue or pull request in this project, or null. */
    async item(contentId) {
      const items = await connection(async (after) => (await client.graphql(
        `query($id: ID!, $after: String) {
          node(id: $id) {
            ... on Issue { projectItems(first: 50, after: $after, includeArchived: true) { ...items } }
            ... on PullRequest { projectItems(first: 50, after: $after, includeArchived: true) { ...items } }
          }
        }
        fragment items on ProjectV2ItemConnection {
          nodes { id isArchived project { id }
            fieldValueByName(name: "Status") { ... on ProjectV2ItemFieldSingleSelectValue { name updatedAt } } }
          ${PAGE}
        }`, { id: contentId, after })).node.projectItems);
      const found = items.find((i) => i.project.id === project.id);
      if (!found) return null;
      const value = found.fieldValueByName;
      return { id: found.id, archived: found.isArchived, status: value?.name ?? null, changedAt: value?.updatedAt ?? null };
    },

    /** Adding content that is already there returns the existing item. */
    async add(contentId) {
      const data = await client.graphql(
        `mutation($project: ID!, $content: ID!) {
          addProjectV2ItemById(input: { projectId: $project, contentId: $content }) { item { id } }
        }`, { project: project.id, content: contentId });
      return data.addProjectV2ItemById.item.id;
    },

    async setStatus(itemId, status) {
      await client.graphql(
        `mutation($project: ID!, $item: ID!, $field: ID!, $option: String!) {
          updateProjectV2ItemFieldValue(input: {
            projectId: $project, itemId: $item, fieldId: $field, value: { singleSelectOptionId: $option }
          }) { projectV2Item { id } }
        }`, { project: project.id, item: itemId, field: project.field.id, option: options.get(status) });
    },
  };
}

// ---------------------------------------------------------------------------------------------------------------------
// Check run

/** One check run per head commit: update ours if it is there, else create it. */
async function publishCheck(github, repo, sha, { conclusion, title, summary }) {
  const runs = await github.paginate(github.rest.checks.listForRef,
    { ...repo, ref: sha, check_name: CHECK_NAME, filter: 'all', per_page: 100 });
  // GITHUB_TOKEN acts as the GitHub Actions app; a same-named check of another app is not ours.
  const own = runs.filter((r) => r.app?.slug === 'github-actions').sort((a, b) => b.id - a.id)[0];
  const body = {
    ...repo,
    status: 'completed',
    conclusion,
    completed_at: new Date().toISOString(),
    output: { title, summary },
  };
  if (own) await github.rest.checks.update({ ...body, check_run_id: own.id });
  else await github.rest.checks.create({ ...body, name: CHECK_NAME, head_sha: sha });
}

// ---------------------------------------------------------------------------------------------------------------------
// Run

/** Which pull requests (or which issue) the event is about. */
async function findTargets(github, context, reader, prNumber) {
  const { repo, eventName, payload } = context;
  const fromPr = (pr) => ({ number: pr.number, sha: pr.head.sha });
  if (eventName === 'issues') return { issue: payload.issue.number, pulls: [] };
  if (eventName === 'pull_request_target') return { pulls: [fromPr(payload.pull_request)] };
  if (eventName === 'workflow_dispatch' && prNumber) {
    const { data } = await github.rest.pulls.get({ ...repo, pull_number: prNumber });
    return { pulls: [fromPr(data)] };
  }
  const open = await github.paginate(github.rest.pulls.list, { ...repo, state: 'open', per_page: 100 });
  // The runs of "Maintainer review" belong to no pull request commit, and a status posted with the workflow token
  // raises no event. So: the pull requests whose status that run posted, which is none when nothing changed.
  const finished = payload.workflow_run;
  if (finished?.name === 'Maintainer review') {
    const posted = [];
    for (const pr of open) {
      const status = await reader.latestReviewStatus(pr.head.sha);
      if (status && status.created_at >= finished.run_started_at) posted.push(pr);
    }
    return { pulls: posted.map(fromPr) };
  }
  // Check events name only a commit (the payload's pull request list is empty for forks). Several pull requests with
  // that head are all synchronised, each from its own state; none means the commit is outdated or not a pull request's.
  const sha = payload.workflow_run?.head_sha ?? payload.check_suite?.head_sha;
  const pulls = sha ? open.filter((p) => p.head.sha === sha) : open;
  return { pulls: pulls.map(fromPr) };
}

async function run({ github, context, core, getOctokit }, { env = process.env, sleep = (ms) => new Promise((r) => setTimeout(r, ms)) } = {}) {
  const { repo } = context;
  const dryRun = env.DRY_RUN === 'true';
  const prNumber = Number(env.PR_NUMBER) || null;
  const reader = createReader(github, repo);
  const targets = await findTargets(github, context, reader, prNumber);
  let failed = false;

  // The periodic and the full manual run also look at recently closed pull requests whose open issues may still show
  // the work as active, because the run of the closing failed.
  const { eventName, payload } = context;
  if (eventName === 'schedule' || (eventName === 'workflow_dispatch' && !prNumber)) {
    try {
      const since = new Date(Date.now() - RECOVERY_DAYS * 86400000).toISOString();
      for (const closed of await reader.closedUnmerged(since)) {
        const links = (await reader.linkedIssues(closed.number))
          .filter((link) => reader.ownRepo(link) && link.state === 'OPEN');
        if (links.length) targets.pulls.push({ number: closed.number, sha: closed.head.sha, links, swept: true });
      }
    } catch (error) {
      failed = true;
      core.error(`Closed pull requests could not be checked: ${error.message}`);
    }
  }
  if (!targets.pulls.length && !targets.issue) {
    core.info('No pull request needs synchronising for this event.');
    if (failed) core.setFailed('Project status synchronisation failed; see the errors above.');
    return;
  }

  let projectPromise;
  const getProject = () => (projectPromise ??= (async () => {
    if (!env.PROJECT_TOKEN) throw new Error('The PROJECT_TOKEN secret is missing or not available to this run.');
    return openProject(getOctokit(env.PROJECT_TOKEN), env.PROJECT_OWNER, Number(env.PROJECT_NUMBER));
  })());

  const rulesByBranch = new Map();
  const evaluated = new Map();
  /** A pull request with its derived status, read once per run. */
  const evaluate = (number) => {
    if (!evaluated.has(number)) {
      evaluated.set(number, (async () => {
        for (let attempt = 1; ; attempt++) {
          const pr = await reader.pullRequest(number);
          const branch = pr.baseRefName;
          if (!rulesByBranch.has(branch)) rulesByBranch.set(branch, await reader.rules(branch));
          const rules = rulesByBranch.get(branch);
          const open = pr.state === 'OPEN';
          if (open && rules.some((r) => r.type === 'pull_request' && r.parameters?.required_review_thread_resolution)) {
            pr.unresolvedThreads = await reader.unresolvedThreads(number);
          }
          const facts = open ? assess(pr, rules) : null;
          const derived = derivePrStatus(pr, facts);
          if (!derived.retry || attempt === 5) return { pr, rules, facts, ...derived };
          await sleep(6000);
        }
      })());
    }
    return evaluated.get(number);
  };

  /** Asked afresh in every run, so that a lost permission or a removed label takes effect. */
  const authorise = async (pr) => {
    // Bots and deleted accounts have no permission to look up; they need the label.
    const lookUp = pr.state !== 'MERGED' && pr.author?.__typename === 'User';
    return authorisation(pr, lookUp ? await reader.permission(pr.author.login) : 'none');
  };

  const writes = []; // rows to read back after all mutations

  /** Brings one item to the status `decide(current, item)` returns, and records what happened and why. */
  async function apply(rows, kind, content, decide) {
    const row = { kind, number: content.number, title: content.title, url: content.url, previous: null, next: null };
    rows.push(row);
    try {
      const project = await getProject();
      let item = await project.item(content.id);
      row.previous = row.next = item?.status ?? null;
      if (item?.archived) {
        Object.assign(row, { result: 'skipped', detail: 'archived in the project' });
        return;
      }
      const { status, why, ambiguous } = decide(row.previous, item);
      Object.assign(row, { detail: why, ambiguous });
      if (!status || (item && status === item.status)) {
        row.result = item ? 'unchanged' : 'skipped';
        if (!item) row.detail = why ? `not in the project; ${why}` : 'not in the project';
        return;
      }
      const result = item ? 'updated' : 'added';
      if (!dryRun) {
        item ??= { id: await project.add(content.id) };
        await project.setStatus(item.id, status);
        writes.push({ row, contentId: content.id, itemId: item.id });
      }
      Object.assign(row, { result, next: status });
    } catch (error) {
      Object.assign(row, { result: 'failed', detail: error.message });
      core.error(`#${content.number}: ${error.message}`);
    }
  }

  async function syncIssue(rows, issue, source, sourcePr, auth) {
    // When the pull request's claim on the issue ended.
    const since = source === 'withdrawn' ? sourcePr.removedAt : sourcePr?.closedAt;
    const open = [];
    const ignored = [];
    let mergedLater;
    if (issue.state !== 'CLOSED') {
      const closing = (await reader.closingPullRequests(issue.number)).filter((p) => reader.ownRepo(p));
      mergedLater = source === 'recovery'
        ? closing.find((p) => p.mergedAt && p.mergedAt > sourcePr.closedAt)?.number : undefined;
      const numbers = new Set(closing.filter((p) => p.state === 'OPEN').map((p) => p.number));
      if (sourcePr?.state === 'OPEN') numbers.add(sourcePr.number);
      for (const number of numbers) {
        const other = await evaluate(number);
        if (other.pr.state !== 'OPEN') continue;
        if ((await authorise(other.pr)).trusted) open.push({ number, status: other.status });
        else ignored.push(`#${number}`);
      }
    }
    await apply(rows, 'Issue', issue, (current, item) => {
      const outcome = source === 'recovery' && issue.state !== 'CLOSED' && !open.length
        ? deriveRecovery({ current, changedAt: item?.changedAt, pr: sourcePr, auth, mergedLater })
        : deriveIssueStatus(
          { current, closed: issue.state === 'CLOSED', open, source, changedAt: item?.changedAt, since });
      if (ignored.length) outcome.why += `; ignored unauthorised open pull requests: ${ignored.join(', ')}`;
      return outcome;
    });
  }

  const prAction = eventName === 'pull_request_target' ? payload.action : null;
  const labelRemoved = prAction === 'unlabeled' && payload.label?.name === ACCEPTED_LABEL;

  const reports = new Map(); // head commit -> report; pull requests sharing a commit share its check
  for (const { number, sha, links: known, swept = false } of targets.pulls) {
    const current = await evaluate(number).catch((error) => ({ error }));
    if (swept && current.pr && current.pr.state !== 'CLOSED') continue; // reopened meanwhile
    // The head as read now, not the event's: a run that waited in the queue may follow a newer push.
    const head = current.pr?.headRefOid ?? sha;
    if (!reports.has(head)) reports.set(head, { rows: [], sections: [], error: null, swept });
    const report = reports.get(head);
    try {
      if (current.error) throw current.error;
      const { pr, status } = current;
      // Closed before this run, so this is not the closing itself: only what can still be established is done.
      const closedEarlier = pr.state === 'CLOSED' && prAction !== 'closed';
      report.sections.push(diagnostics(number, current));
      // Every pull request is tracked; only moving its linked issues needs authorisation.
      await apply(report.rows, 'PR', pr, (now, item) => {
        // Unasked, a closed pull request is only brought up to date; it is not added, and a later status stays.
        const stale = ACTIVE.includes(now) && item?.changedAt < pr.closedAt;
        return { status: !swept || stale ? status : now };
      });

      const links = known ?? await reader.linkedIssues(number);
      if (!links.length && !pr.acceptedAt && !pr.labels.includes(ACCEPTED_LABEL)) continue;
      const auth = await authorise(pr);
      // Move issues back only if the removed acceptance was still valid: a later edit may name unrelated issues.
      const withdrawn = labelRemoved && !auth.trusted && pr.state === 'OPEN' && acceptanceStands(pr);
      const say = (text) => report.sections.push(escapeMarkdown(text));
      say(`PR #${number} ${auth.trusted ? 'may' : 'may not'} move its linked issues: ${auth.reason}.`);
      if (withdrawn) {
        say('Open linked issues in an active status return to Ready unless another authorised open pull request closes them.');
      } else if (labelRemoved && !auth.trusted) {
        say('No issue was moved back: the removed acceptance was no longer valid, or the pull request is not open, '
          + 'so its current links cannot be relied on. Check the linked issues by hand.');
      } else if (auth.code === 'invalidated' || auth.code === 'revoked') {
        say('Statuses set while it was authorised are not undone; check the linked issues by hand.');
      }

      for (const link of links) {
        if (!reader.ownRepo(link)) {
          say(`${link.repository.nameWithOwner}#${link.number} belongs to another repository and was not touched.`);
          continue;
        }
        const row = { kind: 'Issue', ...link, previous: null, next: null };
        // Without authorisation only an open issue goes on: to move it back after the removal of the label, or to
        // report what an earlier closing may have missed.
        if (!auth.trusted && !(link.state === 'OPEN' && (withdrawn || closedEarlier))) {
          report.rows.push({
            ...row, result: 'skipped', unauthorised: auth.code,
            detail: `not updated: PR #${number} may not move it (${DENIED[auth.code]})`,
          });
          continue;
        }
        if (report.rows.some((r) => r.kind === 'Issue' && r.number === link.number && !r.unauthorised)) continue;
        const source = withdrawn ? 'withdrawn'
          : closedEarlier ? 'recovery' : pr.state === 'CLOSED' ? 'closed' : 'pr';
        try {
          await syncIssue(report.rows, link, source, pr, auth);
        } catch (error) {
          report.rows.push({ ...row, result: 'failed', detail: error.message });
          core.error(`#${link.number}: ${error.message}`);
        }
      }
    } catch (error) {
      report.error = error.message;
      core.error(`PR #${number}: ${error.message}`);
    }
  }

  const issueRows = [];
  if (targets.issue) await syncIssue(issueRows, await reader.issue(targets.issue), null, null, null);

  // Built-in project workflows ("item added", "item closed" and so on) run asynchronously and can overwrite a status
  // just set. Read every written item back, set it once more if needed, and report success only if it then holds.
  if (writes.length) {
    const project = await getProject();
    for (let pass = 1; pass <= 2; pass++) {
      await sleep(5000);
      for (const { row, contentId, itemId } of writes) {
        if (row.result === 'failed') continue;
        try {
          if ((await project.item(contentId))?.status === row.next) continue;
          if (pass === 1) await project.setStatus(itemId, row.next);
          else Object.assign(row, { result: 'failed', detail: `another automation keeps changing it from ${row.next}` });
        } catch (error) {
          Object.assign(row, { result: 'failed', detail: error.message });
        }
      }
    }
  }

  const project = (await projectPromise?.catch(() => null)) ?? {
    title: 'GitHub Project',
    url: `https://github.com/users/${env.PROJECT_OWNER}/projects/${env.PROJECT_NUMBER}`,
  };
  for (const [sha, { rows, sections, error, swept }] of reports) {
    const broken = error !== null || rows.some((r) => r.result === 'failed');
    failed ||= broken;
    const output = {
      conclusion: broken ? 'failure' : 'neutral',
      title: error ? 'Project status synchronisation failed' : checkTitle(rows),
      summary: checkSummary(project, rows,
        error ? [...sections, `**Error:** ${escapeMarkdown(error)}`] : sections, dryRun),
    };
    await core.summary.addRaw(`**${output.title}**\n\n${output.summary}\n\n`).write();
    // The periodic look at closed pull requests publishes a check only when there is something to say.
    const quiet = swept && !broken && !rows.some((r) => r.ambiguous || r.result === 'updated' || r.result === 'added');
    if (dryRun || quiet) continue;
    // Publishing is only reporting: whether synchronisation worked is decided above, and the summary has the result.
    try {
      await publishCheck(github, repo, sha, output);
    } catch (publishError) {
      core.warning(`Could not publish the check on ${sha}: ${publishError.message}`);
      await core.summary.addRaw(`> The check could not be published on ${sha}: ${escapeMarkdown(publishError.message)}.`
        + ' The report above is the complete result.\n\n').write();
    }
  }
  if (targets.issue) {
    failed ||= issueRows.some((r) => r.result === 'failed');
    await core.summary.addRaw(`**${checkTitle(issueRows)}**\n\n${checkSummary(project, issueRows, [], dryRun)}\n`).write();
  }
  if (failed) core.setFailed('Project status synchronisation failed; see the errors above and the job summary.');
}

module.exports = run;
Object.assign(module.exports,
  { CHECK_NAME, assess, derivePrStatus, authorisation, deriveIssueStatus, deriveRecovery, checkTitle });
