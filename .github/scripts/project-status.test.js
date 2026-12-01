// Self-check, run by hand: node --test .github/scripts/project-status.test.js
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const run = require('./project-status.js');
const { CHECK_NAME, assess, derivePrStatus, authorisation, deriveIssueStatus, deriveRecovery, checkTitle } = run;

const ACCEPTED = 'triage: accepted';
const ago = (days) => new Date(Date.now() - days * 86400000).toISOString();
const pr = (over) => ({
  state: 'OPEN', isDraft: false, reviewDecision: null, changeRequests: [], mergeable: 'MERGEABLE', mergeStateStatus: 'CLEAN',
  contexts: [], labels: [], acceptedAt: null, lastEditedAt: null, closedAt: null, connectedAt: null, removedAt: null, ...over,
});
const check = (name, databaseId, conclusion, { app = 15368, slug = 'github-actions', isRequired = false } = {}) => ({
  __typename: 'CheckRun', name, databaseId, status: conclusion ? 'COMPLETED' : 'IN_PROGRESS', conclusion, isRequired,
  checkSuite: { app: { databaseId: app, slug } },
});
const requires = (...names) => ({
  type: 'required_status_checks',
  parameters: { required_status_checks: names.map((context) => ({ context, integration_id: 15368 })) },
});
const derive = (over, rules = []) => derivePrStatus(pr(over), assess(pr(over), rules));

test('pull request status', () => {
  const status = (over, rules) => derive(over, rules).status;
  assert.equal(status({}), 'Ready for merge'); // no approval needed when no rule asks for it
  assert.equal(status({ isDraft: true }), 'In progress');
  assert.equal(status({ changeRequests: ['someone'] }), 'In progress');
  assert.equal(status({ reviewDecision: 'REVIEW_REQUIRED' }), 'In review');
  for (const mergeStateStatus of ['BEHIND', 'BLOCKED', 'DIRTY']) assert.equal(status({ mergeStateStatus }), 'In review');
  assert.equal(status({ mergeable: 'CONFLICTING' }), 'In review');
  assert.equal(status({ unresolvedThreads: 2 }), 'In review');
  assert.equal(status({ state: 'MERGED' }), 'Done');
  assert.equal(status({ state: 'CLOSED', isDraft: true }), 'Done');
});

test('unknown mergeability is never ready, and asks again', () => {
  for (const over of [{ mergeStateStatus: 'UNKNOWN' }, { mergeable: 'UNKNOWN' }]) {
    assert.deepEqual([derive(over).status, derive(over).retry], ['In review', true]);
  }
});

test('optional checks do not block; UNSTABLE alone does not either', () => {
  const contexts = [check('a', 1, 'SUCCESS'), check('labeler', 2, 'FAILURE'), check('slow', 3, null)];
  const over = { contexts, mergeStateStatus: 'UNSTABLE' };
  assert.equal(derive(over, [requires('a')]).status, 'Ready for merge');
  assert.deepEqual(assess(pr(over), [requires('a')]).optionalFailures, ['labeler']);
});

test('required checks: newest run decides, other apps and own checks do not count', () => {
  const blockers = (contexts, rules = [requires('a', CHECK_NAME)]) => assess(pr({ contexts }), rules).blockers;
  assert.deepEqual(blockers([]), ['required check "a": not reported']);
  assert.deepEqual(blockers([check('a', 1, 'FAILURE'), check('a', 2, 'SUCCESS')]), []);
  assert.deepEqual(blockers([check('a', 1, 'SUCCESS'), check('a', 2, null)]), ['required check "a": pending']);
  assert.equal(blockers([check('a', 1, 'SUCCESS', { app: 1 })]).length, 1);
  assert.deepEqual(blockers([check('a', 1, 'SKIPPED'), check(CHECK_NAME, 2, 'FAILURE', { isRequired: true })]), []);
  // Required by classic branch protection: only isRequired tells.
  assert.deepEqual(blockers([check('b', 1, 'FAILURE', { isRequired: true })], []), ['required check "b": failed']);
});

test('code scanning is reported as a possible blocker, the merge state decides', () => {
  const rules = [{ type: 'code_scanning', parameters: { code_scanning_tools: [{ tool: 'CodeQL' }] } }];
  const contexts = [check('CodeQL', 1, 'FAILURE', { app: 57789, slug: 'github-advanced-security' })];
  const facts = assess(pr({ contexts }), rules);
  assert.deepEqual(facts.scanning, [{ tool: 'CodeQL', state: 'failed' }]);
  assert.deepEqual([facts.blockers, facts.optionalFailures], [[], []]);
});

test('authorisation', () => {
  const of = (over, permission = 'read') => authorisation(pr(over), permission);
  assert.equal(of({}, 'write').basis, 'permission');
  assert.equal(of({}, 'admin').trusted, true);
  assert.equal(of({ state: 'MERGED' }).basis, 'merge');
  assert.equal(of({}).code, 'unaccepted');
  assert.equal(of({}, 'none').code, 'unaccepted');
  const accepted = { labels: [ACCEPTED], acceptedAt: '2026-01-02T00:00:00Z' };
  assert.equal(of(accepted).basis, 'label');
  assert.equal(of({ ...accepted, lastEditedAt: '2026-01-01T00:00:00Z' }).trusted, true);
  const edited = of({ ...accepted, lastEditedAt: '2026-01-03T00:00:00Z' });
  assert.deepEqual([edited.trusted, edited.code], [false, 'invalidated']);
  assert.match(edited.reason, /edited 2026-01-03.*applied 2026-01-02/);
  assert.equal(of({ ...accepted, acceptedAt: null }).code, 'invalidated');
  assert.equal(of({ ...accepted, labels: [] }).code, 'revoked');
});

test('issue status', () => {
  const next = (over) => deriveIssueStatus({ current: 'In review', closed: false, open: [], source: 'pr', ...over }).status;
  const open = (...statuses) => statuses.map((status, number) => ({ number, status }));
  assert.equal(next({ closed: true }), 'Done');
  assert.equal(next({ closed: true, current: null, source: null }), null);
  assert.equal(next({ closed: true, current: null, source: 'withdrawn' }), null);
  assert.equal(next({ open: open('Ready for merge', 'In progress'), source: 'closed' }), 'In progress');
  assert.equal(next({ open: open('Ready for merge', 'In review'), source: 'withdrawn' }), 'In review');
  assert.equal(next({ source: 'closed' }), 'Ready');
  assert.equal(next({ source: 'closed', current: 'Backlog' }), 'Backlog');
  for (const current of ['In progress', 'In review', 'Ready for merge']) {
    assert.equal(next({ source: 'withdrawn', current }), 'Ready');
  }
  for (const current of ['Backlog', 'Ready', 'Done', null]) {
    assert.equal(next({ source: 'withdrawn', current }), current);
  }
  // A late or repeated run does not undo what was set after the event.
  for (const source of ['closed', 'withdrawn']) {
    assert.equal(next({ source, changedAt: ago(1), since: ago(2) }), 'In review');
    assert.equal(next({ source, changedAt: ago(2), since: ago(1) }), 'Ready');
  }
  // No pull request left and nothing that ended one: whatever a person set stays.
  for (const source of ['pr', 'recovery', null]) {
    for (const current of ['Backlog', 'Ready', 'In progress', 'In review', null]) {
      assert.equal(next({ source, current }), current);
    }
  }
});

test('recovery moves to Ready only when everything is still certain', () => {
  const closed = pr({ state: 'CLOSED', closedAt: ago(2) });
  const trusted = { trusted: true, basis: 'permission' };
  const recover = (over) => deriveRecovery(
    { current: 'In progress', changedAt: ago(3), pr: closed, auth: trusted, ...over });
  assert.equal(recover({}).status, 'Ready');
  for (const current of ['Backlog', 'Ready', 'Done', null]) assert.equal(recover({ current }).status, current);
  const later = recover({ changedAt: ago(1) });
  assert.deepEqual([later.status, later.ambiguous], ['In progress', false]);
  const unsure = [
    { changedAt: null },
    { mergedLater: 30 },
    { auth: { trusted: false, reason: 'revoked' } },
    { auth: { trusted: true, basis: 'label' }, pr: { ...closed, acceptedAt: ago(1) } },
    { pr: { ...closed, lastEditedAt: ago(1) } },
    { pr: { ...closed, connectedAt: ago(1) } },
  ];
  for (const over of unsure) {
    const outcome = recover(over);
    assert.deepEqual([outcome.status, outcome.ambiguous], ['In progress', true], JSON.stringify(over));
  }
  assert.equal(recover({ auth: { trusted: true, basis: 'label' }, pr: { ...closed, acceptedAt: ago(3) } }).status, 'Ready');
});

test('check titles', () => {
  const row = (kind, number, result, previous, next, over) => ({ kind, number, result, previous, next, ...over });
  const issue = row('Issue', 16, 'updated', 'In progress', 'In review');
  const skipped = (over) => row('Issue', 16, 'skipped', null, null, over);
  assert.equal(checkTitle([issue, row('PR', 24, 'updated', 'In progress', 'In review')]), '#16: In progress → In review');
  assert.equal(checkTitle([row('Issue', 16, 'added', null, 'In review')]), '#16 added to In review');
  assert.equal(checkTitle([issue, row('PR', 24, 'added', null, 'In review')]), '2 project items updated');
  assert.equal(checkTitle([row('PR', 24, 'unchanged')]), 'No linked issues found');
  assert.equal(checkTitle([row('PR', 24, 'unchanged'), row('Issue', 16, 'unchanged')]), 'Project status is up to date');
  assert.match(checkTitle([skipped({ unauthorised: 'unaccepted' })]), /not accepted/);
  assert.match(checkTitle([skipped({ unauthorised: 'invalidated' })]), /acceptance invalidated/);
  assert.match(checkTitle([skipped({ unauthorised: 'revoked' })]), /authorisation revoked/);
  assert.equal(checkTitle([skipped({ ambiguous: true })]), '1 project item left for manual review');
  assert.match(checkTitle([row('Issue', 16, 'failed')]), /could not be synchronised/);
});

/**
 * A whole run against an in-memory GitHub: pull request #24 (and any in `others`) closing issue #16. Statuses are
 * stored with the time they were set; `set` puts one in, by default long before anything was closed.
 */
function world({ pull: over = {}, permission = 'admin', others = [] } = {}) {
  const state = {
    items: new Map(), checks: [], published: 0, mutations: 0, failed: null, warnings: [], summary: '', permission,
    publishError: null, reviews: {}, statuses: {}, permissionOf: {},
  };
  const repository = { nameWithOwner: 'o/r' };
  const issue = { id: 'I', number: 16, title: 'Issue | @someone', url: 'u16', state: 'OPEN', repository };
  const make = (number, fields) => ({
    ...pr({}), id: number === 24 ? 'P' : `P${number}`, number, title: 'PR', url: `u${number}`, baseRefName: 'master',
    headRefOid: `sha${number}`, repository, author: { __typename: 'User', login: 'someone' }, mergedAt: null, ...fields,
  });
  const pulls = [make(24, over), ...others.map((o) => make(o.number, o))];
  Object.assign(state, { pull: pulls[0], pulls, issue });
  state.set = (id, status, updatedAt = ago(30)) => state.items.set(id, { status, updatedAt });
  state.status = (id) => state.items.get(id)?.status;
  const page = (nodes) => ({ nodes, pageInfo: { hasNextPage: false } });
  const list = async ({ state: wanted }) => ({
    data: pulls.filter((p) => (p.state === 'OPEN') === (wanted === 'open')).map((p) => ({
      number: p.number, head: { sha: p.headRefOid }, merged_at: p.mergedAt, closed_at: p.closedAt,
      updated_at: p.closedAt ?? ago(0),
    })),
  });
  const github = {
    graphql: async (q, v) => {
      const answer = (value) => ({ repository: value });
      const p = pulls.find((x) => x.number === v.number);
      if (q.includes('statusCheckRollup')) return answer({ pullRequest: { commits: { nodes: [] } } });
      if (q.includes('closingIssuesReferences')) return answer({ pullRequest: { closingIssuesReferences: page([issue]) } });
      if (q.includes('closedByPullRequestsReferences')) {
        return answer({ issue: { closedByPullRequestsReferences: page(pulls) } });
      }
      if (q.includes('issue(number')) return answer({ issue });
      return answer({
        pullRequest: {
          ...p,
          labels: { nodes: p.labels.map((name) => ({ name })) },
          timelineItems: { nodes: p.acceptedAt ? [{ createdAt: p.acceptedAt, label: { name: ACCEPTED } }] : [] },
          removed: { nodes: p.removedAt ? [{ createdAt: p.removedAt, label: { name: ACCEPTED } }] : [] },
          connected: { nodes: p.connectedAt ? [{ createdAt: p.connectedAt }] : [] },
        },
      });
    },
    paginate: async (route, params) => {
      if (route === 'listForRef') return state.checks.filter((c) => c.head_sha === params.ref);
      if (route === 'listReviews') return state.reviews[params.pull_number] ?? [];
      if (route === 'listStatuses') return state.statuses[params.ref] ?? [];
      return route === list ? (await list(params)).data : [];
    },
    rest: {
      pulls: { list, listReviews: 'listReviews' },
      repos: {
        listCommitStatusesForRef: 'listStatuses',
        getCollaboratorPermissionLevel: async ({ username }) =>
          ({ data: { permission: state.permissionOf[username] ?? state.permission } }),
      },
      checks: {
        listForRef: 'listForRef',
        create: async (c) => {
          if (state.publishError) throw new Error(state.publishError);
          state.published++;
          state.checks.push({ ...c, id: state.checks.length + 1, app: { slug: 'github-actions' } });
        },
        update: async ({ check_run_id: id, ...c }) => {
          state.published++;
          Object.assign(state.checks.find((x) => x.id === id), c);
        },
      },
    },
  };
  const project = {
    graphql: async (q, v) => {
      if (q.includes('projectV2(number')) {
        const options = ['Backlog', 'Ready', 'In progress', 'In review', 'Ready for merge', 'Done']
          .map((name) => ({ id: name, name }));
        return { user: { projectV2: { id: 'J', title: 'Dev', url: 'url', field: { id: 'F', options } } } };
      }
      if (q.includes('addProjectV2ItemById')) {
        state.mutations++;
        state.set(v.content, null);
        return { addProjectV2ItemById: { item: { id: v.content } } };
      }
      if (q.includes('updateProjectV2ItemFieldValue')) {
        state.mutations++;
        state.set(v.item, v.option, ago(0));
        return {};
      }
      const item = state.items.get(v.id);
      const nodes = item ? [{
        id: v.id, isArchived: false, project: { id: 'J' },
        fieldValueByName: { name: item.status, updatedAt: item.updatedAt },
      }] : [];
      return { node: { projectItems: page(nodes) } };
    },
  };
  const core = {
    info() {}, error() {}, warning: (m) => state.warnings.push(m), setFailed: (m) => { state.failed = m; },
    summary: { addRaw(text) { state.summary += text; return this; }, async write() {} },
  };
  const go = ({ event = 'pull_request_target', action = 'synchronize', label, workflowRun, env = {} } = {}) => {
    const payload = event === 'pull_request_target'
      ? { action, label: label && { name: label }, pull_request: { number: 24, head: { sha: 'sha24' } } }
      : { workflow_run: workflowRun };
    const context = { repo: { owner: 'o', repo: 'r' }, eventName: event, payload };
    return run({ github, context, core, getOctokit: () => project },
      { env: { PROJECT_TOKEN: 't', PROJECT_OWNER: 'o', PROJECT_NUMBER: '6', ...env }, sleep: async () => {} });
  };
  const hourly = (env) => go({ event: 'schedule', env });
  const lastCheck = () => state.checks.at(-1).output;
  return { state, go, hourly, lastCheck };
}

test('adds items, is idempotent and keeps one check per commit', async () => {
  const { state, go, lastCheck } = world();
  await go();
  assert.deepEqual([state.status('P'), state.status('I')], ['Ready for merge', 'Ready for merge']);
  assert.equal(state.checks[0].conclusion, 'neutral');
  assert.equal(lastCheck().title, '#16 added to Ready for merge');
  assert.ok(lastCheck().summary.includes('Issue \\| &#64;someone'));
  assert.ok(lastCheck().summary.includes('| mergeStateStatus | CLEAN |'));
  assert.ok(lastCheck().summary.includes('least advanced'));
  const mutations = state.mutations;
  await go();
  assert.equal(state.mutations, mutations);
  assert.equal(state.checks.length, 1);
  assert.equal(lastCheck().title, 'Project status is up to date');
  assert.equal(state.failed, null);
});

test('an external pull request is tracked, but moves no issue until accepted', async () => {
  const { state, go, lastCheck } = world({ permission: 'read' });
  state.set('I', 'Backlog');
  await go();
  assert.deepEqual([state.status('P'), state.status('I')], ['Ready for merge', 'Backlog']);
  assert.match(lastCheck().summary, /may not move its linked issues[^]*not set/);
  assert.match(lastCheck().summary, /skipped: not updated: PR \\#24 may not move it/);

  Object.assign(state.pull, { labels: [ACCEPTED], acceptedAt: ago(1) });
  await go({ action: 'labeled', label: ACCEPTED });
  assert.equal(state.status('I'), 'Ready for merge');

  Object.assign(state.pull, { labels: [], removedAt: ago(0) });
  await go({ action: 'unlabeled', label: ACCEPTED });
  assert.equal(state.status('I'), 'Ready');
  assert.match(lastCheck().summary, /authorisation was revoked[^]*return to Ready/);

  state.set('I', 'In progress', ago(-0.001)); // set by a person afterwards
  await go({ action: 'unlabeled', label: ACCEPTED }); // the removal run again
  assert.equal(state.status('I'), 'In progress');
  await go({ action: 'edited' });
  assert.equal(state.status('I'), 'In progress');
  assert.equal(lastCheck().title, 'Linked issues not moved: authorisation revoked');
  assert.match(lastCheck().summary, /not undone/);
});

test('removing acceptance keeps an issue that another authorised pull request closes', async () => {
  const label = { labels: [ACCEPTED], acceptedAt: ago(2) };
  const { state, go, lastCheck } = world({
    permission: 'read', pull: { acceptedAt: ago(2) }, others: [{ number: 25, ...label, isDraft: true }],
  });
  state.set('I', 'Ready for merge');
  await go({ action: 'unlabeled', label: ACCEPTED });
  assert.equal(state.status('I'), 'In progress'); // that of #25, not Ready
  assert.match(lastCheck().summary, /\\#25 In progress[^]*ignored unauthorised[^]*\\#24/);
});

test('an edit after acceptance voids it, says so, and moves nothing back', async () => {
  const edited = { acceptedAt: ago(3), lastEditedAt: ago(2) };
  const { state, go, lastCheck } = world({ permission: 'read', pull: { ...edited, labels: [ACCEPTED] } });
  state.set('I', 'In progress');
  await go({ action: 'edited' });
  assert.equal(state.status('I'), 'In progress');
  assert.equal(lastCheck().title, '#24 added to Ready for merge');
  assert.match(lastCheck().summary, /acceptance was invalidated: the description was edited[^]*not undone/);
  state.pull.labels = [];
  await go({ action: 'unlabeled', label: ACCEPTED });
  assert.equal(state.status('I'), 'In progress');
  assert.match(lastCheck().summary, /No issue was moved back/);
});

test('closing moves an issue back; editing the closed pull request later does not', async () => {
  const { state, go } = world({ pull: { state: 'CLOSED', closedAt: ago(0.01) } });
  state.set('I', 'In progress');
  await go({ action: 'closed' });
  assert.equal(state.status('I'), 'Ready');
  state.set('I', 'In progress', ago(0));
  await go({ action: 'edited' });
  await go({ action: 'closed' }); // run again by hand: what was set since stays
  assert.equal(state.status('I'), 'In progress');
});

test('the hourly run recovers a closing that was not recorded, once', async () => {
  const { state, hourly, lastCheck } = world({ pull: { state: 'CLOSED', closedAt: ago(1) } });
  state.set('P', 'In review');
  state.set('I', 'In review');
  await hourly({ DRY_RUN: 'true' });
  assert.equal(state.mutations + state.published, 0);
  await hourly();
  assert.deepEqual([state.status('P'), state.status('I')], ['Done', 'Ready']);
  assert.match(lastCheck().summary, /recovered: the pull request was closed unmerged/);
  const [mutations, published] = [state.mutations, state.published];
  await hourly();
  assert.deepEqual([state.mutations, state.published], [mutations, published]); // nothing to say: no new check
  assert.equal(state.failed, null);
});

test('recovery leaves what was set since, Backlog, and old closings alone', async () => {
  for (const [closedAt, status, setAt] of [
    [ago(2), 'In progress', ago(1)], [ago(2), 'Backlog', ago(3)], [ago(8), 'In progress', ago(9)],
  ]) {
    const { state, hourly } = world({ pull: { state: 'CLOSED', closedAt } });
    state.set('I', status, setAt);
    await hourly();
    assert.equal(state.status('I'), status);
    assert.equal(state.mutations + state.published, 0);
  }
});

test('an issue that no pull request ever closed unmerged is never touched by the hourly run', async () => {
  const { state, hourly } = world({ pull: { state: 'MERGED', mergedAt: ago(1), closedAt: ago(1) } });
  state.set('I', 'In progress');
  await hourly();
  assert.equal(state.status('I'), 'In progress');
  assert.equal(state.mutations, 0);
});

test('recovery reports what it cannot establish', async () => {
  const closed = { state: 'CLOSED', closedAt: ago(2) };
  const cases = [
    [{ permission: 'read', pull: closed }, /earlier authorisation cannot be established/],
    [{ permission: 'read', pull: { ...closed, labels: [ACCEPTED], acceptedAt: ago(1) } }, /only after it was closed/],
    [{ permission: 'read', pull: { ...closed, labels: [ACCEPTED], acceptedAt: ago(4), lastEditedAt: ago(3) } },
      /acceptance was invalidated/],
    [{ pull: { ...closed, lastEditedAt: ago(1) } }, /edited after the pull request was closed/],
    [{ pull: { ...closed, connectedAt: ago(1) } }, /linked by hand/],
    [{ pull: closed, others: [{ number: 30, state: 'MERGED', mergedAt: ago(1), closedAt: ago(1) }] }, /30 was merged/],
  ];
  for (const [options, expected] of cases) {
    const { state, hourly, lastCheck } = world(options);
    state.set('I', 'In progress');
    await hourly();
    assert.equal(state.status('I'), 'In progress', String(expected));
    assert.equal(lastCheck().title, '1 project item left for manual review');
    assert.match(lastCheck().summary, expected);
    assert.equal(state.failed, null);
  }
});

test('recovery accepts a labelled pull request, and defers to an open authorised one', async () => {
  const label = world({
    permission: 'read', pull: { state: 'CLOSED', closedAt: ago(2), labels: [ACCEPTED], acceptedAt: ago(3) },
  });
  label.state.set('I', 'In progress');
  await label.hourly();
  assert.equal(label.state.status('I'), 'Ready');

  const open = world({ pull: { state: 'CLOSED', closedAt: ago(2) }, others: [{ number: 25 }] });
  open.state.set('I', 'In progress');
  await open.hourly();
  assert.equal(open.state.status('I'), 'Ready for merge');
});

test('a refused check is a warning with the result in the job summary, not a failure', async () => {
  const { state, go } = world();
  state.publishError = 'Resource not accessible by integration';
  await go();
  assert.equal(state.status('I'), 'Ready for merge');
  assert.equal(state.failed, null);
  assert.equal(state.warnings.length, 1);
  assert.match(state.summary, /could not be published[^]*complete result/);
});

test('a synchronisation failure stays a failure, also when the check is refused', async () => {
  const { state, go } = world();
  state.publishError = 'Resource not accessible by integration';
  await go({ env: { PROJECT_TOKEN: '' } });
  assert.ok(state.failed);
});

test('a missing token fails the check, not silently', async () => {
  const { state, go } = world();
  await go({ env: { PROJECT_TOKEN: '' } });
  assert.equal(state.checks[0].conclusion, 'failure');
  assert.ok(state.failed);
});

test('dry run changes nothing', async () => {
  const { state, go } = world();
  await go({ env: { DRY_RUN: 'true' } });
  assert.equal(state.mutations + state.published, 0);
});

// ---------------------------------------------------------------------------------------------------------------------
// Together with the "Maintainer review" status

const review = (id, login, state) => ({ id, state, submitted_at: ago(10 - id), user: { login, type: 'User' } });
const maintainerStatus = (createdAt) => ({
  context: 'Maintainer review', state: 'success', created_at: createdAt, creator: { login: 'github-actions[bot]' },
});

test('only a standing change request of someone with write access moves a pull request to In progress', async () => {
  const cases = [
    ['stands', [review(1, 'dev', 'CHANGES_REQUESTED')], 'In progress'],
    ['a later comment keeps it', [review(1, 'dev', 'CHANGES_REQUESTED'), review(2, 'dev', 'COMMENTED')], 'In progress'],
    ['superseded', [review(1, 'dev', 'CHANGES_REQUESTED'), review(2, 'dev', 'APPROVED')], 'Ready for merge'],
    ['dismissed', [review(1, 'dev', 'DISMISSED')], 'Ready for merge'],
    ['no write access', [review(1, 'passer-by', 'CHANGES_REQUESTED')], 'Ready for merge'],
    ['own review', [review(1, 'someone', 'CHANGES_REQUESTED')], 'Ready for merge'],
  ];
  for (const [name, reviews, expected] of cases) {
    const { state, go } = world();
    state.permissionOf['passer-by'] = 'read';
    state.reviews[24] = reviews;
    await go();
    assert.equal(state.status('P'), expected, name);
    assert.equal(state.failed, null, name);
  }
});

test('the repository owner is exempt: a change request does not hold their pull request back', async () => {
  const { state, go } = world({ pull: { author: { __typename: 'User', login: 'O' } } });
  state.reviews[24] = [review(1, 'dev', 'CHANGES_REQUESTED')];
  await go();
  assert.equal(state.status('P'), 'Ready for merge');
});

test('a missing approval is In review, not In progress', async () => {
  const pending = { __typename: 'StatusContext', context: 'Maintainer review', state: 'PENDING', isRequired: true };
  const { state, go } = world({ pull: { contexts: [pending], mergeStateStatus: 'BLOCKED' } });
  await go();
  assert.equal(state.status('P'), 'In review');
});

test('after "Maintainer review", only pull requests whose status it posted are synchronised', async () => {
  const workflowRun = { name: 'Maintainer review', head_sha: 'master', run_started_at: ago(0.001) };
  const after = async (statuses) => {
    const { state, go } = world();
    state.statuses.sha24 = statuses;
    await go({ event: 'workflow_run', action: 'completed', workflowRun });
    return state;
  };
  assert.equal((await after([maintainerStatus(ago(0))])).status('P'), 'Ready for merge');
  for (const unchanged of [[], [maintainerStatus(ago(1))]]) {
    const state = await after(unchanged);
    assert.equal(state.mutations + state.published, 0);
  }
});
